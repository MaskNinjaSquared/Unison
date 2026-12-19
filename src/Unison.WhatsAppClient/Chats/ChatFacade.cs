// =============================================================================
// ChatFacade
//
// The conversation itself as a subject: pinned or not, read or not, there or
// gone.
//
// Pin and mark-read are two writes rather than one, and the two do different
// jobs. The app state patch is what the account agrees on - it moves the pin and
// clears the badge on the phone. The receipt is what the other party sees. Only
// sending the patch leaves contacts without blue ticks; only sending the receipt
// leaves the chat unread everywhere but here.
//
// For those two the local copy is written first and reverted on failure. The
// list has to react to a tap immediately, and the round trip through the server
// is not fast enough to be part of that. Delete is the exception: it removes the
// messages, so there is nothing to revert to, and it waits for the patch.
//
// Ports: rc14 chatModify({ pin }), chatModify({ markRead }),
// chatModify({ delete }) and readMessages
// =============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Chats;
using Unison.Core.Helpers.Ui;
using Unison.Core.Mappers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Socket.AppState;
using Unison.Socket.Models;
using Unison.Socket.UseCases.Messages;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Io.Chats;
using Unison.WhatsAppClient.Helpers;

namespace Unison.WhatsAppClient.Chats
{
    public sealed class ChatFacade : IChatService, IChatFlagsIo
    {
        public event EventHandler FavoritesMembershipChanged;

        public event EventHandler VisibleOrderInvalidated;

        /// <summary>
        /// How far back a mark-read reaches. The server only needs enough of the tail to place
        /// the mark, and a chat opened after a long absence should not turn into a receipt for
        /// every message it holds.
        /// </summary>
        private const int MaxMarkReadMessages = 50;

        /// <summary>
        /// How much of the tail a delete names. RC14 sends the newest few: the range is there to
        /// place the deletion, not to enumerate what is being removed.
        /// </summary>
        private const int MaxDeleteRangeMessages = 5;

        private readonly IChatAccountActions _account;
        private readonly IAppStateLocalHost _localAppState;
        private readonly IJidResolver _jids;
        private readonly ChatStateStore _chatState;
        private readonly ChatRowIndex _chatRows;
        private readonly ActiveChat _activeChat;
        private readonly IOfflineReplayHost _offlineReplay;
        private readonly IContactService _contacts;
        private readonly INotificationService _notifications;
        private readonly IDispatcher _ui;
        private readonly IUrgentDispatcher _urgentUi;
        private readonly IChatCatalogPersistence _catalog;
        private readonly IChatStore _chatStore;
        private readonly IShortcutService _shortcuts;
        private readonly StoredChatPreviewRefresh _storedPreviews;
        private readonly ChatPreviewReconciler _sqlitePreviews;
        private readonly ChatListDeduper _deduper;
        private readonly IChatIdentityPersistence _identity;
        private readonly ChatListAliasMerge _aliasMerge;
        private readonly ISelfMarkerNaming _selfMarkers;
        private readonly IStringResources _strings;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IHistoryMessageStore _historyMessages;
        private readonly IHistoryChatPreviewStore _chatPreviews;
        private readonly IMessageStore _messageStore;
        private readonly IMissingMessageChatHost _missingMessages;
        private readonly HistoryOnDemandRegistry _historyRequests;
        private readonly PendingMessageQueue _pendingMessages;
        private readonly Func<IHistoryService> _resolveHistory;
        private readonly ISyncLoadMode _loadMode;
        private readonly OfflineReplayTips _offlineReplayTips;
        private readonly SessionTipAuthorCache _tipAuthorCache;
        private readonly IPersonStore _people;

        /// <summary>Short enough that the first recovered chat shows while a long replay continues.</summary>
        private static readonly TimeSpan OfflineReplayTipThrottle = TimeSpan.FromMilliseconds(180);

        /// <summary>
        /// Later replay flushes. Each pass costs a list Move + preview reconcile on the UI thread
        /// even for one chat; at 180 ms a trickling replay paid that per message (stalls of 3 s on
        /// Mobile Low). Same on every device.
        /// </summary>
        private static readonly TimeSpan OfflineReplayTipSteadyThrottle = TimeSpan.FromMilliseconds(1000);

        /// <summary>
        /// Quiet after the last deferred (frugal) tip before the book paints without a settle
        /// flush. Long enough that a live replay still paints once at settle.
        /// </summary>
        private static readonly TimeSpan OfflineReplayTipDeferredBackstop = TimeSpan.FromMilliseconds(3000);

        /// <summary>
        /// Offline tip rows per UI hop. Each row can cascade into preview reconcile / list moves;
        /// 12 still held Lumia for ~17s on a 2-chat flush. Keep the hop tiny on every device.
        /// </summary>
        private const int OfflineReplayUiSliceSize = 4;

        private static readonly TimeSpan OfflineReplayUiSliceGap = TimeSpan.FromMilliseconds(24);

        /// <summary>Reposition hops — SortInPlace-style moves must not batch the whole flush.</summary>
        private const int OfflineReplayReorderSliceSize = 8;

        private readonly object _fullPreviewReconcileGate = new object();
        private Task _inflightFullPreviewReconcile;
        private DateTime _lastFullPreviewReconcileUtc = DateTime.MinValue;

        /// <summary>
        /// Per-chat live strip coalesce. Flood of messages into one group used to
        /// enqueue one urgent hop each; waiters share the final tip + summed unread.
        /// </summary>
        private readonly object _liveStripGate = new object();
        private readonly Dictionary<string, LiveStripCoalesceSlot> _liveStripByJid =
            new Dictionary<string, LiveStripCoalesceSlot>(StringComparer.OrdinalIgnoreCase);

        private sealed class LiveStripCoalesceSlot
        {
            public LiveIncomingChatListApplyRequest Inflight;
            public LiveIncomingChatListApplyRequest Queued;
            public readonly List<TaskCompletionSource<LiveIncomingChatListApplyResult>> Waiters =
                new List<TaskCompletionSource<LiveIncomingChatListApplyResult>>();
        }

        private readonly IUiWorkHolds _uiHolds;
        private readonly ILocalSettings _localSettings;
        private readonly Func<bool> _isReplayDrainActive;
        private readonly KeyedLatestCoalescer<string, RemoteChatSettings> _remoteChatSettings;
        private const int RemoteChatSettingsTraceMin = 10;
        private const int ChatFlagUiSliceSize = 32;

        /// <summary>
        /// Unread counts captured when mark-read ran before the conversation tail was in memory.
        /// Complete-after-load retries the network half once the timeline hydrates.
        /// </summary>
        private readonly object _pendingMarkReadGate = new object();
        private readonly Dictionary<string, int> _pendingMarkReadUnreadByJid =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public ChatFacade(
            IChatAccountActions account,
            IAppStateLocalHost localAppState,
            IJidResolver jids,
            ChatStateStore chatState,
            ChatRowIndex chatRows,
            ActiveChat activeChat,
            IOfflineReplayHost offlineReplay,
            IContactService contacts,
            INotificationService notifications,
            IDispatcher ui,
            IChatCatalogPersistence catalog,
            IChatStore chatStore,
            IShortcutService shortcuts,
            StoredChatPreviewRefresh storedPreviews,
            ChatPreviewReconciler sqlitePreviews,
            ChatListDeduper deduper,
            IChatIdentityPersistence identity,
            ChatListAliasMerge aliasMerge,
            ISelfMarkerNaming selfMarkers,
            IStringResources strings,
            IHistoryMessageStore historyMessages,
            IHistoryChatPreviewStore chatPreviews,
            IMessageStore messageStore,
            IMissingMessageChatHost missingMessages,
            HistoryOnDemandRegistry historyRequests,
            PendingMessageQueue pendingMessages,
            Func<IHistoryService> resolveHistory,
            IRuntimeDiagnostics diagnostics = null,
            SessionTipAuthorCache tipAuthorCache = null,
            IPersonStore people = null,
            IUiWorkHolds uiHolds = null,
            Func<bool> isReplayDrainActive = null,
            ILocalSettings localSettings = null,
            ISyncLoadMode loadMode = null)
        {
            _loadMode = loadMode;
            // Null → assume drain active so PreferFrugal still defers when tests omit the gate.
            _isReplayDrainActive = isReplayDrainActive ?? (() => true);
            _uiHolds = uiHolds ?? new UiWorkHolds(
                () => new UiHoldSnapshot { WindowVisible = true, OfflineTipBusy = IsOfflineReplayTipBusy },
                diagnostics);
            _account = account ?? throw new ArgumentNullException(nameof(account));
            _localAppState = localAppState ?? throw new ArgumentNullException(nameof(localAppState));
            _jids = jids ?? throw new ArgumentNullException(nameof(jids));
            _chatState = chatState ?? throw new ArgumentNullException(nameof(chatState));
            _chatRows = chatRows ?? throw new ArgumentNullException(nameof(chatRows));
            _activeChat = activeChat ?? throw new ArgumentNullException(nameof(activeChat));
            _offlineReplay = offlineReplay ?? throw new ArgumentNullException(nameof(offlineReplay));
            _contacts = contacts ?? throw new ArgumentNullException(nameof(contacts));
            _notifications = notifications;
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _urgentUi = ui as IUrgentDispatcher;
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _chatStore = chatStore ?? throw new ArgumentNullException(nameof(chatStore));
            _shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
            _storedPreviews = storedPreviews ?? throw new ArgumentNullException(nameof(storedPreviews));
            _sqlitePreviews = sqlitePreviews ?? throw new ArgumentNullException(nameof(sqlitePreviews));
            _deduper = deduper ?? throw new ArgumentNullException(nameof(deduper));
            _identity = identity ?? throw new ArgumentNullException(nameof(identity));
            _aliasMerge = aliasMerge ?? throw new ArgumentNullException(nameof(aliasMerge));
            _selfMarkers = selfMarkers ?? throw new ArgumentNullException(nameof(selfMarkers));
            _strings = strings ?? throw new ArgumentNullException(nameof(strings));
            _historyMessages = historyMessages ?? throw new ArgumentNullException(nameof(historyMessages));
            _chatPreviews = chatPreviews ?? throw new ArgumentNullException(nameof(chatPreviews));
            _messageStore = messageStore ?? throw new ArgumentNullException(nameof(messageStore));
            _missingMessages = missingMessages ?? throw new ArgumentNullException(nameof(missingMessages));
            _historyRequests = historyRequests ?? throw new ArgumentNullException(nameof(historyRequests));
            _pendingMessages = pendingMessages ?? throw new ArgumentNullException(nameof(pendingMessages));
            _resolveHistory = resolveHistory ?? throw new ArgumentNullException(nameof(resolveHistory));
            _diagnostics = diagnostics;
            _tipAuthorCache = tipAuthorCache ?? new SessionTipAuthorCache();
            _people = people;
            _localSettings = localSettings;
            if (_people != null)
            {
                _people.PersonChanged += OnTipAuthorPersonChanged;
            }

            _offlineReplayTips = new OfflineReplayTips(
                _jids,
                _offlineReplay,
                ApplyOfflineReplayChatSummariesAsync,
                OfflineReplayTipThrottle,
                OfflineReplayTipSteadyThrottle,
                () => OfflineReplayUiPolicy.TipBusyQuietAfterFlush(
                    PreferFrugal,
                    IsReplayDrainActive),
                () => OfflineReplayUiPolicy.DeferTipPaintUntilSettle(
                    PreferFrugal,
                    IsReplayDrainActive),
                OfflineReplayTipDeferredBackstop);
            _remoteChatSettings = new KeyedLatestCoalescer<string, RemoteChatSettings>(
                ApplyRemoteChatSettingsBatchAsync,
                () => StormWindowPolicy.For(PreferFrugal),
                RemoteChatSettings.Merge,
                StringComparer.OrdinalIgnoreCase);
        }

        private bool PreferFrugal =>
            _loadMode != null && _loadMode.PreferFrugal;

        private bool IsReplayDrainActive
        {
            get
            {
                try
                {
                    return _isReplayDrainActive();
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }

        private void OnTipAuthorPersonChanged(object sender, string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return;
            }

            // Drop stale tip-author hit; next Enrich resolves. Listing strip refresh stays on
            // ChatAuthorProjection.ScheduleParticipantStrip.
            _tipAuthorCache.Invalidate(jid);
            string canonical = _jids.GetCanonicalJid(jid);
            if (!string.IsNullOrWhiteSpace(canonical) &&
                !string.Equals(canonical, jid, StringComparison.OrdinalIgnoreCase))
            {
                _tipAuthorCache.Invalidate(canonical);
            }

            string resolved = _contacts.ResolveDisplayName(jid, "strip");
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                _tipAuthorCache.PutOrUpdate(jid, resolved);
                if (!string.IsNullOrWhiteSpace(canonical))
                {
                    _tipAuthorCache.PutOrUpdate(canonical, resolved);
                }
            }
        }

        public void RecordOfflineReplayTip(OfflineReplayTipRequest request)
        {
            _offlineReplayTips.Record(request);
        }

        /// <inheritdoc />
        public async Task ApplyIncomingJournalRecoveryPreviewsAsync(
            IEnumerable<KeyValuePair<string, ChatMessage>> latestByChat)
        {
            if (latestByChat == null)
            {
                return;
            }

            string selfFallback = _strings.Get("Chat_SelfFallbackName", "You");
            foreach (KeyValuePair<string, ChatMessage> item in latestByChat)
            {
                ChatMessage message = item.Value;
                ChatPreviewKind kind = ChatPreviewNormalizer.InferKindFromMessage(message);
                string preview = message?.Content;
                if (string.IsNullOrWhiteSpace(preview) && kind != ChatPreviewKind.Revoked)
                {
                    preview = MediaPreviewTag.ForKind(kind) ?? "[Message]";
                }

                bool isGroupMsg = JidHelper.IsGroupJid(item.Key);
                string stripParticipant = isGroupMsg
                    ? ParticipantStripIdentity.PreferForDisplay(
                        message?.ParticipantJid,
                        _jids.GetCanonicalJid(message?.ParticipantJid))
                    : null;

                await RefreshChatPreviewAsync(
                        item.Key,
                        preview,
                        message?.Timestamp ?? DateTime.MinValue,
                        message?.IsFromMe == true,
                        kind,
                        ChatPreviewNormalizer.FormatListAuthorPrefix(
                            message,
                            isGroupMsg,
                            selfFallback,
                            stripParticipant),
                        stripParticipant,
                        isGroupMsg && message?.IsFromMe != true ? message?.SenderName : null)
                    .ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public Task ApplyIncomingEnvelopePreviewAsync(IncomingEnvelopePreviewRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Jid))
            {
                return Task.CompletedTask;
            }

            if (request.IsOffline)
            {
                if (request.MarkDirtyWhenOffline)
                {
                    _pendingMessages.MarkDirty(request.Jid);
                }

                RecordOfflineReplayTip(new OfflineReplayTipRequest
                {
                    Jid = request.Jid,
                    Preview = request.Preview,
                    Timestamp = request.Timestamp,
                    IsGroup = request.IsGroup,
                    IsFromMe = request.IsFromMe,
                    CountUnread = request.CountUnread,
                    HasCitation = request.HasCitation,
                    Kind = request.Kind ?? ChatPreviewKind.Text,
                    Status = request.Status,
                    AuthorPrefix = request.AuthorPrefix,
                    ParticipantJid = request.ParticipantJid,
                    SenderName = request.SenderName
                });
                return Task.CompletedTask;
            }

            return RefreshChatPreviewAsync(
                request.Jid,
                request.Preview,
                request.Timestamp,
                request.IsFromMe,
                request.Kind,
                request.AuthorPrefix,
                request.ParticipantJid,
                request.SenderName);
        }

        public Task FlushOfflineReplayTipsAsync(string reason)
        {
            return _offlineReplayTips.FlushAsync(reason);
        }

        /// <inheritdoc />
        public bool IsOfflineReplayTipBusy => _offlineReplayTips.IsBusy;

        /// <summary>
        /// Account-side chat settings from socket app-state (archive / pin / mute / unread).
        /// Returns once queued: the bridge awaits each mutation of a sync burst in turn, so
        /// waiting for the storm window here would serialise the whole burst behind it.
        /// </summary>
        public Task ApplyRemoteChatSettingsAsync(ChatUpdate update)
        {
            if (update == null || string.IsNullOrEmpty(update.Id))
            {
                return Task.CompletedTask;
            }

            // Group create notify (ChatsUpsert) carries ConversationTimestamp = creation so an
            // empty row sorts by birth / join activity instead of MinValue.
            if (update.ConversationTimestamp.HasValue && update.ConversationTimestamp.Value > 0)
            {
                _ = SeedEmptyListOrderFromRemoteAsync(
                    update.Id,
                    update.ConversationTimestamp.Value,
                    update.Name);
            }

            AppStateMuteMapping.Result mute = AppStateMuteMapping.FromChatUpdate(
                update.AppliesMute,
                update.MuteEndTime);
            AppStatePinMapping.Result pin = AppStatePinMapping.FromChatUpdate(
                update.AppliesPin,
                update.Pinned,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            var settings = new RemoteChatSettings
            {
                Archived = update.Archived,
                AppliesPin = pin.AppliesPin,
                IsPinned = pin.AppliesPin && pin.IsPinned,
                PinnedTimestamp = pin.AppliesPin ? pin.PinnedTimestampUnixSeconds : (long?)null,
                AppliesMute = mute.AppliesMute,
                MutedUntil = mute.MutedUntilUnixSeconds,
                Read = update.UnreadCount.HasValue ? update.UnreadCount.Value == 0 : (bool?)null,
            };
            if (!settings.TouchesFlags && !settings.Read.HasValue)
            {
                return Task.CompletedTask;
            }

            _ = _remoteChatSettings.Post(update.Id, settings);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Seeds <see cref="ChatItem.LastMessageTimestampUtc"/> for a chat that has no tip yet
        /// (create / join notify). Creates the catalogue row when missing.
        /// </summary>
        public Task SeedEmptyListOrderFromRemoteAsync(
            string jid,
            long conversationTimestampUnix,
            string displayName = null)
        {
            if (string.IsNullOrWhiteSpace(jid) || conversationTimestampUnix <= 0)
            {
                return Task.CompletedTask;
            }

            DateTime? order = EmptyChatOrderTimestamp.FromUnixSeconds(conversationTimestampUnix);
            if (!order.HasValue)
            {
                return Task.CompletedTask;
            }

            string normalized = JidHelper.Normalize(jid);
            string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
            string resolvedName = !string.IsNullOrWhiteSpace(displayName)
                ? displayName.Trim()
                : _contacts.ResolveDisplayName(jid, "chat");
            ChatKind kind = JidHelper.ResolveKind(normalized, _jids.IsSelfLinked(normalized));

            return _ui.RunAsync(() =>
            {
                foreach (ChatItem chat in _chatState.Chats)
                {
                    if (chat == null ||
                        !string.Equals(
                            JidHelper.Normalize(chat.JID),
                            normalized,
                            StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!chat.LastMessageTimestampUtc.HasValue)
                    {
                        chat.LastMessageTimestampUtc = order;
                        chat.Timestamp = WhatsAppMapper.FormatTimestamp(order, yesterday);
                        if (!string.IsNullOrWhiteSpace(resolvedName) &&
                            string.IsNullOrWhiteSpace(chat.Name))
                        {
                            chat.Name = resolvedName;
                        }

                        PersistChatListRows(new[] { chat });
                    }

                    return;
                }

                ChatItem seeded = NewChatListSeed.Build(
                    normalized,
                    resolvedName,
                    kind,
                    order.Value,
                    yesterday);
                _chatState.Chats.Insert(0, seeded);
                PersistChatListRows(new[] { seeded });
                RequestChatListDedup("empty-order-seed");
            });
        }

        private async Task ApplyRemoteChatSettingsBatchAsync(
            IReadOnlyList<KeyValuePair<string, RemoteChatSettings>> batch)
        {
            try
            {
                var flags = new List<KeyValuePair<string, ChatFlagChange>>(batch.Count);
                for (int i = 0; i < batch.Count; i++)
                {
                    RemoteChatSettings settings = batch[i].Value;
                    if (!settings.TouchesFlags)
                    {
                        continue;
                    }

                    flags.Add(new KeyValuePair<string, ChatFlagChange>(batch[i].Key, new ChatFlagChange
                    {
                        Archived = settings.Archived,
                        Pinned = settings.AppliesPin ? settings.IsPinned : (bool?)null,
                        PinnedTimestamp = settings.PinnedTimestamp,
                        MuteEndTimestamp = settings.MutedUntil,
                        AppliesMute = settings.AppliesMute
                    }));
                }

                if (flags.Count > 0)
                {
                    await ApplyLocalChatFlagsBatchAsync(flags).ConfigureAwait(false);
                }

                for (int i = 0; i < batch.Count; i++)
                {
                    if (batch[i].Value.Read.HasValue)
                    {
                        await ApplyLocalChatReadStateAsync(batch[i].Key, batch[i].Value.Read.Value)
                            .ConfigureAwait(false);
                    }
                }

                if (batch.Count > RemoteChatSettingsTraceMin)
                {
                    _diagnostics?.Write(
                        "app-state",
                        "chat-settings-batch",
                        "chats=" + batch.Count + "; flags=" + flags.Count);
                }
            }
            catch (Exception ex)
            {
                DiagRecordException("app-state", "chat-settings-batch-failed", ex, "chats=" + batch.Count);
                throw;
            }
        }

        public Task SetPinnedAsync(ChatItem chat, bool pinned)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return Task.CompletedTask;
            }

            return SetPinnedAsync(new SetChatPinnedRequest
            {
                ChatJid = chat.JID,
                Pinned = pinned,
                PreviousPinned = chat.IsChatPinned
            });
        }

        /// <inheritdoc />
        public async Task SetPinnedAsync(SetChatPinnedRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ChatJid))
            {
                return;
            }

            // RC14's chatModify writes the patch under the chat id exactly as the caller holds
            // it - it never rewrites PN to LID. The canonical JID is the same id the local row
            // and the mark-read path use, so the pin lands in the collection the phone reads.
            var canonicalJid = _jids.GetCanonicalJid(request.ChatJid);
            var wasPinned = request.PreviousPinned;

            await ApplyLocalChatFlagsAsync(
                canonicalJid,
                pinned: request.Pinned,
                pinnedTimestamp: request.Pinned
                    ? (long?)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    : null).ConfigureAwait(false);

            if (!_account.IsAvailable)
            {
                Debug.WriteLine("[ChatFacade] Pin kept locally: no socket to tell the account");
                return;
            }

            try
            {
                await _account.SetPinnedAsync(canonicalJid, request.Pinned).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Leaving the local state ahead of the account would show a pin that survives a
                // reinstall in name only, and would sort the list against what every other
                // device shows.
                var details =
                    "chatJid=" + request.ChatJid +
                    "; canonicalJid=" + canonicalJid +
                    "; requestedPinned=" + request.Pinned +
                    "; previousPinned=" + wasPinned;

                Debug.WriteLine(
                    "[ChatFacade] Pin failed; " + details + Environment.NewLine + ex);
                DiagRecordException(
                    "app-state",
                    "chat-pin-patch-failed",
                    ex,
                    details);

                try
                {
                    await ApplyLocalChatFlagsAsync(
                        canonicalJid,
                        pinned: wasPinned,
                        pinnedTimestamp: wasPinned
                            ? (long?)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                            : null).ConfigureAwait(false);
                }
                catch (Exception rollbackEx)
                {
                    var rollbackDetails = details + "; rollbackPinned=" + wasPinned;
                    Debug.WriteLine(
                        "[ChatFacade] Pin rollback failed; " + rollbackDetails +
                        Environment.NewLine + rollbackEx);
                    DiagRecordException(
                        "app-state",
                        "chat-pin-rollback-failed",
                        rollbackEx,
                        rollbackDetails);
                }

                throw;
            }
        }

        public Task SetFavoriteAsync(ChatItem chat, bool favorite)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return Task.CompletedTask;
            }

            return SetFavoriteAsync(new SetChatFavoriteRequest
            {
                ChatJid = chat.JID,
                Favorite = favorite,
                PreviousFavorite = chat.IsFavorite
            });
        }

        /// <inheritdoc />
        public async Task SetFavoriteAsync(SetChatFavoriteRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ChatJid))
            {
                return;
            }

            string canonicalJid = _jids.GetCanonicalJid(request.ChatJid);
            bool wasFavorite = request.PreviousFavorite;
            if (wasFavorite == request.Favorite)
            {
                return;
            }

            await ApplyLocalFavoriteAsync(canonicalJid, request.Favorite).ConfigureAwait(false);
            RaiseFavoritesMembershipChanged();

            if (!_account.IsAvailable)
            {
                Debug.WriteLine("[ChatFacade] Favorite kept locally: no socket to tell the account");
                return;
            }

            try
            {
                // Store-only collect: _chatState.Chats is an ObservableCollection and must not be
                // read off the UI thread after ConfigureAwait(false). ApplyLocalFavoriteAsync
                // already wrote RememberFavorite + SQLite, so the cache is the wire source of truth.
                IList<string> fullList = CollectFavoriteJids();
                Debug.WriteLine(
                    "[ChatFacade] Favorite patch sending favorite=" + request.Favorite +
                    "; chatJid=" + request.ChatJid +
                    "; canonicalJid=" + canonicalJid +
                    "; listCount=" + fullList.Count);
                await _account.SetFavoritesListAsync(fullList, add: true).ConfigureAwait(false);
                Debug.WriteLine("[ChatFacade] Favorite patch ok; listCount=" + fullList.Count);
            }
            catch (Exception ex)
            {
                // Keep local membership (same as offline). Rolling back made the Favourites
                // picker look dead: overlay closed, then the star vanished after a failed
                // regular_low patch (MAC / LT-hash). Wire catches up on the next good sync.
                string details =
                    "chatJid=" + request.ChatJid +
                    "; canonicalJid=" + canonicalJid +
                    "; requestedFavorite=" + request.Favorite +
                    "; previousFavorite=" + wasFavorite;
                Debug.WriteLine(
                    "[ChatFacade] Favorite patch failed; keeping local membership: " +
                    details + Environment.NewLine + ex);
                DiagRecordException(
                    "app-state",
                    "chat-favorite-patch-failed",
                    ex,
                    details);
            }
        }

        /// <summary>
        /// App-state delivered a full Favourites list — replace local membership to match.
        /// </summary>
        public async Task ApplyRemoteFavoritesListAsync(IReadOnlyList<string> favoriteJids)
        {
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (favoriteJids != null)
            {
                foreach (string raw in favoriteJids)
                {
                    string canonical = _jids.GetCanonicalJid(raw);
                    if (!string.IsNullOrWhiteSpace(canonical))
                    {
                        wanted.Add(canonical);
                    }
                }
            }

            List<ChatItem> snapshot = null;
            await _ui.RunAsync(() =>
            {
                snapshot = new List<ChatItem>(_chatState.Chats);
            }).ConfigureAwait(false);

            if (snapshot == null)
            {
                return;
            }

            foreach (ChatItem chat in snapshot)
            {
                if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
                {
                    continue;
                }

                string canonical = _jids.GetCanonicalJid(chat.JID);
                bool should = wanted.Contains(canonical);
                if (chat.IsFavorite == should)
                {
                    continue;
                }

                await ApplyLocalFavoriteAsync(canonical, should).ConfigureAwait(false);
            }

            // Persist favourites that are not yet in the in-memory list (cold ids).
            foreach (string jid in wanted)
            {
                _chatStore.RememberFavorite(jid, true);
                await _chatStore.SetFavoriteAsync(jid, true).ConfigureAwait(false);
            }

            // Drop cold favourites the server no longer lists (store-only JIDs).
            foreach (string canonical in FavoriteListReconcile.ColdFavoritesToClear(
                         _chatStore.ListFavoriteJids(),
                         wanted,
                         raw => _jids.GetCanonicalJid(raw)))
            {
                _chatStore.RememberFavorite(canonical, false);
                await _chatStore.SetFavoriteAsync(canonical, false).ConfigureAwait(false);
            }

            RaiseFavoritesMembershipChanged();
        }

        private void RaiseFavoritesMembershipChanged()
        {
            try
            {
                FavoritesMembershipChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] FavoritesMembershipChanged handler failed: " + ex.Message);
            }
        }

        private void RaiseVisibleOrderInvalidated()
        {
            try
            {
                VisibleOrderInvalidated?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] VisibleOrderInvalidated handler failed: " + ex.Message);
            }
        }

        private async Task ApplyLocalFavoriteAsync(string canonicalJid, bool favorite)
        {
            if (string.IsNullOrWhiteSpace(canonicalJid))
            {
                return;
            }

            await _ui.RunAsync(() =>
            {
                foreach (ChatItem row in _chatState.Chats)
                {
                    if (row == null || string.IsNullOrWhiteSpace(row.JID))
                    {
                        continue;
                    }

                    if (string.Equals(
                            _jids.GetCanonicalJid(row.JID),
                            canonicalJid,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        row.IsFavorite = favorite;
                    }
                }
            }).ConfigureAwait(false);

            _chatStore.RememberFavorite(canonicalJid, favorite);
            await _chatStore.SetFavoriteAsync(canonicalJid, favorite).ConfigureAwait(false);
        }

        /// <summary>
        /// Full Favourites JID set for <c>favoritesAction</c>. Built from the local-state cache
        /// only — never from <see cref="ChatStateStore.Chats"/> (not thread-safe off the UI).
        /// </summary>
        private IList<string> CollectFavoriteJids()
        {
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IReadOnlyList<string> remembered = _chatStore.ListFavoriteJids();
            if (remembered == null)
            {
                return ids;
            }

            for (int i = 0; i < remembered.Count; i++)
            {
                string raw = remembered[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                // Prefer PN when the alias table knows both (same rule as pin / mark-read).
                string canonical = _jids.GetCanonicalJid(raw);
                if (string.IsNullOrWhiteSpace(canonical) || !seen.Add(canonical))
                {
                    continue;
                }

                ids.Add(canonical);
            }

            return ids;
        }

        /// <summary>
        /// Account-side read/unread onto every alias row, then badge / shortcut / catalog slice.
        /// </summary>
        private async Task ApplyLocalChatReadStateAsync(string jid, bool read)
        {
            string canonical = _jids.GetCanonicalJid(jid);
            if (string.IsNullOrWhiteSpace(canonical))
            {
                return;
            }

            List<ChatItem> dirty = null;
            int resolved = 0;
            await _ui.RunAsync(() =>
            {
                var rows = AppStateChatRows.GetOrAdd(
                    _chatState.Chats,
                    _chatRows.FindConversation(canonical),
                    canonical,
                    address => _contacts.ResolveDisplayName(address, "app-state-read"),
                    address => JidHelper.ResolveKind(address, _jids.IsSelfLinked(address)),
                    out ChatItem created);
                if (created != null)
                {
                    dirty = new List<ChatItem> { created };
                }

                resolved = AppStateChatMutation.StampUnread(rows, read, ref dirty);
            }).ConfigureAwait(false);

            if (dirty == null || dirty.Count == 0)
            {
                return;
            }

            int total = GetTotalUnreadCount();
            try
            {
                _notifications?.UpdateBadge(total);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Badge update failed: " + ex.Message);
            }

            // Same deferred tile/disk policy as ClearUnread — app-state read must not fight open.
            ScheduleDeferredUnreadDiskAndShortcuts(canonical, resolved, dirty, total);
        }

        /// <summary>
        /// Archive / pin / mute onto rows and durable mirrors. Null fields are left alone.
        /// </summary>
        private Task ApplyLocalChatFlagsAsync(
            string jid,
            bool? archived = null,
            bool? pinned = null,
            long? muteEndTimestamp = null,
            long? pinnedTimestamp = null,
            bool applyMute = false)
        {
            var change = new ChatFlagChange
            {
                Archived = archived,
                Pinned = pinned,
                PinnedTimestamp = pinnedTimestamp,
                MuteEndTimestamp = muteEndTimestamp,
                AppliesMute = applyMute
            };

            return ApplyLocalChatFlagsBatchAsync(new[] { new KeyValuePair<string, ChatFlagChange>(jid, change) });
        }

        /// <summary>
        /// One UI hop and one list sort for the whole batch; durable mirrors per chat afterwards.
        /// </summary>
        private async Task ApplyLocalChatFlagsBatchAsync(IReadOnlyList<KeyValuePair<string, ChatFlagChange>> changes)
        {
            var work = new List<ChatFlagWork>(changes.Count);
            for (int i = 0; i < changes.Count; i++)
            {
                string canonical = _jids.GetCanonicalJid(changes[i].Key);
                if (!string.IsNullOrWhiteSpace(canonical))
                {
                    work.Add(new ChatFlagWork(changes[i].Key, canonical, changes[i].Value));
                }
            }

            if (work.Count == 0)
            {
                return;
            }

            ILowPriorityDispatcher lowUi = PreferFrugal ? _ui as ILowPriorityDispatcher : null;
            for (int start = 0; start < work.Count; start += ChatFlagUiSliceSize)
            {
                int from = start;
                int end = Math.Min(work.Count, start + ChatFlagUiSliceSize);
                bool last = end == work.Count;
                Action slice = () =>
                {
                    long nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    for (int w = from; w < end; w++)
                    {
                        ChatFlagWork item = work[w];
                        var rows = AppStateChatRows.GetOrAdd(
                            _chatState.Chats,
                            _chatRows.FindConversation(item.Canonical),
                            item.Canonical,
                            address => _contacts.ResolveDisplayName(address, "app-state-flags"),
                            address => JidHelper.ResolveKind(address, _jids.IsSelfLinked(address)),
                            out _);

                        foreach (ChatItem chat in rows)
                        {
                            AppStateChatMutation.ApplyFlags(chat, item.Change, nowUnixMs);
                            item.Touched.Add(chat);
                        }
                    }

                    if (last)
                    {
                        ChatDisplayOrder.SortInPlace(_chatState.Chats);
                    }
                };

                if (lowUi != null)
                {
                    await lowUi.RunLowAsync(slice).ConfigureAwait(false);
                }
                else
                {
                    await _ui.RunAsync(slice).ConfigureAwait(false);
                }
            }

            for (int w = 0; w < work.Count; w++)
            {
                await PersistChatFlagsAsync(work[w]).ConfigureAwait(false);
            }

            _catalog.Schedule();
        }

        private async Task PersistChatFlagsAsync(ChatFlagWork item)
        {
            ChatFlagChange change = item.Change;
            if (change.TouchesAnything)
            {
                foreach (ChatItem chat in item.Touched)
                {
                    try
                    {
                        if (change.Pinned.HasValue)
                        {
                            string alias = null;
                            string normalizedRow = JidHelper.Normalize(chat.JID);
                            if (!string.IsNullOrWhiteSpace(normalizedRow))
                            {
                                _jids.TryGetAlias(normalizedRow, out alias);
                            }

                            IReadOnlyList<string> pinKeys = ChatPinStoreKeys.Merge(
                                ChatPinStoreKeys.For(chat.JID, _jids.GetCanonicalJid(chat.JID), alias),
                                ChatPinStoreKeys.For(item.Jid, _jids));
                            for (int i = 0; i < pinKeys.Count; i++)
                            {
                                await _chatStore.SetChatPinnedAsync(
                                    pinKeys[i],
                                    change.Pinned.Value,
                                    change.Pinned.Value ? chat.PinnedTimestamp : 0)
                                    .ConfigureAwait(false);
                            }
                        }

                        if (change.AppliesMute)
                        {
                            await _chatStore.SetMutedUntilAsync(chat.JID, change.MuteEndTimestamp)
                                .ConfigureAwait(false);
                        }

                        if (change.Archived.HasValue)
                        {
                            await _chatStore.SetStatusAsync(chat.JID, chat.Status)
                                .ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[ChatFacade] ChatStore upsert from app-state failed: " + ex.Message);
                    }
                }
            }

            if (change.Archived.HasValue && item.Touched.Count > 0)
            {
                ChatStatus status = change.Archived.Value ? ChatStatus.Archived : ChatStatus.Active;
                try
                {
                    await _chatPreviews.SetStatusAsync(
                            new List<string>(ChatPinStoreKeys.For(item.Canonical, _jids)),
                            status)
                        .ConfigureAwait(false);
                    _catalog.PersistRows(item.Touched);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[ChatFacade] Archive status persist failed: " + ex.Message);
                }
            }
        }

        private sealed class ChatFlagWork
        {
            public ChatFlagWork(string jid, string canonical, ChatFlagChange change)
            {
                Jid = jid;
                Canonical = canonical;
                Change = change;
            }

            public string Jid { get; }

            public string Canonical { get; }

            public ChatFlagChange Change { get; }

            public List<ChatItem> Touched { get; } = new List<ChatItem>();
        }

        public Task MarkReadAsync(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return Task.CompletedTask;
            }

            return MarkReadAsync(new MarkChatReadRequest
            {
                ChatJid = chat.JID,
                UnreadCount = chat.UnreadCount
            });
        }

        /// <inheritdoc />
        public async Task MarkReadAsync(MarkChatReadRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ChatJid))
            {
                return;
            }

            var unread = request.UnreadCount;
            var jid = _jids.GetCanonicalJid(request.ChatJid);
            var openSw = Stopwatch.StartNew();

            // Cleared first, and unconditionally: the badge is the part the user is looking at, it
            // should not wait for a round trip to disappear, and a PN/LID alias can leave a second
            // row carrying a count this one no longer has.
            await ClearUnreadForChatAsync(jid).ConfigureAwait(false);
            long clearMs = openSw.ElapsedMilliseconds;

            if (IsIconitoMode)
            {
                ClearPendingMarkRead(jid);
                DiagWrite(
                    "chat-open",
                    "mark-read",
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; clearMs=" + clearMs +
                    "; receipts=iconito-skipped");
                return;
            }

            if (!_account.IsAvailable || unread <= 0)
            {
                ClearPendingMarkRead(jid);
                DiagWrite(
                    "chat-open",
                    "mark-read",
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; clearMs=" + clearMs +
                    "; receipts=skipped");
                return;
            }

            var recent = CollectTail(jid, Math.Min(MaxMarkReadMessages, Math.Max(unread + 1, 1)));
            if (recent.Count == 0)
            {
                // Timeline may not be in ChatState yet (Prepare runs before Complete loads).
                SetPendingMarkRead(jid, unread);
                DiagWrite(
                    "chat-open",
                    "mark-read",
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; clearMs=" + clearMs +
                    "; receipts=no-tail");
                return;
            }

            ClearPendingMarkRead(jid);
            await SendMarkReadNetworkHalfAsync(jid, unread, recent, openSw, clearMs, "mark-read")
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Retries the network half of mark-read after the timeline hydrates, when Prepare saw an
        /// empty tail. No-op when Iconito Mode is on or nothing is pending for this chat.
        /// </summary>
        public async Task EnsurePendingMarkReadReceiptsAsync(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            var jid = _jids.GetCanonicalJid(chat.JID);
            if (IsIconitoMode)
            {
                ClearPendingMarkRead(jid);
                return;
            }

            int unread;
            lock (_pendingMarkReadGate)
            {
                if (!_pendingMarkReadUnreadByJid.TryGetValue(jid, out unread) || unread <= 0)
                {
                    return;
                }

                _pendingMarkReadUnreadByJid.Remove(jid);
            }

            if (!_account.IsAvailable)
            {
                DiagWrite(
                    "chat-open",
                    "mark-read-retry",
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; receipts=skipped");
                return;
            }

            var openSw = Stopwatch.StartNew();
            var recent = CollectTail(jid, Math.Min(MaxMarkReadMessages, Math.Max(unread + 1, 1)));
            if (recent.Count == 0)
            {
                DiagWrite(
                    "chat-open",
                    "mark-read-retry",
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; receipts=no-tail");
                return;
            }

            await SendMarkReadNetworkHalfAsync(jid, unread, recent, openSw, clearMs: 0, "mark-read-retry")
                .ConfigureAwait(false);
        }

        private bool IsIconitoMode =>
            _localSettings != null && _localSettings.Get<bool>(LocalSettingsConstants.IconitoMode);

        private void SetPendingMarkRead(string jid, int unread)
        {
            lock (_pendingMarkReadGate)
            {
                _pendingMarkReadUnreadByJid[jid] = unread;
            }
        }

        private void ClearPendingMarkRead(string jid)
        {
            lock (_pendingMarkReadGate)
            {
                _pendingMarkReadUnreadByJid.Remove(jid);
            }
        }

        private async Task SendMarkReadNetworkHalfAsync(
            string jid,
            int unread,
            List<ChatMessage> recent,
            Stopwatch openSw,
            long clearMs,
            string stage)
        {
            try
            {
                var incoming = recent.Where(m => !m.IsFromMe).ToList();
                if (incoming.Count > 0)
                {
                    await _account.MarkMessagesReadAsync(incoming.Select(ToReceiptTarget)).ConfigureAwait(false);
                }

                await _account.MarkChatReadAsync(jid, recent.Select(m => ToRangeMessage(jid, m))).ConfigureAwait(false);
                DiagWrite(
                    "chat-open",
                    stage,
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; clearMs=" + clearMs +
                    "; receiptMs=" + (openSw.ElapsedMilliseconds - clearMs) +
                    "; totalMs=" + openSw.ElapsedMilliseconds +
                    "; receipts=" + recent.Count);
            }
            catch (Exception ex)
            {
                // The badge stays cleared. It is the local reading of a fact the user already
                // acted on, and putting it back because the network was busy would be worse than
                // being briefly out of step with the phone.
                Debug.WriteLine("[ChatFacade] Mark read failed: " + ex.GetBaseException().Message);
                DiagWrite(
                    "chat-open",
                    stage,
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; unreadWas=" + unread +
                    "; clearMs=" + clearMs +
                    "; totalMs=" + openSw.ElapsedMilliseconds +
                    "; receipts=failed");
            }
        }

        /// <summary>
        /// Persists inbound <c>IsRead = 1</c> for this conversation (nullable column; no migration).
        /// Called after the first unread-divider layout so the chip survives the open paint.
        /// </summary>
        public async Task CommitInboundHistoryReadAsync(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID) || _historyMessages == null)
            {
                return;
            }

            try
            {
                IReadOnlyList<string> keys = ChatPinStoreKeys.For(chat.JID, _jids);
                await _historyMessages.MarkInboundReadAsync(keys).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] CommitInboundHistoryRead failed: " + ex.Message);
            }
        }

        public async Task DeleteChatAsync(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            var jid = _jids.GetCanonicalJid(chat.JID);

            // The range is read before anything is removed: it names the tail the deletion covers,
            // and after the local wipe there is nothing left to describe.
            var range = CollectTail(jid, MaxDeleteRangeMessages);

            if (_account.IsAvailable && range.Count > 0)
            {
                try
                {
                    await _account
                        .DeleteChatAsync(jid, range.Select(m => ToRangeMessage(jid, m)))
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Nothing was removed yet, so the chat is still intact and the user can retry.
                    // Wiping it here would leave this device disagreeing with the account forever:
                    // the deletion is never reported back as a state that could repair it.
                    var details =
                        "chatJid=" + chat.JID +
                        "; canonicalJid=" + jid +
                        "; rangeCount=" + range.Count;

                    Debug.WriteLine("[ChatFacade] Delete failed; " + details + Environment.NewLine + ex);
                    DiagRecordException(
                        "app-state",
                        "chat-delete-patch-failed",
                        ex,
                        details);

                    throw;
                }
            }
            else
            {
                // Offline, or a chat with no message to anchor the range - RC14's chatModify
                // requires lastMessages, so there is nothing valid to send. The chat goes away
                // here and the phone keeps it.
                Debug.WriteLine(
                    "[ChatFacade] Delete kept local: " +
                    (!_account.IsAvailable ? "no socket" : "no messages to build the range with"));
            }

            await ApplyAppStateDeleteChatAsync(jid).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task ApplyAppStateDeleteChatAsync(string jid)
        {
            string canonical = _jids.GetCanonicalJid(jid);
            if (string.IsNullOrWhiteSpace(canonical))
            {
                return;
            }

            List<string> keys = new List<string>(ChatPinStoreKeys.For(canonical, _jids));

            await _ui.RunAsync(() =>
            {
                foreach (ChatItem chat in _chatRows.FindConversation(canonical))
                {
                    if (chat != null)
                    {
                        _chatState.Chats.Remove(chat);
                    }
                }

                _chatState.MessagesByChat.Remove(canonical);
                _missingMessages.ForgetMissingMessagesForChat(canonical);
                _historyRequests.ForgetChat(canonical);
            }).ConfigureAwait(false);

            await _localAppState.ForgetChatStorageAsync(canonical, keys).ConfigureAwait(false);

            ChatUnreadSideEffects.AfterConversationUnreadChanged(
                ChatUnreadTally.TotalAcrossConversations(_chatState.Chats, _jids.GetCanonicalJid),
                canonicalJid: null,
                chatUnread: 0,
                dirtyRows: null,
                total => _notifications?.UpdateBadge(total),
                updateShortcutUnread: null,
                persistRows: null);
            _offlineReplay.SchedulePersist();
        }

        // ---------------------------------------------------------------------
        // Local state of the list
        //
        // None of these talk to the account. They are the parts of "the chat as a whole" that the
        // UI asks about without changing anything the phone would need to hear, and they forward
        // to the client because that is still where the rows live (phase 3.9).
        // ---------------------------------------------------------------------

        public void StartNewChat(string jid, string displayName = null)
        {
            SeedNewListRow(jid, displayName, communityHub: false);
        }

        public void StartNewCommunity(string parentJid, string displayName)
        {
            SeedNewListRow(parentJid, displayName, communityHub: true);
        }

        private void SeedNewListRow(string jid, string displayName, bool communityHub)
        {
            if (string.IsNullOrEmpty(jid))
            {
                return;
            }

            string normalized = JidHelper.Normalize(jid);
            string resolvedName = !string.IsNullOrWhiteSpace(displayName)
                ? displayName.Trim()
                : _contacts.ResolveDisplayName(jid, "chat");
            string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
            ChatKind kind = JidHelper.ResolveKind(normalized, _jids.IsSelfLinked(normalized));
            DateTime now = DateTime.UtcNow;

            _ = _ui.RunAsync(() =>
            {
                foreach (ChatItem chat in _chatState.Chats)
                {
                    if (chat != null && string.Equals(JidHelper.Normalize(chat.JID), normalized, StringComparison.Ordinal))
                    {
                        if (communityHub && !chat.IsCommunityParent)
                        {
                            chat.IsCommunityParent = true;
                            PersistChatListRows(new[] { chat });
                        }

                        return;
                    }
                }

                ChatItem seeded = communityHub
                    ? NewChatListSeed.BuildCommunityHub(normalized, resolvedName, kind, now, yesterday)
                    : NewChatListSeed.Build(normalized, resolvedName, kind, now, yesterday);
                _chatState.Chats.Insert(0, seeded);
                PersistChatListRows(new[] { seeded });
                RequestChatListDedup(communityHub ? "start-new-community" : "start-new-chat");
            });
        }

        public void SetActiveChatJid(string jid)
        {
            _activeChat.Open(jid);
        }

        /// <remarks>
        /// Memory + badge first. Shortcuts and the preview-slice write are deferred: first group
        /// open used to pay SecondaryTile.Exists + PersistRows on the same UI turn as paint
        /// (2nd open is warm / unread already 0). A full catalogue save here rewrote every
        /// chat preview and took seconds on Mobile eMMC.
        /// </remarks>
        public async Task ClearUnreadForChatAsync(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return;
            }

            string canonical = _jids.GetCanonicalJid(jid);
            if (string.IsNullOrWhiteSpace(canonical))
            {
                return;
            }

            var sw = Stopwatch.StartNew();
            List<ChatItem> changed = null;
            // High priority: Normal hops sit behind tip-swapped / catalog snapshot on Mobile and
            // MarkRead then reports clearMs of tens of seconds while the badge stays lit.
            Action clearUnread = () =>
                changed = ChatUnreadTally.Clear(_chatRows.FindConversation(canonical));
            if (_urgentUi != null)
            {
                await _urgentUi.RunUrgentAsync(clearUnread).ConfigureAwait(false);
            }
            else
            {
                await _ui.RunAsync(clearUnread).ConfigureAwait(false);
            }

            long clearMs = sw.ElapsedMilliseconds;
            if (changed == null || changed.Count == 0)
            {
                return;
            }

            int total = GetTotalUnreadCount();
            try
            {
                _notifications?.UpdateBadge(total);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Badge update failed: " + ex.Message);
            }

            DiagWrite(
                "chat-open",
                "clear-unread",
                "chat=" + DiagnosticJidMask.Apply(canonical) +
                "; rows=" + changed.Count +
                "; clearMs=" + clearMs +
                "; deferredSideEffects=True");

            ScheduleDeferredUnreadDiskAndShortcuts(canonical, chatUnread: 0, changed, total);
        }

        /// <summary>
        /// Tile + preview-slice after the open critical path. First SecondaryTile.Exists and a
        /// contended catalog lock were freezing the first group open on Mobile ARM.
        /// </summary>
        private void ScheduleDeferredUnreadDiskAndShortcuts(
            string canonical,
            int chatUnread,
            IList<ChatItem> dirtyRows,
            int totalUnread)
        {
            if (dirtyRows == null || dirtyRows.Count == 0)
            {
                return;
            }

            List<ChatItem> rows = dirtyRows as List<ChatItem> ?? new List<ChatItem>(dirtyRows);
            string chatKey = canonical;
            int unread = chatUnread;
            int total = totalUnread;
            _ = Task.Run(() =>
            {
                var sideSw = Stopwatch.StartNew();
                try
                {
                    ChatUnreadSideEffects.AfterConversationUnreadChanged(
                        total,
                        chatKey,
                        unread,
                        rows,
                        updateBadge: null,
                        updateShortcutUnread: (shortcutJid, count) =>
                        {
                            try
                            {
                                _shortcuts.UpdateChatUnread(shortcutJid, count);
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine(
                                    "[ChatFacade] Shortcut unread update failed: " + ex.Message);
                            }
                        },
                        persistRows: slice => _catalog.PersistRows(slice));
                    DiagWrite(
                        "chat-open",
                        "clear-unread-side-effects",
                        "chat=" + DiagnosticJidMask.Apply(chatKey) +
                        "; rows=" + rows.Count +
                        "; elapsedMs=" + sideSw.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        "[ChatFacade] Deferred unread side effects failed: " + ex.Message);
                }
            });
        }

        public int GetTotalUnreadCount()
        {
            try
            {
                return ChatUnreadTally.TotalAcrossConversations(_chatState.Chats, _jids.GetCanonicalJid);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Unread total failed: " + ex.Message);
                return 0;
            }
        }

        /// <inheritdoc />
        public void SyncListStripFromTimeline(
            ChatItem chat,
            string requestedJid,
            IReadOnlyList<ChatMessage> visibleMessages)
        {
            if (chat == null)
            {
                return;
            }

            string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
            string selfLabel = _strings.Get("Chat_SelfFallbackName", "You");
            ChatMessage tip = TimelineListStrip.PickTip(visibleMessages);
            if (tip == null)
            {
                _ = ReconcileChatPreviewsFromSqliteAsync(new[] { requestedJid }, "chat-open-empty");
                return;
            }

            bool isGroup = chat.IsGroup ||
                (chat.JID ?? string.Empty).EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
            string rawPreview = ChatPreviewNormalizer.FormatListPreview(tip, isGroup);
            string stripParticipant = isGroup
                ? ParticipantStripIdentity.PreferForDisplay(
                    tip.ParticipantJid,
                    _jids.GetCanonicalJid(tip.ParticipantJid))
                : null;
            string authorPrefix = ChatPreviewNormalizer.FormatListAuthorPrefix(
                tip,
                isGroup,
                selfLabel,
                stripParticipant);
            ChatPreviewNormalizer.Normalize(
                rawPreview,
                ChatPreviewNormalizer.InferKindFromMessage(tip),
                out var previewKind,
                out var preview);
            MessageSendState sendState = HistoryLiveMessageMapper.FromStatus(tip.Status, tip.IsFromMe);
            string senderName = tip.IsFromMe ? null : tip.SenderName;

            if (TimelineListStrip.ShouldReplace(chat, tip, preview, previewKind, authorPrefix, sendState))
            {
                DateTime tipUtc = WhatsAppMapper.ToUtc(tip.Timestamp);
                chat.LastMessage = preview;
                chat.LastMessageAuthor = authorPrefix;
                chat.LastMessageKind = previewKind;
                chat.LastMessageMentionedJids = tip.MentionedJids != null && tip.MentionedJids.Count > 0
                    ? new List<string>(tip.MentionedJids)
                    : null;
                chat.LastMessageIsFromMe = tip.IsFromMe;
                chat.LastMessageSendState = sendState;
                chat.LastMessageId = tip.Id;
                chat.LastMessageTimestampUtc = tipUtc;
                chat.Timestamp = WhatsAppMapper.FormatTimestamp(tip.Timestamp, yesterday);
                LiveChatPreviewApplier.ApplyAuthorParts(chat, stripParticipant, senderName, authorPrefix);
                PersistChatListRows(new[] { chat });
                Debug.WriteLine(
                    "[ChatFacade] List preview from newest tip id=" + (tip.Id ?? "?") +
                    " fromMe=" + tip.IsFromMe + " ts=" + tipUtc.ToString("O"));
            }
            else if (isGroup &&
                     !string.IsNullOrWhiteSpace(tip.Id) &&
                     string.Equals(chat.LastMessageId, tip.Id, StringComparison.Ordinal))
            {
                LiveChatPreviewApplier.ApplyAuthorParts(chat, stripParticipant, senderName, authorPrefix);
                PersistChatListRows(new[] { chat });
            }

            _ = ReconcileChatPreviewsFromSqliteAsync(new[] { requestedJid }, "chat-open");
        }

        public void PersistChatListRows(IList<ChatItem> chats)
        {
            if (chats == null || chats.Count == 0)
            {
                return;
            }

            _catalog.PersistRows(chats);
        }

        public Task ReconcileChatPreviewsFromSqliteAsync(
            IReadOnlyList<string> chatJids = null,
            string reason = null,
            CancellationToken cancellationToken = default)
        {
            return ReconcileChatPreviewsFromSqliteCoreAsync(
                chatJids,
                reason,
                forceFull: false,
                cancellationToken);
        }

        /// <summary>
        /// Full-list tip walks are single-flight + cool-down coalesced so post-replay and
        /// deferred-startup do not paint every row twice. Chunked (jid list) walks bypass
        /// that gate. <paramref name="forceFull"/> wins after structural list edits.
        /// </summary>
        private async Task ReconcileChatPreviewsFromSqliteCoreAsync(
            IReadOnlyList<string> chatJids,
            string reason,
            bool forceFull,
            CancellationToken cancellationToken = default)
        {
            bool isFull = chatJids == null || chatJids.Count == 0;
            if (!isFull)
            {
                await ApplySqlitePreviewReconcileAsync(chatJids, reason, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            // A cancellable list walk must not join (or be joined as) the background
            // full pass: leaving the list would otherwise abort post-replay tips.
            if (cancellationToken.CanBeCanceled)
            {
                await ApplySqlitePreviewReconcileAsync(null, reason, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            if (!forceFull &&
                FullChatPreviewReconcileGate.ShouldSkipDuplicateFull(
                    _lastFullPreviewReconcileUtc,
                    DateTime.UtcNow,
                    FullChatPreviewReconcileGate.DefaultCoolDown,
                    listStructureChanged: false))
            {
                WritePreviewTipDiag(
                    "reconcile-coalesced",
                    "reason=" + (reason ?? "unknown") + "; mode=cool-down");
                return;
            }

            // Claim or join. A forced walk that joined an older pass retries once so tips
            // land after structural edits that ran while that pass was in flight.
            bool retriedAfterJoin = false;
            while (true)
            {
                Task existing;
                Task ours = null;
                lock (_fullPreviewReconcileGate)
                {
                    existing = _inflightFullPreviewReconcile;
                    if (existing == null)
                    {
                        ours = RunFullPreviewReconcileAsync(reason);
                        _inflightFullPreviewReconcile = ours;
                    }
                }

                if (existing != null)
                {
                    await existing.ConfigureAwait(false);
                    if (!forceFull || retriedAfterJoin)
                    {
                        WritePreviewTipDiag(
                            "reconcile-coalesced",
                            "reason=" + (reason ?? "unknown") + "; mode=joined-inflight");
                        return;
                    }

                    retriedAfterJoin = true;
                    continue;
                }

                await ours.ConfigureAwait(false);
                return;
            }
        }

        private async Task RunFullPreviewReconcileAsync(string reason)
        {
            try
            {
                await ApplySqlitePreviewReconcileAsync(null, reason, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                lock (_fullPreviewReconcileGate)
                {
                    _inflightFullPreviewReconcile = null;
                    _lastFullPreviewReconcileUtc = DateTime.UtcNow;
                }
            }
        }

        private async Task ApplySqlitePreviewReconcileAsync(
            IReadOnlyList<string> chatJids,
            string reason,
            CancellationToken cancellationToken = default)
        {
            int updated = await _sqlitePreviews.ReconcileAsync(chatJids, reason, cancellationToken)
                .ConfigureAwait(false);
            if (updated <= 0)
            {
                return;
            }

            // Tip reconcile is local SQLite noise — do not stamp FULL_HISTORY catch-up
            // progress (that stuck "Synchronizing history…" on quiet accounts). Still
            // flush the catalogue when a tip actually moved.
            _offlineReplay.SchedulePersist();
        }

        private void WritePreviewTipDiag(string eventName, string details)
        {
            if (_diagnostics != null)
            {
                _diagnostics.Write("preview-tip", eventName, details);
            }
        }

        public async Task RefreshChatPreviewAsync(
            string chatJid,
            string previewText,
            DateTime timestamp,
            bool isFromMe,
            ChatPreviewKind? kindHint = null,
            string authorPrefix = null,
            string participantJid = null,
            string senderName = null)
        {
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                return;
            }

            await _ui.RunAsync(() =>
            {
                IReadOnlyList<ChatItem> rows = _chatRows.FindConversation(chatJid);
                if (rows == null || rows.Count == 0)
                {
                    return;
                }

                string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
                MessageSendState sendState = isFromMe
                    ? MessageSendState.Sent
                    : MessageSendState.NotApplicable;
                ChatItem preferred = null;

                foreach (ChatItem row in rows)
                {
                    if (row == null)
                    {
                        continue;
                    }

                    if (LiveChatPreviewApplier.ApplyIfNewer(
                        row,
                        previewText,
                        timestamp,
                        false,
                        kindHint,
                        authorPrefix,
                        mentionedJids: null,
                        isFromMe,
                        sendState,
                        messageId: null,
                        yesterday,
                        participantJid,
                        senderName))
                    {
                        preferred = preferred ?? row;
                    }
                }

                if (preferred != null)
                {
                    ChatDisplayOrder.Reposition(_chatState.Chats, preferred);
                }
            }).ConfigureAwait(false);
        }

        public async Task RefreshAllChatPreviewsFromStoredAsync(string reason)
        {
            int updated = await _storedPreviews.RefreshAsync(reason).ConfigureAwait(false);
            if (updated > 0)
            {
                Debug.WriteLine($"[ChatFacade] Bulk preview refresh ({reason}): updated {updated} chat previews");
            }
        }

        public async Task ReconcileChatListFromStoredAsync(string reason)
        {
            StoredChatPreviewReconcileResult result =
                await _storedPreviews.ReconcileAsync(reason).ConfigureAwait(false);
            Debug.WriteLine(
                $"[ChatFacade] Reconciled {result.Refreshed} chat previews from cached messages " +
                $"(created={result.Created}, reason={reason})");
        }

        /// <inheritdoc />
        public async Task NotifyPostReplayMaintenanceAsync(
            int offlineCount,
            bool runDelayedBulkRepair,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Full heal waits out progressive tip flush + post-flush quiet so Low slices
            // do not queue behind tip/name Normal (82908f3f: ui-slice-slow swapped=0 for 18–86s).
            await _uiHolds.BeginRun("post-replay")
                .WaitAsync(UiWorkKind.SilentNames, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await ReconcileChatPreviewsFromSqliteAsync(null, "post-replay")
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    "[ChatFacade] Post-replay preview reconcile failed: " + ex.Message);
            }

            if (!runDelayedBulkRepair)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await ReconcileChatListFromStoredAsync(
                "delayed-offline-repair:" + offlineCount).ConfigureAwait(false);
            await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            await RefreshAllChatPreviewsFromStoredAsync("delayed-post-offline-drain")
                .ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task NotifyDeferredStartupListRepairAsync()
        {
            bool deduped = await RunChatListDedupAsync("deferred-startup").ConfigureAwait(false);
            bool repaired = await RepairLegacyDeletedPreviewsCoreAsync().ConfigureAwait(false);
            // Mere dedupe merge must not forceFull (journal f2c3cb61: 270×2 tip walks).
            // Legacy tip repair still forces; otherwise cool-down skips after persisted-ui.
            await ReconcileChatPreviewsFromSqliteCoreAsync(
                    null,
                    "deferred-startup",
                    forceFull: TipUiPipelineGate.ShouldForceDeferredStartupFullHeal(
                        deduped,
                        repaired))
                .ConfigureAwait(false);
        }

        public Task MergeDuplicateChatsAsync(string lidJid, string pnJid)
        {
            return _aliasMerge.MergeAsync(lidJid, pnJid);
        }

        public void RequestAliasChatMerge(string lidJid, string pnJid)
        {
            _ = _aliasMerge.MergeAsync(lidJid, pnJid);
        }

        /// <inheritdoc />
        public async Task CollapseTransientDirectChatAsync(
            string transientJid,
            string canonicalJid,
            string reason)
        {
            ChatListTransientCollapseResult collapsed =
                await _aliasMerge.CollapseTransientAsync(transientJid, canonicalJid)
                    .ConfigureAwait(false);
            if (!collapsed.Merged)
            {
                return;
            }

            Debug.WriteLine(
                "[ChatFacade] Collapsed transient direct chat " + collapsed.TransientJid +
                " into " + collapsed.CanonicalJid + " (" + (reason ?? string.Empty) + ")");

            _missingMessages.ForgetMissingMessagesForChat(collapsed.TransientJid);

            if (collapsed.CanonicalMessages.Count > 0)
            {
                await _historyMessages.UpsertLiveMessagesAsync(
                        collapsed.CanonicalJid,
                        collapsed.CanonicalMessages)
                    .ConfigureAwait(false);
            }

            try
            {
                await _messageStore.DeleteChatMessagesAsync(collapsed.TransientJid)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    "[ChatFacade] Transient chat message delete failed: " + ex.Message);
            }

            _identity.PersistNow(reason ?? "transient-collapse");
        }

        public void RequestChatListDedup(string reason)
        {
            _ = DeduplicateChatListAsync(reason);
        }

        public Task DeduplicateChatListAsync(string reason) => RunChatListDedupAsync(reason);

        /// <returns>True when rows were merged (tip ownership may have moved).</returns>
        private async Task<bool> RunChatListDedupAsync(string reason)
        {
            ChatListDeduperResult result = await _deduper.RunAsync(reason ?? "facade").ConfigureAwait(false);
            if (result.Merged <= 0 && result.NormalizedKeys <= 0)
            {
                return false;
            }

            Debug.WriteLine(
                $"[ChatFacade] Deduplicated {result.Merged} duplicate chat entries and normalized " +
                $"{result.NormalizedKeys} message caches (reason={reason})");
            _catalog.Schedule();
            _chatState.NotifyDisplayNamesChanged();
            _contacts.NotifyDisplayNamesUpdated();
            if (result.Merged > 0)
            {
                _identity.PersistNow("dedupe:" + (reason ?? "facade"));
            }

            return result.Merged > 0;
        }

        public async Task ShowLocalSendPreviewAsync(
            string chatJid,
            string preview,
            DateTime timestamp,
            ChatPreviewKind? kindHint = null,
            IList<string> mentionedJids = null,
            string messageId = null,
            string status = null)
        {
            string canonicalJid = _jids.GetCanonicalJid(JidHelper.Normalize(chatJid));
            if (string.IsNullOrWhiteSpace(canonicalJid))
            {
                return;
            }

            string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
            await _ui.RunAsync(() =>
            {
                // PN and LID may briefly be two rows; tip every alias, then lift the preferred one.
                LocalSendChatPreview.ApplyToAliasRows(
                    _chatState.Chats,
                    _chatRows.FindConversation(canonicalJid),
                    canonicalJid,
                    () => _contacts.ResolveDisplayName(canonicalJid, "local-send"),
                    () => JidHelper.ResolveKind(canonicalJid, _jids.IsSelfLinked(canonicalJid)),
                    preview,
                    timestamp,
                    kindHint,
                    mentionedJids,
                    messageId,
                    HistoryLiveMessageMapper.FromStatus(status ?? ChatMessage.StatusPending, true),
                    yesterday);
            }).ConfigureAwait(false);

            RequestChatListDedup("local-send-preview");
            _catalog.Schedule();
        }

        public Task RepairLegacyDeletedPreviewsAsync() =>
            RepairLegacyDeletedPreviewsCoreAsync();

        /// <returns>True when at least one suspect tip was rewritten or cleared.</returns>
        private async Task<bool> RepairLegacyDeletedPreviewsCoreAsync()
        {
            // Builds before v5.14 could persist a replayed revoke envelope as a new
            // "[Message Deleted]" row with DateTime.Now. Repair only those known-bad
            // tips and leave normal chats untouched.
            List<ChatItem> suspicious = null;
            await _ui.RunAsync(() =>
            {
                suspicious = new List<ChatItem>();
                foreach (ChatItem chat in _chatState.Chats)
                {
                    if (LegacyDeletedPreview.IsSuspect(chat))
                    {
                        suspicious.Add(chat);
                    }
                }
            }).ConfigureAwait(false);

            if (suspicious == null || suspicious.Count == 0)
            {
                return false;
            }

            string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
            string selfLabel = _strings.Get("Chat_SelfFallbackName", "You");
            bool changed = false;

            foreach (ChatItem chat in suspicious)
            {
                try
                {
                    string jid = _jids.GetCanonicalJid(chat.JID);
                    IReadOnlyList<HistoryMessage> recentRows =
                        await _historyMessages.GetForChatAsync(jid, 120).ConfigureAwait(false);
                    List<ChatMessage> mapped = null;
                    if (recentRows != null)
                    {
                        mapped = new List<ChatMessage>(recentRows.Count);
                        for (int i = 0; i < recentRows.Count; i++)
                        {
                            ChatMessage m = HistoryMessageMapper.ToChatMessage(recentRows[i]);
                            if (m != null)
                            {
                                mapped.Add(m);
                            }
                        }
                    }

                    ChatMessage replacement = LegacyDeletedPreview.PickReplacement(mapped, DateTime.UtcNow);

                    await _ui.RunAsync(() =>
                    {
                        IReadOnlyList<ChatItem> rows = _chatRows.FindConversation(jid);
                        for (int i = 0; i < rows.Count; i++)
                        {
                            ChatItem row = rows[i];
                            if (row == null)
                            {
                                continue;
                            }

                            if (replacement != null)
                            {
                                bool isGroup = jid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase)
                                    || (row.JID ?? string.Empty).EndsWith("@g.us", StringComparison.OrdinalIgnoreCase)
                                    || row.IsGroup;
                                LiveChatPreviewApplier.ApplyIfNewer(
                                    row,
                                    ChatPreviewNormalizer.FormatListPreview(replacement, isGroup),
                                    replacement.Timestamp,
                                    force: true,
                                    ChatPreviewNormalizer.InferKindFromMessage(replacement),
                                    ChatPreviewNormalizer.FormatListAuthorPrefix(
                                        replacement,
                                        isGroup,
                                        selfLabel,
                                        _jids.GetCanonicalJid(replacement.ParticipantJid)),
                                    replacement.MentionedJids,
                                    replacement.IsFromMe,
                                    HistoryLiveMessageMapper.FromStatus(replacement.Status, replacement.IsFromMe),
                                    replacement.Id,
                                    yesterday,
                                    isGroup
                                        ? ParticipantStripIdentity.PreferForDisplay(
                                            replacement.ParticipantJid,
                                            _jids.GetCanonicalJid(replacement.ParticipantJid))
                                        : null,
                                    isGroup && !replacement.IsFromMe ? replacement.SenderName : null);
                            }
                            else
                            {
                                ChatPreviewTip.Clear(row);
                            }
                        }

                        ChatDisplayOrder.SortInPlace(_chatState.Chats);
                    }).ConfigureAwait(false);
                    changed = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        "[ChatFacade] Legacy deleted-preview repair failed for " + chat.JID + ": " + ex.Message);
                }

                await Task.Yield();
            }

            if (!changed)
            {
                return false;
            }

            try
            {
                List<ChatItem> snapshot = null;
                await _ui.RunAsync(() =>
                {
                    snapshot = new List<ChatItem>();
                    foreach (ChatItem c in _chatState.Chats)
                    {
                        if (c != null)
                        {
                            snapshot.Add(c);
                        }
                    }
                }).ConfigureAwait(false);
                _catalog.PersistRows(snapshot ?? new List<ChatItem>());
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Legacy preview catalogue persist failed: " + ex.Message);
            }

            try
            {
                _messageStore.ClearMemoryCache();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] ClearMemoryCache after legacy preview repair failed: " + ex.Message);
            }

            _resolveHistory()?.NotifyHistorySyncReceived(null);
            _offlineReplay.SchedulePersist();
            return true;
        }

        public async Task<LiveIncomingChatListApplyResult> ApplyLiveIncomingChatListAsync(
            LiveIncomingChatListApplyRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ChatJid))
            {
                return new LiveIncomingChatListApplyResult();
            }

            // Normalize legacy CountsAsUnread onto UnreadDelta once so coalesce merge is stable.
            if (request.UnreadDelta == 0 && request.CountsAsUnread)
            {
                request.UnreadDelta = 1;
            }

            string key = _jids.GetCanonicalJid(request.ChatJid) ?? request.ChatJid;
            TaskCompletionSource<LiveIncomingChatListApplyResult> waiter = null;
            bool runPump;
            lock (_liveStripGate)
            {
                LiveStripCoalesceSlot slot;
                if (_liveStripByJid.TryGetValue(key, out slot))
                {
                    if (slot.Queued == null)
                    {
                        slot.Queued = request;
                    }
                    else
                    {
                        LiveIncomingStripCoalesce.Merge(slot.Queued, request);
                    }

                    waiter = new TaskCompletionSource<LiveIncomingChatListApplyResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    slot.Waiters.Add(waiter);
                    runPump = false;
                }
                else
                {
                    slot = new LiveStripCoalesceSlot { Inflight = request };
                    _liveStripByJid[key] = slot;
                    runPump = true;
                }
            }

            if (!runPump)
            {
                return await waiter.Task.ConfigureAwait(false);
            }

            LiveIncomingChatListApplyResult last = new LiveIncomingChatListApplyResult();
            try
            {
                while (true)
                {
                    LiveIncomingChatListApplyRequest toApply;
                    lock (_liveStripGate)
                    {
                        LiveStripCoalesceSlot slot;
                        if (!_liveStripByJid.TryGetValue(key, out slot) || slot.Inflight == null)
                        {
                            break;
                        }

                        toApply = slot.Inflight;
                    }

                    last = await ApplyLiveIncomingChatListCoreAsync(toApply).ConfigureAwait(false);

                    List<TaskCompletionSource<LiveIncomingChatListApplyResult>> completedWaiters = null;
                    bool more;
                    lock (_liveStripGate)
                    {
                        LiveStripCoalesceSlot slot;
                        if (!_liveStripByJid.TryGetValue(key, out slot))
                        {
                            break;
                        }

                        if (slot.Queued != null)
                        {
                            slot.Inflight = slot.Queued;
                            slot.Queued = null;
                            more = true;
                        }
                        else
                        {
                            completedWaiters = slot.Waiters.Count > 0
                                ? new List<TaskCompletionSource<LiveIncomingChatListApplyResult>>(slot.Waiters)
                                : null;
                            _liveStripByJid.Remove(key);
                            more = false;
                        }
                    }

                    if (completedWaiters != null)
                    {
                        for (int i = 0; i < completedWaiters.Count; i++)
                        {
                            completedWaiters[i].TrySetResult(last);
                        }
                    }

                    if (!more)
                    {
                        return last;
                    }
                }
            }
            catch (Exception ex)
            {
                List<TaskCompletionSource<LiveIncomingChatListApplyResult>> failedWaiters = null;
                lock (_liveStripGate)
                {
                    LiveStripCoalesceSlot slot;
                    if (_liveStripByJid.TryGetValue(key, out slot))
                    {
                        failedWaiters = slot.Waiters.Count > 0
                            ? new List<TaskCompletionSource<LiveIncomingChatListApplyResult>>(slot.Waiters)
                            : null;
                        _liveStripByJid.Remove(key);
                    }
                }

                if (failedWaiters != null)
                {
                    for (int i = 0; i < failedWaiters.Count; i++)
                    {
                        failedWaiters[i].TrySetException(ex);
                    }
                }

                throw;
            }

            return last;
        }

        private async Task<LiveIncomingChatListApplyResult> ApplyLiveIncomingChatListCoreAsync(
            LiveIncomingChatListApplyRequest request)
        {
            int unreadDelta = LiveIncomingStripCoalesce.EffectiveUnread(request);

            LiveIncomingChatListApplyResult result = new LiveIncomingChatListApplyResult();
            // Tip at High priority; Reposition (store Move → VisibleChats.Move) at Normal and
            // not awaited — toast/Live Tile must not wait on list layout. Callers on the live
            // pump must not await this for stage=route — MessageFacade detaches strip+toast.
            ChatItem chatForReorder = null;
            var tipElapsed = Stopwatch.StartNew();
            await RunLiveStripAsync(() =>
            {
                ChatItem chat = ApplyStripOnUiThread(
                    request.ChatJid,
                    request.PreviewText,
                    request.Timestamp,
                    request.PreviewKind,
                    request.AuthorPrefix,
                    request.MentionedJids,
                    request.IsFromMe,
                    request.SendState,
                    request.MessageId,
                    unreadDelta,
                    request.IsGroup,
                    request.AliasLid,
                    request.AliasPn,
                    createAtFront: true,
                    reposition: false,
                    out _,
                    request.ParticipantJid,
                    request.SenderName,
                    request.HasCitation);

                result.Chat = chat;
                result.DisplayName = chat != null ? chat.Name : null;
                result.TotalUnread = GetTotalUnreadCount();
                chatForReorder = chat;
            }).ConfigureAwait(false);
            tipElapsed.Stop();
            if (tipElapsed.ElapsedMilliseconds >= 1000)
            {
                DiagWrite(
                    "messages",
                    "live-strip-ui-slow",
                    "jid=" + request.ChatJid +
                    "; phase=tip; elapsedMs=" + tipElapsed.ElapsedMilliseconds);
            }
            else if (tipElapsed.ElapsedMilliseconds >= 300)
            {
                DiagWrite(
                    "messages",
                    "strip-tip",
                    "jid=" + request.ChatJid +
                    "; elapsedMs=" + tipElapsed.ElapsedMilliseconds);
            }

            if (chatForReorder != null)
            {
                bool preferFrugal =
                    PreferFrugal;
                if (LiveIncomingStripUiPolicy.SkipCatalogueReposition(preferFrugal))
                {
                    // Soft-invalidate Visible order — same as offline softOrder. Avoids
                    // Normal Reposition Moves stacking behind Urgent tip paint on Mobile.
                    RaiseVisibleOrderInvalidated();
                }
                else
                {
                    ChatItem toReorder = chatForReorder;
                    string reorderJid = request.ChatJid;
                    _ = _ui.RunAsync(() =>
                    {
                        var reorderElapsed = Stopwatch.StartNew();
                        ChatItem hub = BumpCommunityHubFromLinkedChild(toReorder);
                        ChatDisplayOrder.Reposition(_chatState.Chats, hub ?? toReorder);
                        reorderElapsed.Stop();
                        if (reorderElapsed.ElapsedMilliseconds >= 300)
                        {
                            DiagWrite(
                                "messages",
                                "strip-reorder",
                                "jid=" + reorderJid +
                                "; elapsedMs=" + reorderElapsed.ElapsedMilliseconds);
                        }
                    });
                }
            }

            return result;
        }

        private Task RunLiveStripAsync(Action action)
        {
            if (_urgentUi != null)
            {
                return _urgentUi.RunUrgentAsync(action);
            }

            return _ui.RunAsync(action);
        }

        /// <summary>Applies tips whose unread was already decided at record time.</summary>
        private async Task ApplyOfflineReplayChatSummariesAsync(
            IReadOnlyList<OfflineReplayChatSummary> summaries,
            string reason)
        {
            if (summaries == null || summaries.Count == 0)
            {
                return;
            }

            // Tip → author alias off UI (shared session cache) → then cheap paint.
            string selfFallback = _strings != null
                ? _strings.Get("Chat_SelfFallbackName", "You")
                : "You";
            OfflineReplayTipAuthorPrepare.EnrichBatch(
                summaries,
                _tipAuthorCache,
                jid => _jids.GetCanonicalJid(jid),
                jid => _contacts.ResolveDisplayName(jid, "strip"),
                selfFallback);

            int created = 0;
            int updated = 0;
            int unreadAdded = 0;
            var reorderRows = new List<ChatItem>();
            var touchedJids = new List<string>(summaries.Count);
            bool preferFrugal =
                PreferFrugal;

            for (int start = 0; start < summaries.Count; start += OfflineReplayUiSliceSize)
            {
                int sliceStart = start;
                int sliceEnd = Math.Min(summaries.Count, start + OfflineReplayUiSliceSize);
                int sliceCreated = 0;
                int sliceUpdated = 0;
                int sliceUnread = 0;

                Action paint = () =>
                {
                    for (int i = sliceStart; i < sliceEnd; i++)
                    {
                        OfflineReplayChatSummary summary = summaries[i];
                        if (summary == null || string.IsNullOrWhiteSpace(summary.Jid))
                        {
                            continue;
                        }

                        bool createdRow;
                        ChatItem preferred = ApplyStripOnUiThread(
                            summary.Jid,
                            summary.Preview ?? string.Empty,
                            summary.Timestamp,
                            summary.Kind,
                            summary.AuthorPrefix,
                            mentionedJids: null,
                            summary.IsFromMe,
                            HistoryLiveMessageMapper.FromStatus(summary.Status, summary.IsFromMe),
                            messageId: null,
                            summary.UnreadDelta,
                            summary.IsGroup,
                            aliasLid: null,
                            aliasPn: null,
                            createAtFront: false,
                            reposition: false,
                            out createdRow,
                            summary.ParticipantJid,
                            summary.SenderName,
                            summary.HasCitation);

                        if (createdRow)
                        {
                            sliceCreated++;
                        }

                        if (preferred != null && summary.Timestamp != DateTime.MinValue)
                        {
                            sliceUpdated++;
                            CollectOfflineReplayReorderTarget(preferred, reorderRows);
                        }

                        if (summary.UnreadDelta > 0)
                        {
                            sliceUnread += summary.UnreadDelta;
                        }

                        if (!string.IsNullOrWhiteSpace(summary.Jid))
                        {
                            touchedJids.Add(summary.Jid);
                        }
                    }
                };

                // Tip paint stays on Normal — Low put tips behind alias drain (f2c3cb61 15–25s).
                await _ui.RunAsync(paint).ConfigureAwait(false);

                created += sliceCreated;
                updated += sliceUpdated;
                unreadAdded += sliceUnread;

                if (sliceEnd < summaries.Count)
                {
                    await Task.Delay(OfflineReplayUiSliceGap).ConfigureAwait(false);
                }
            }

            bool skipCatalogueReposition =
                OfflineReplayUiPolicy.SkipCatalogueReposition(preferFrugal);
            int repositioned = 0;

            if (!skipCatalogueReposition)
            {
                for (int start = 0; start < reorderRows.Count; start += OfflineReplayReorderSliceSize)
                {
                    int from = start;
                    int end = Math.Min(reorderRows.Count, start + OfflineReplayReorderSliceSize);
                    await _ui.RunAsync(() =>
                    {
                        // Reposition only tip-updated rows (and bumped community hubs). Full SortInPlace
                        // Moved projected-away children too → incremental-move-miss → BuildVisibleRefreshSource
                        // storms on Mobile Low during replay-progressive.
                        for (int i = from; i < end; i++)
                        {
                            ChatDisplayOrder.Reposition(_chatState.Chats, reorderRows[i]);
                        }
                    }).ConfigureAwait(false);

                    repositioned += end - from;
                    if (end < reorderRows.Count)
                    {
                        await Task.Delay(OfflineReplayUiSliceGap).ConfigureAwait(false);
                    }
                }
            }

            // Badge + journal only on this hop. Soft-order repair must not nest here —
            // HasThreadAccess would run RequestVisibleOrderRepair inline and attribute
            // multi-second Visible Moves to ApplyOfflineReplay (journal 82908f3f ~21–31s).
            // Same split as live PreferFrugal: tip hop first, RaiseVisibleOrderInvalidated after.
            bool softOrder = skipCatalogueReposition && reorderRows.Count > 0;
            await _ui.RunAsync(() =>
            {
                int totalUnread = GetTotalUnreadCount();
                if (_notifications != null)
                {
                    _notifications.UpdateBadge(totalUnread);
                }

                DiagWrite(
                    "messages",
                    "offline-summary-applied",
                    "reason=" + (reason ?? string.Empty) +
                    "; chats=" + summaries.Count +
                    "; created=" + created +
                    "; previews=" + updated +
                    "; unreadAdded=" + unreadAdded +
                    "; repositioned=" + repositioned +
                    "; softOrder=" + softOrder);
            }).ConfigureAwait(false);

            if (softOrder)
            {
                RaiseVisibleOrderInvalidated();
            }

            // Heal only tips we just painted — never a full-list walk after offline flush.
            // PreferFrugal progressive: tip already painted from summary; settle still heals.
            if (touchedJids.Count > 0 &&
                !OfflineReplayUiPolicy.SkipProgressiveTipHeal(preferFrugal, reason))
            {
                await ReconcileChatPreviewsFromSqliteAsync(touchedJids, OfflineReplayTips.HealReason)
                    .ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Offline tips apply with reposition:false; collect the painted row (hub when the tip
        /// landed on a linked child) so one Reposition covers Visible without SortInPlace.
        /// </summary>
        private void CollectOfflineReplayReorderTarget(ChatItem preferred, List<ChatItem> reorderRows)
        {
            if (preferred == null || reorderRows == null)
            {
                return;
            }

            ChatItem hub = BumpCommunityHubFromLinkedChild(preferred);
            ChatItem target = hub ?? preferred;

            for (int i = 0; i < reorderRows.Count; i++)
            {
                if (ReferenceEquals(reorderRows[i], target))
                {
                    return;
                }
            }

            reorderRows.Add(target);
        }

        /// <summary>
        /// Mirrors a linked subgroup tip onto its community hub so list order can rise without
        /// waiting for the next CommunityListProjector rebuild.
        /// </summary>
        private ChatItem BumpCommunityHubFromLinkedChild(ChatItem child)
        {
            if (child == null || string.IsNullOrWhiteSpace(child.LinkedParentJid))
            {
                return null;
            }

            List<ChatItem> hubs = _chatRows.FindConversation(child.LinkedParentJid);
            if (hubs == null || hubs.Count == 0)
            {
                return null;
            }

            ChatItem hub = null;
            for (int i = 0; i < hubs.Count; i++)
            {
                if (hubs[i] != null)
                {
                    hub = hubs[i];
                    break;
                }
            }

            if (hub == null)
            {
                return null;
            }

            CommunityHubPresentation.ApplyTipIfNewer(hub, child, _strings);
            return hub;
        }

        /// <summary>
        /// Shared live / offline strip write. Caller must already be on the UI thread.
        /// </summary>
        /// <param name="reposition">
        /// When true, moves the row in the store now. Live incoming passes false and schedules
        /// <see cref="ChatDisplayOrder.Reposition"/> on a Normal hop so toast does not wait.
        /// </param>
        private ChatItem ApplyStripOnUiThread(
            string jid,
            string previewText,
            DateTime timestamp,
            ChatPreviewKind? previewKind,
            string authorPrefix,
            IList<string> mentionedJids,
            bool isFromMe,
            MessageSendState sendState,
            string messageId,
            int unreadDelta,
            bool isGroup,
            string aliasLid,
            string aliasPn,
            bool createAtFront,
            bool reposition,
            out bool createdRow,
            string participantJid = null,
            string senderName = null,
            bool hasCitation = false)
        {
            createdRow = false;
            // Index lookup — never walk Chats with GetCanonicalJid per row on the live tip hop
            // (Mobile: that O(n) scan stacked into multi-second urgent:RunLiveStripAsync stalls).
            List<ChatItem> indexed = _chatRows.FindConversation(jid);
            ChatItem chat = null;
            if (indexed != null)
            {
                for (int i = 0; i < indexed.Count; i++)
                {
                    if (indexed[i] != null)
                    {
                        chat = indexed[i];
                        break;
                    }
                }
            }

            if (chat == null)
            {
                string chatName = ResolveName(jid, "chat");
                chat = new ChatItem
                {
                    JID = _jids.GetCanonicalJid(jid) ?? jid,
                    Name = chatName,
                    Kind = JidHelper.ResolveKind(jid, _jids.IsSelfLinked(jid)),
                    UnreadCount = 0
                };
                if (createAtFront)
                {
                    _chatState.Chats.Insert(0, chat);
                }
                else
                {
                    _chatState.Chats.Add(chat);
                }

                createdRow = true;
                Debug.WriteLine("[ChatFacade] Created new chat entry for " + jid + " (" + chatName + ")");
                RequestChatListDedup(createAtFront ? "incoming-new-chat" : "offline-new-chat");

                if (!string.IsNullOrWhiteSpace(aliasLid) && !string.IsNullOrWhiteSpace(aliasPn))
                {
                    RequestAliasChatMerge(aliasLid, aliasPn);
                }

                if (PlaceholderChatLabel.IsPlaceholder(
                        chat.Name,
                        chat.JID,
                        _selfMarkers.IsMarkerLabel(chat.Name)))
                {
                    IContactService contacts = _contacts;
                    if (contacts != null)
                    {
                        _ = contacts.ResolveMissingNamesAsync();
                    }
                }
            }

            chat.ApplyKind(chat.JID, _jids.IsSelfLinked(chat.JID));
            if (chat.IsChannel)
            {
                // Newsletter notify / tip sender name lands on Name via existing columns.
                ChannelIdentityApply.TryApplyName(chat, senderName);
            }

            string yesterday = _strings.Get("Common_Yesterday", "Yesterday");
            if (timestamp != DateTime.MinValue)
            {
                LiveChatPreviewApplier.ApplyIfNewer(
                    chat,
                    previewText,
                    timestamp,
                    false,
                    previewKind,
                    authorPrefix,
                    mentionedJids,
                    isFromMe,
                    sendState,
                    messageId,
                    yesterday,
                    participantJid,
                    senderName);

                foreach (ChatItem equivalentRow in _chatRows.FindConversation(jid))
                {
                    if (!ReferenceEquals(equivalentRow, chat))
                    {
                        equivalentRow.ApplyKind(equivalentRow.JID, _jids.IsSelfLinked(equivalentRow.JID));
                        LiveChatPreviewApplier.ApplyIfNewer(
                            equivalentRow,
                            previewText,
                            timestamp,
                            false,
                            previewKind,
                            authorPrefix,
                            mentionedJids,
                            isFromMe,
                            sendState,
                            messageId,
                            yesterday,
                            participantJid,
                            senderName);
                    }
                }
            }

            ChatItem hubFromChild = BumpCommunityHubFromLinkedChild(chat);

            if (!isGroup &&
                PlaceholderChatLabel.IsPlaceholder(
                    chat.Name,
                    jid,
                    _selfMarkers.IsMarkerLabel(chat.Name)))
            {
                string resolvedChatName = ResolveName(jid, "chat");
                if (!string.IsNullOrEmpty(resolvedChatName) && !resolvedChatName.Contains("@"))
                {
                    chat.Name = resolvedChatName;
                }
            }

            if (reposition)
            {
                // Linked child is not on VisibleChats — move the hub the list actually paints.
                ChatDisplayOrder.Reposition(_chatState.Chats, hubFromChild ?? chat);
            }

            if (unreadDelta > 0)
            {
                ChatUnreadTally.Bump(
                    chat,
                    _chatRows.FindConversation(jid),
                    unreadDelta,
                    hasCitation);
            }

            return chat;
        }

        private void DiagWrite(string category, string eventName, string details = null)
        {
            if (_diagnostics != null)
            {
                _diagnostics.Write(category, eventName, details);
            }
        }

        private void DiagRecordException(
            string category,
            string eventName,
            Exception exception,
            string details = null)
        {
            if (_diagnostics != null)
            {
                _diagnostics.RecordException(category, eventName, exception, details);
            }
        }

        private string ResolveName(string jid, string context) => _contacts.ResolveDisplayName(jid, context);

        /// <summary>
        /// The last <paramref name="take"/> messages of the conversation, oldest first. Both
        /// mark-read and delete send a range rather than a single id, and both only need the tail.
        /// </summary>
        private List<ChatMessage> CollectTail(string jid, int take)
        {
            List<ChatMessage> live;
            try
            {
                live = _chatState.GetConversationMessages(jid, _jids.GetCanonicalJid);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Could not read the conversation: " + ex.Message);
                return new List<ChatMessage>();
            }

            if (live == null || live.Count == 0)
            {
                return new List<ChatMessage>();
            }

            return MessageTail.Addressable(live, take);
        }

        private static ReceiptTarget ToReceiptTarget(ChatMessage message)
        {
            return new ReceiptTarget
            {
                RemoteJid = message.RemoteJid,
                Id = message.Id,
                FromMe = message.IsFromMe,
                Participant = message.ParticipantJid
            };
        }

        private static RangeMessage ToRangeMessage(string jid, ChatMessage message)
        {
            return new RangeMessage
            {
                Id = message.Id,
                FromMe = message.IsFromMe,
                Participant = jid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase)
                    ? message.ParticipantJid
                    : null,
                Timestamp = ToUnixSeconds(message.Timestamp)
            };
        }

        private static long ToUnixSeconds(DateTime timestamp)
        {
            if (timestamp == default(DateTime))
            {
                return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }

            var utc = Unison.Core.Mappers.WhatsAppMapper.ToUtc(timestamp);

            return new DateTimeOffset(utc).ToUnixTimeSeconds();
        }

        /// <inheritdoc />
        public HistoryChatPreviewHydrateResult ApplyHistoryChatPreviewHydrate(
            HistoryChatPreviewHydrateRequest request)
        {
            var result = new HistoryChatPreviewHydrateResult
            {
                CreatedChats = Array.Empty<ChatItem>()
            };
            if (request?.Rows == null || request.Rows.Count == 0)
            {
                return result;
            }

            string yesterday = request.YesterdayLabel;
            string selfLabel = string.IsNullOrWhiteSpace(request.SelfDisplayName)
                ? "You"
                : request.SelfDisplayName;
            var index = BuildHydrateIndex();
            var created = new List<ChatItem>();
            int updated = 0;

            foreach (HistoryChatPreview preview in request.Rows)
            {
                if (preview == null || string.IsNullOrWhiteSpace(preview.Jid))
                {
                    continue;
                }

                if (!HistoryChatPreviewApplier.IsListable(preview))
                {
                    bool hasFlags = preview.IsChatPinned.HasValue || preview.AppliesMute;
                    bool emptyOrder = HistoryChatPreviewApplier.IsEmptyOrderSeed(preview);
                    if (!hasFlags && !emptyOrder)
                    {
                        continue;
                    }

                    ChatItem flagTarget = FindInHydrateIndex(index, preview);
                    if (flagTarget == null && emptyOrder)
                    {
                        ChatItem row = HistoryChatPreviewApplier.ToChatItemForCatalog(
                            preview,
                            yesterday,
                            selfLabel);
                        if (row != null)
                        {
                            try
                            {
                                _chatStore.ApplyTo(row);
                                HistoryChatPreviewApplier.ApplyLocalFlags(preview, row);
                                if (hasFlags)
                                {
                                    PersistHistoryLocalFlags(row, preview);
                                }

                                TryApplyCanonicalPinFallback(row);
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine(
                                    "[ChatFacade] ApplyTo (empty-order create) failed: " + ex.Message);
                            }

                            _chatState.Chats.Add(row);
                            created.Add(row);
                            IndexHydrateChat(index, row);
                        }
                    }
                    else if (flagTarget != null)
                    {
                        bool changed = false;
                        if (HistoryChatPreviewApplier.TryApplyEmptyOrderSeed(
                                preview,
                                flagTarget,
                                yesterday))
                        {
                            changed = true;
                        }

                        if (hasFlags)
                        {
                            HistoryChatPreviewApplier.ApplyLocalFlags(preview, flagTarget);
                            PersistHistoryLocalFlags(flagTarget, preview);
                            TryApplyCanonicalPinFallback(flagTarget);
                            changed = true;
                        }

                        if (changed)
                        {
                            updated++;
                        }
                    }
                    else if (hasFlags)
                    {
                        PersistHistoryLocalFlags(
                            new ChatItem { JID = preview.Jid },
                            preview);
                    }

                    continue;
                }

                ChatItem existing = FindInHydrateIndex(index, preview);
                if (existing == null)
                {
                    ChatItem row = HistoryChatPreviewApplier.ToChatItem(preview, yesterday, selfLabel);
                    if (row == null)
                    {
                        continue;
                    }

                    try
                    {
                        _chatStore.ApplyTo(row);
                        HistoryChatPreviewApplier.ApplyLocalFlags(preview, row);
                        if (preview.IsChatPinned.HasValue || preview.AppliesMute)
                        {
                            PersistHistoryLocalFlags(row, preview);
                        }

                        TryApplyCanonicalPinFallback(row);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[ChatFacade] ApplyTo (preview create) failed: " + ex.Message);
                    }

                    _chatState.Chats.Add(row);
                    created.Add(row);
                    IndexHydrateChat(index, row);
                }
                else
                {
                    bool bodyChanged = HistoryChatPreviewApplier.ApplyIfNewer(
                        preview,
                        existing,
                        yesterday,
                        selfLabel);
                    try
                    {
                        if (bodyChanged)
                        {
                            updated++;
                        }

                        HistoryChatPreviewApplier.ApplyLocalFlags(preview, existing);
                        bool flagsChanged = preview.IsChatPinned.HasValue || preview.AppliesMute;
                        if (flagsChanged)
                        {
                            PersistHistoryLocalFlags(existing, preview);
                            if (!bodyChanged)
                            {
                                updated++;
                            }
                        }

                        if (bodyChanged || flagsChanged)
                        {
                            TryApplyCanonicalPinFallback(existing);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[ChatFacade] ApplyTo (preview update) failed: " + ex.Message);
                    }
                }
            }

            result.CreatedCount = created.Count;
            result.UpdatedCount = updated;
            result.CreatedChats = created;
            return result;
        }

        private Dictionary<string, ChatItem> BuildHydrateIndex()
        {
            var index = new Dictionary<string, ChatItem>(StringComparer.OrdinalIgnoreCase);
            foreach (ChatItem chat in _chatState.Chats)
            {
                IndexHydrateChat(index, chat);
            }

            return index;
        }

        private static void IndexHydrateChat(Dictionary<string, ChatItem> index, ChatItem chat)
        {
            if (index == null || chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            string key = JidHelper.Normalize(chat.JID);
            if (!string.IsNullOrWhiteSpace(key) && !index.ContainsKey(key))
            {
                index[key] = chat;
            }
        }

        private static ChatItem FindInHydrateIndex(
            Dictionary<string, ChatItem> index,
            HistoryChatPreview preview)
        {
            if (index == null || preview == null)
            {
                return null;
            }

            ChatItem found;
            if (TryHydrateLookup(index, preview.Jid, out found) ||
                TryHydrateLookup(index, preview.LidJid, out found) ||
                TryHydrateLookup(index, preview.PnJid, out found))
            {
                return found;
            }

            return null;
        }

        private static bool TryHydrateLookup(
            Dictionary<string, ChatItem> index,
            string jid,
            out ChatItem chat)
        {
            chat = null;
            if (string.IsNullOrWhiteSpace(jid))
            {
                return false;
            }

            string key = JidHelper.Normalize(jid);
            return !string.IsNullOrWhiteSpace(key) && index.TryGetValue(key, out chat);
        }

        private void PersistHistoryLocalFlags(ChatItem chat, HistoryChatPreview preview)
        {
            if (chat == null || preview == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            if (preview.IsChatPinned.HasValue)
            {
                RememberPinnedUnderAliases(
                    chat.JID,
                    preview.IsChatPinned.Value,
                    preview.PinnedTimestamp);
                if (!string.IsNullOrWhiteSpace(preview.LidJid))
                {
                    _chatStore.RememberChatPinned(
                        preview.LidJid,
                        preview.IsChatPinned.Value,
                        preview.PinnedTimestamp);
                }

                if (!string.IsNullOrWhiteSpace(preview.PnJid))
                {
                    _chatStore.RememberChatPinned(
                        preview.PnJid,
                        preview.IsChatPinned.Value,
                        preview.PinnedTimestamp);
                }

                _ = PersistHistoryPinnedAsync(
                    chat.JID,
                    preview.IsChatPinned.Value,
                    preview.PinnedTimestamp);
                if (!string.IsNullOrWhiteSpace(preview.LidJid))
                {
                    _ = PersistHistoryPinnedAsync(
                        preview.LidJid,
                        preview.IsChatPinned.Value,
                        preview.PinnedTimestamp);
                }

                if (!string.IsNullOrWhiteSpace(preview.PnJid))
                {
                    _ = PersistHistoryPinnedAsync(
                        preview.PnJid,
                        preview.IsChatPinned.Value,
                        preview.PinnedTimestamp);
                }
            }

            if (preview.AppliesMute)
            {
                _chatStore.RememberMutedUntil(chat.JID, preview.MutedUntil);
                _ = PersistHistoryMuteAsync(chat.JID, preview.MutedUntil);
            }
        }

        /// <inheritdoc />
        public void RememberPinnedUnderAliases(string jid, bool pinned, long? pinnedTimestamp = null)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return;
            }

            IReadOnlyList<string> keys = ChatPinStoreKeys.For(jid, _jids);
            for (int i = 0; i < keys.Count; i++)
            {
                _chatStore.RememberChatPinned(keys[i], pinned, pinnedTimestamp);
            }
        }

        /// <inheritdoc />
        public void ApplyLocalStateAliasFallback(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            ChatLocalState exact = _chatStore.TryGetCached(chat.JID);
            // An explicit unpin under this exact JID wins over any alias.
            if (exact != null && exact.Knows(ChatLocalStateFields.Pin) && !exact.IsChatPinned)
            {
                return;
            }

            IReadOnlyList<string> keys = ChatPinStoreKeys.For(chat.JID, _jids);
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                if (string.Equals(
                        JidHelper.Normalize(key),
                        JidHelper.Normalize(chat.JID),
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ChatLocalState alt = _chatStore.TryGetCached(key);
                if (alt == null || !alt.Knows(ChatLocalStateFields.Pin) || !alt.IsChatPinned)
                {
                    continue;
                }

                if (!chat.IsChatPinned)
                {
                    chat.IsChatPinned = true;
                    if (chat.PinnedTimestamp == null || chat.PinnedTimestamp == 0)
                    {
                        chat.PinnedTimestamp = 1;
                    }

                    RememberPinnedUnderAliases(chat.JID, true, chat.PinnedTimestamp);
                }

                break;
            }

            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                if (string.Equals(
                        JidHelper.Normalize(key),
                        JidHelper.Normalize(chat.JID),
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ChatLocalState alt = _chatStore.TryGetCached(key);
                if (alt == null)
                {
                    continue;
                }

                if (!chat.IsWidgetPinned &&
                    alt.Knows(ChatLocalStateFields.WidgetPin) &&
                    alt.IsWidgetPinned)
                {
                    chat.IsWidgetPinned = true;
                }

                if (chat.MutedUntil == null &&
                    !(exact != null && exact.Knows(ChatLocalStateFields.Mute)) &&
                    alt.Knows(ChatLocalStateFields.Mute) &&
                    alt.MutedUntil != null)
                {
                    chat.MutedUntil = alt.MutedUntil;
                    _chatStore.RememberMutedUntil(chat.JID, alt.MutedUntil);
                }
            }
        }

        private async Task PersistHistoryPinnedAsync(string jid, bool pinned, long? pinnedTimestamp)
        {
            try
            {
                IReadOnlyList<string> keys = ChatPinStoreKeys.For(jid, _jids);
                for (int i = 0; i < keys.Count; i++)
                {
                    await _chatStore.SetChatPinnedAsync(keys[i], pinned, pinnedTimestamp)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Persist history pin failed: " + ex.Message);
            }
        }

        private async Task PersistHistoryMuteAsync(string jid, long? mutedUntil)
        {
            try
            {
                await _chatStore.SetMutedUntilAsync(jid, mutedUntil).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatFacade] Persist history mute failed: " + ex.Message);
            }
        }

        private void TryApplyCanonicalPinFallback(ChatItem chat)
        {
            ApplyLocalStateAliasFallback(chat);
        }

        /// <inheritdoc />
        public long MuteUntilEightHoursFromNow()
        {
            return ChatMuteHelper.FromNow(ChatMuteHelper.EightHours);
        }

        /// <inheritdoc />
        public long MuteUntilOneWeekFromNow()
        {
            return ChatMuteHelper.FromNow(ChatMuteHelper.OneWeek);
        }

        /// <inheritdoc />
        public long MuteForeverUnixSeconds => ChatMuteHelper.ForeverUnixSeconds;

        /// <inheritdoc />
        public List<ChatItem> SortChatsForDisplay(IEnumerable<ChatItem> source)
        {
            return ChatListDisplayOrder.SortForDisplay(source);
        }

        /// <inheritdoc />
        public List<ChatItem> DeduplicateChatsByCanonicalJid(
            IEnumerable<ChatItem> source,
            Func<string, string> getCanonical)
        {
            return ChatListDisplayOrder.DeduplicateByCanonicalJid(source, getCanonical);
        }

        /// <inheritdoc />
        public List<ChatItem> ProjectCommunityList(
            IReadOnlyList<ChatItem> source,
            Func<string, ChatItem> resolveParent,
            Func<string, ChatItem> getOrCreateSynthetic,
            Func<string, string> getCanonical)
        {
            return CommunityListProjector.Project(
                source,
                resolveParent,
                getOrCreateSynthetic,
                getCanonical,
                _strings);
        }

        /// <inheritdoc />
        public bool MatchesChatListQuery(
            ChatItem chat,
            string query,
            Func<string> resolveChatName,
            Func<string, string> resolveMentionName)
        {
            return ChatListQuery.Matches(chat, query, resolveChatName, resolveMentionName);
        }

        /// <inheritdoc />
        public bool ShouldArmDeepLinkListHold(bool appWasAlreadyOpen) =>
            ChatListDeepLinkSyncUi.ShouldArmListHold(appWasAlreadyOpen);

        /// <inheritdoc />
        public bool ShouldSuppressDeepLinkSyncBanner(bool deepLinkHeld) =>
            ChatListDeepLinkSyncUi.ShouldSuppressSyncBanner(deepLinkHeld);

        /// <inheritdoc />
        public bool ShouldPreferDeepLinkLoadingOverlay(bool deepLinkHeld, bool listAlreadyMaterialized) =>
            ChatListDeepLinkSyncUi.ShouldPreferLoadingOverlay(deepLinkHeld, listAlreadyMaterialized);

        /// <inheritdoc />
        public bool RequiresNamesAppliedVisibleRebuild(string searchQuery) =>
            ChatListNamesAppliedRefresh.RequiresVisibleRebuild(searchQuery);

        /// <inheritdoc />
        public bool RequiresVisibleReorder(string propertyName) =>
            ChatListReorderTrigger.RequiresVisibleReorder(propertyName);

        /// <inheritdoc />
        public bool RequiresCommunityProjection(string propertyName) =>
            ChatListReorderTrigger.RequiresCommunityProjection(propertyName);

        /// <inheritdoc />
        public bool ShouldHoldChatListRows(
            bool isAwaitingFirstHistorySync,
            bool deepLinkDetailFirst,
            bool listAlreadyMaterialized) =>
            ChatListSyncHold.ShouldHoldRows(
                isAwaitingFirstHistorySync,
                deepLinkDetailFirst,
                listAlreadyMaterialized);

        /// <inheritdoc />
        public bool MatchesListEnrichmentPhase(string syncStatus) =>
            ListEnrichmentPhase.Matches(syncStatus);

        /// <inheritdoc />
        public void ClearInMemoryTimelines() =>
            _chatState.MessagesByChat.Clear();
    }
}
