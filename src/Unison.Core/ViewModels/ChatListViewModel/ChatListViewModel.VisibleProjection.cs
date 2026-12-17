using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Factories;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Chats;
using Unison.Core.Models;
using Unison.Core.State;

namespace Unison.Core.ViewModels
{
    public partial class ChatListViewModel
    {
        // ---------------------------------------------------------------------
        // Building the visible list
        // ---------------------------------------------------------------------

        private void ScheduleRefreshVisibleChats(
            TimeSpan? delayOverride = null,
            bool allowDuringEnrichment = false,
            bool coalesceIfArmed = false)
        {
            if (_batchRendering || IsInSafeMode || IsListHeldForSync)
            {
                return;
            }

            if (!OwnsVisiblePaint())
            {
                _refreshCts?.Cancel();
                _refreshContinueCts?.Cancel();
                return;
            }

            // Chat open owns the dispatcher: do not start (or continue) list Moves until Release.
            if (_timelinePriority != null && _timelinePriority.IsHeld)
            {
                _refreshDeferredForTimelinePriority = true;
                _visibleOrderDirty = true;
                _refreshCts?.Cancel();
                _refreshContinueCts?.Cancel();
                return;
            }

            // location-keepalive keeps the process alive with CoreWindow hidden — list Moves
            // and tip-swapped paint a black surface and look like a hang.
            if (IsWindowHidden)
            {
                _refreshDeferredForWindowHidden = true;
                _visibleOrderDirty = true;
                _refreshCts?.Cancel();
                _refreshContinueCts?.Cancel();
                return;
            }

            // Frugal Active only: Channels/Archived stay immediate (lean catalog filter).
            if (!allowDuringEnrichment &&
                string.IsNullOrWhiteSpace(SearchQuery) &&
                ChatListEnrichmentRefresh.ShouldDeferVisibleRefresh(
                    PreferFrugalUi,
                    _chatService != null &&
                    _chatService.MatchesListEnrichmentPhase(_lastSyncPhaseToken),
                    _scope))
            {
                _refreshDeferredForEnrichment = true;
                _visibleOrderDirty = true;
                return;
            }

            // Move-miss storms: keep the first quiet window instead of resetting debounce
            // (and dropping _pendingVisibleRefreshSource) on every SortInPlace Move.
            if (coalesceIfArmed &&
                _refreshCts != null &&
                !_refreshCts.IsCancellationRequested)
            {
                return;
            }

            // Frugal: a budgeted Continue is draining Moves with a cached projection. Alias /
            // name storms used to cancel it here, force BuildVisibleRefreshSource again, and
            // stall (~3s lastFinished=ScheduleRefreshVisibleChatsContinue). Mark dirty; the
            // Incomplete=false exit already schedules one coalesced rebuild.
            if (PreferFrugalUi &&
                _pendingVisibleRefreshSource != null &&
                _refreshContinueCts != null &&
                !_refreshContinueCts.IsCancellationRequested)
            {
                _visibleOrderDirty = true;
                return;
            }

            _refreshCts?.Cancel();
            _refreshContinueCts?.Cancel();
            // A fresh schedule invalidates any in-flight continue; drop the cached order so the
            // next turn rebuilds projection from the store.
            _pendingVisibleRefreshSource = null;
            _refreshCts = new CancellationTokenSource();
            var token = _refreshCts.Token;
            TimeSpan delay = delayOverride ?? (PreferFrugalUi
                ? VisibleRefreshDebounceFrugal
                : VisibleRefreshDebounceGenerous);

            Task.Delay(delay, token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                _ = _dispatcher.RunAsync(() => RefreshVisibleChats());
            });
        }

        /// <summary>
        /// Rebuilds the visible order in place: search, collapse PN/LID duplicates, project
        /// community hubs, then apply the active list filter, sort pinned first and by recency.
        /// Filter runs after projection so Groups/Communities cannot be undone by hub re-inject.
        /// Budgeted continues pass <paramref name="reusePendingSource"/> so each slice only
        /// Moves instead of re-projecting the whole catalogue on the UI thread.
        /// </summary>
        public void RefreshVisibleChats(bool reusePendingSource = false)
        {
            if (_batchRendering || IsInSafeMode || IsListHeldForSync)
            {
                return;
            }

            if (!OwnsVisiblePaint())
            {
                _refreshContinueCts?.Cancel();
                return;
            }

            if (_timelinePriority != null && _timelinePriority.IsHeld)
            {
                _refreshDeferredForTimelinePriority = true;
                _visibleOrderDirty = true;
                _refreshContinueCts?.Cancel();
                return;
            }

            if (IsWindowHidden)
            {
                _refreshDeferredForWindowHidden = true;
                _visibleOrderDirty = true;
                _refreshContinueCts?.Cancel();
                return;
            }

            // Enrichment phase clear / soft status used to ScheduleRefresh with a clean
            // order — BuildVisibleRefreshSource still cost ~0.6s on Mobile for mutations=0.
            if (!reusePendingSource &&
                !_visibleOrderDirty &&
                VisibleChats.Count > 0 &&
                string.IsNullOrWhiteSpace(SearchQuery))
            {
                TraceListLifecycle(
                    "refresh-visible-skip",
                    BuildListSnapshot("reason=order-clean"),
                    flush: false);
                return;
            }

            int visibleBefore = VisibleChats.Count;
            if (visibleBefore == 0)
            {
                _visibleColdPopulate = true;
                _coldPopulateGate?.Hold();
            }

            bool coldPopulate = PreferFrugalUi && _visibleColdPopulate;
            TraceListLifecycle(
                "refresh-visible-enter",
                BuildListSnapshot("before=" + visibleBefore),
                flush: true);

            _visibleOrderDirty = false;

            // Hold IsRefreshing across BuildVisibleRefreshSource: ApplyLocalChatFields can
            // touch pin/mute and must not schedule nested refreshes mid-build (Mobile saw
            // enter→exit gaps of 18–26s on already-aligned 249-row lists).
            List<ChatItem> source = null;
            bool reusedSource = reusePendingSource && _pendingVisibleRefreshSource != null;
            ChatListVisibleReconcileResult reconcile;
            int moveBudget = PreferFrugalUi
                ? (coldPopulate
                    ? VisibleRefreshMoveBudgetFrugalCold
                    : VisibleRefreshMoveBudgetFrugal)
                : VisibleRefreshMoveBudgetGenerous;

            var refreshSw = Stopwatch.StartNew();
            long buildMs = 0;
            long reconcileMs = 0;
            IsRefreshing = true;
            try
            {
                if (reusedSource)
                {
                    source = _pendingVisibleRefreshSource;
                }
                else
                {
                    // A full rebuild supersedes any in-flight continue slice.
                    _refreshContinueCts?.Cancel();
                    long buildStart = refreshSw.ElapsedMilliseconds;
                    source = BuildVisibleRefreshSource();
                    buildMs = refreshSw.ElapsedMilliseconds - buildStart;
                    _pendingVisibleRefreshSource = source;
                }

                long reconcileStart = refreshSw.ElapsedMilliseconds;
                if (ChatListVisibleReconcile.IsAlreadyAligned(VisibleChats, source))
                {
                    reconcile = new ChatListVisibleReconcileResult(0, false);
                    _pendingVisibleRefreshSource = null;
                }
                else
                {
                    reconcile = ChatListVisibleReconcile.Apply(VisibleChats, source, moveBudget);
                }

                reconcileMs = refreshSw.ElapsedMilliseconds - reconcileStart;
            }
            finally
            {
                IsRefreshing = false;
            }

            RestoreSelection();

            // Deferred empty reattach showed ChatList_Loading; drop it as soon as rows land.
            if (VisibleChats.Count > 0)
            {
                IsLoadingOverlayVisible = false;
            }

            TraceListLifecycle(
                "refresh-visible-exit",
                BuildListSnapshot(
                    "before=" + visibleBefore +
                    "; source=" + (source?.Count ?? 0) +
                    "; mutations=" + reconcile.Mutations +
                    "; incomplete=" + reconcile.Incomplete +
                    "; budget=" + moveBudget +
                    "; reused=" + reusedSource +
                    "; cold=" + coldPopulate +
                    "; buildMs=" + buildMs +
                    "; reconcileMs=" + reconcileMs +
                    "; totalMs=" + refreshSw.ElapsedMilliseconds),
                flush: true);

            if (reconcile.Incomplete)
            {
                ScheduleRefreshVisibleChatsContinue(coldPopulate);
            }
            else
            {
                _pendingVisibleRefreshSource = null;
                if (_visibleColdPopulate)
                {
                    _visibleColdPopulate = false;
                    _coldPopulateGate?.Release();
                }

                // Pins may have landed mid cold-fill (EnsureLocalChatPinsApplied deferred).
                // One coalesced refresh now that Continues are done — not nested mid-slice.
                if (_visibleOrderDirty)
                {
                    ScheduleRefreshVisibleChats(
                        PreferFrugalUi ? MoveMissRefreshDebounceFrugal : (TimeSpan?)null);
                }
            }
        }

        /// <summary>
        /// Projects the catalogue into the order VisibleChats should show. Expensive on frugal
        /// ARM â€” callers must not re-run this on every budgeted continue slice.
        /// </summary>
        private List<ChatItem> BuildVisibleRefreshSource()
        {
            ApplyLocalChatFieldsToScopedChats();

            string query = SearchQuery?.Trim() ?? string.Empty;
            List<ChatItem> source = ScopedCatalogueRows();

            if (!string.IsNullOrEmpty(query))
            {
                source = source.Where(c => MatchesQuery(c, query)).ToList();
            }

            if (_chatService == null)
            {
                return source;
            }

            source = _chatService.DeduplicateChatsByCanonicalJid(source, GetCanonical);

            // Channels/Archived: flat membership — skip community hubs (aefa3dfb: ArmCatalog
            // over the full store during enrichment held Attach for minutes for source=2).
            if (ChatListCatalogAccess.NeedsCommunityProjection(_scope))
            {
                source = _chatService.ProjectCommunityList(
                    source,
                    ResolveCatalogByJid,
                    GetOrCreateSyntheticCommunity,
                    GetCanonical);
                EnrichCommunityHubRows(source);

                if (_activeFilter != ChatListFilter.All)
                {
                    source = source.Where(MatchesActiveFilter).ToList();
                }
            }

            source = _chatService.SortChatsForDisplay(source);

            if (_activeCommunity != null && ChatListCatalogAccess.NeedsCommunityProjection(_scope))
            {
                ChatItem stillOpen = FindProjectedCommunity(_activeCommunity.JID, source);
                if (stillOpen == null)
                {
                    ActiveCommunity = null;
                }
                else if (!ReferenceEquals(stillOpen, _activeCommunity))
                {
                    ActiveCommunity = stillOpen;
                }
                else
                {
                    OnPropertyChanged(nameof(ActiveCommunitySubtitle));
                    OnPropertyChanged(nameof(ActiveCommunityTitle));
                }
            }

            return source;
        }

        /// <summary>Catalogue rows for the current scope — shared context when registered.</summary>
        private List<ChatItem> ScopedCatalogueRows()
        {
            if (_catalog != null)
            {
                IReadOnlyList<ChatItem> scoped = _catalog.ForScope(_scope);
                return scoped as List<ChatItem> ?? new List<ChatItem>(scoped);
            }

            var fallback = new List<ChatItem>();
            for (int i = 0; i < _chatState.Chats.Count; i++)
            {
                ChatItem chat = _chatState.Chats[i];
                if (MatchesScope(chat))
                {
                    fallback.Add(chat);
                }
            }

            return fallback;
        }

        /// <summary>
        /// Continues a budgeted refresh on the next dispatcher turn so one sync chunk cannot
        /// hold the UI thread for hundreds of Moves.
        /// </summary>
        private void ScheduleRefreshVisibleChatsContinue(bool coldPopulate = false)
        {
            if (!OwnsVisiblePaint())
            {
                _refreshContinueCts?.Cancel();
                return;
            }

            // Chat-open / hidden: keep only the cold first viewport; do not keep slicing
            // budget=10 → 249 while the conversation owns the dispatcher.
            if (_timelinePriority != null && _timelinePriority.IsHeld)
            {
                _refreshDeferredForTimelinePriority = true;
                _visibleOrderDirty = true;
                _refreshContinueCts?.Cancel();
                return;
            }

            if (IsWindowHidden)
            {
                _refreshDeferredForWindowHidden = true;
                _visibleOrderDirty = true;
                _refreshContinueCts?.Cancel();
                return;
            }

            // Frugal Active + enrichment: park Continues. Groups listing used to keep slicing
            // Moves for ~50s after chat open (Lifecycle-Baseline W10M). One coalesced rebuild
            // runs when enrichment clears.
            if (ChatListEnrichmentRefresh.ShouldParkBudgetedContinue(
                    PreferFrugalUi,
                    _chatService != null &&
                    _chatService.MatchesListEnrichmentPhase(_lastSyncPhaseToken),
                    coldPopulate,
                    _scope))
            {
                _refreshDeferredForEnrichment = true;
                _visibleOrderDirty = true;
                _pendingVisibleRefreshSource = null;
                _refreshContinueCts?.Cancel();
                TraceListLifecycle(
                    "refresh-continue-parked-enrichment",
                    BuildListSnapshot("cold=" + coldPopulate),
                    flush: false);
                return;
            }

            _refreshContinueCts?.Cancel();
            _refreshContinueCts = new CancellationTokenSource();
            var token = _refreshContinueCts.Token;
            // Cold reattach (0→~250) used to Continue every 40ms and starve incoming-pump
            // route + Back. Wider gaps give the dispatcher room between ListView Insert slices.
            TimeSpan delay = PreferFrugalUi
                ? (coldPopulate
                    ? TimeSpan.FromMilliseconds(120)
                    : TimeSpan.FromMilliseconds(80))
                : TimeSpan.FromMilliseconds(16);

            Task.Delay(delay, token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                _ = _dispatcher.RunAsync(() => RefreshVisibleChats(reusePendingSource: true));
            });
        }

        private bool PreferFrugalUi => _loadMode != null && _loadMode.PreferFrugal;

        /// <summary>
        /// Accepts the flyout's integer id, maps it onto <see cref="ChatListFilter"/>, and
        /// refreshes. Unknown ids are ignored so a mistyped parameter cannot blank the list.
        /// </summary>
        private void ApplyChatListFilter(int filterId)
        {
            if (!Enum.IsDefined(typeof(ChatListFilter), filterId))
            {
                return;
            }

            var next = (ChatListFilter)filterId;
            if (next == ActiveFilter)
            {
                return;
            }

            // Hub overlay covers the whole list in Legacy; close so the filtered rows are visible.
            if (_activeCommunity != null)
            {
                CloseCommunityHub();
            }

            ActiveFilter = next;
            _visibleOrderDirty = true;

            // Batch / first-sync hold: ActiveFilter sticks; the next full refresh applies it.
            if (_batchRendering || IsInSafeMode || IsListHeldForSync)
            {
                return;
            }

            // User-driven: paint immediately â€” do not sit behind enrichment debounce/hold.
            _refreshCts?.Cancel();
            _refreshContinueCts?.Cancel();
            _pendingVisibleRefreshSource = null;
            _refreshDeferredForEnrichment = false;
            _ = _dispatcher.RunAsync(() => RefreshVisibleChats());
        }

        /// <summary>
        /// Whether a row belongs under the current list filter. Search is applied separately so
        /// the two constraints compose with AND rather than competing for one predicate.
        /// </summary>
        private bool MatchesActiveFilter(ChatItem chat)
        {
            if (chat == null)
            {
                return false;
            }

            switch (_activeFilter)
            {
                case ChatListFilter.All:
                    return true;

                case ChatListFilter.Unread:
                    return chat.HasUnread;

                case ChatListFilter.Favorites:
                    return chat.IsFavorite;

                case ChatListFilter.Contacts:
                    return !chat.IsGroup && IsAddressBookContact(chat);

                case ChatListFilter.NonContacts:
                    return chat.IsDirect && !IsAddressBookContact(chat);

                case ChatListFilter.Groups:
                    return chat.IsGroup && !chat.IsCommunity && !chat.IsCommunityParent;

                case ChatListFilter.Drafts:
                    return chat.HasDraft;

                case ChatListFilter.Communities:
                    return chat.IsCommunity || chat.IsCommunityParent;

                default:
                    return true;
            }
        }

        private bool MatchesScope(ChatItem chat) =>
            ChatListCatalogAccess.MatchesScope(chat, _scope);

        /// <summary>
        /// True when this JID (or its canonical form) is in the device address-book overlay â€”
        /// the same map WhatsApp uses to prefer phone-book names over push names.
        /// </summary>
        private bool IsAddressBookContact(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return false;
            }

            var names = _contactService.PhoneContactNamesByJid;
            if (names == null || names.Count == 0)
            {
                return false;
            }

            if (names.ContainsKey(chat.JID))
            {
                return true;
            }

            string canonical = _jids.PeekCanonicalJid(chat.JID);
            return !string.IsNullOrWhiteSpace(canonical) && names.ContainsKey(canonical);
        }

        private bool MatchesQuery(ChatItem chat, string query)
        {
            return _chatService != null &&
                   _chatService.MatchesChatListQuery(
                       chat,
                       query,
                       () => CachedSearchName(chat?.JID, "search"),
                       jid => CachedSearchName(jid, "mention"));
        }

        /// <summary>
        /// One resolved label per JID and call-site context. Cleared when contact names are
        /// published, so a later address-book or push name is not stuck behind the first answer.
        /// </summary>
        private string CachedSearchName(string jid, string context)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return string.Empty;
            }

            string key = (context ?? string.Empty) + "\n" + jid;
            if (_searchNameCache.TryGetValue(key, out string cached))
            {
                return cached;
            }

            string resolved = _contactService.ResolveDisplayName(jid, context) ?? string.Empty;
            _searchNameCache[key] = resolved;
            return resolved;
        }


        /// <summary>
        /// Applies a single source change straight to the visible list instead of rebuilding it.
        /// Only valid without a search or list filter, where the visible list is the source list;
        /// with either filter, whether a row belongs on screen is a question only a rebuild can
        /// answer. Returns false when the caller should rebuild.
        /// </summary>
        private bool TryApplyIncrementalChange(NotifyCollectionChangedEventArgs args)
        {
            if (args == null ||
                !string.IsNullOrWhiteSpace(SearchQuery) ||
                _activeFilter != ChatListFilter.All)
            {
                return false;
            }

            switch (args.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    return TryInsert(args.NewItems);

                case NotifyCollectionChangedAction.Remove:
                    if (args.OldItems == null) return false;
                    RemoveAll(args.OldItems);
                    return true;

                case NotifyCollectionChangedAction.Move:
                    if (args.NewItems == null || args.NewItems.Count != 1) return false;
                    return MoveToMatchSource(args.NewItems[0] as ChatItem);

                case NotifyCollectionChangedAction.Replace:
                    if (args.OldItems == null || args.NewItems == null) return false;
                    RemoveAll(args.OldItems);
                    return TryInsert(args.NewItems);

                default:
                    return false;
            }
        }

        private bool TryInsert(System.Collections.IList items)
        {
            if (items == null)
            {
                return false;
            }

            foreach (ChatItem item in items)
            {
                if (item == null)
                {
                    continue;
                }

                // Community projection must rebuild the visible list as a whole.
                if (item.IsCommunityParent ||
                    item.IsCommunity ||
                    !string.IsNullOrWhiteSpace(item.LinkedParentJid))
                {
                    return false;
                }

                if (!MatchesScope(item) || VisibleChats.Contains(item))
                {
                    continue;
                }

                int targetIndex = _chatState.Chats.Where(MatchesScope).ToList().IndexOf(item);
                if (targetIndex < 0)
                {
                    return false;
                }

                VisibleChats.Insert(Math.Min(targetIndex, VisibleChats.Count), item);
            }

            return true;
        }

        private ChatItem ResolveCatalogByJid(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return null;
            }

            if (_catalog != null)
            {
                return _catalog.ResolveByCanonical(jid);
            }

            string key = GetCanonical(jid);
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            foreach (ChatItem chat in _chatState.Chats)
            {
                if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
                {
                    continue;
                }

                if (string.Equals(GetCanonical(chat.JID), key, StringComparison.OrdinalIgnoreCase))
                {
                    return chat;
                }
            }

            return null;
        }

        private ChatItem GetOrCreateSyntheticCommunity(string parentJid)
        {
            string key = GetCanonical(parentJid);
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            ChatItem existing;
            if (_syntheticCommunities.TryGetValue(key, out existing) && existing != null)
            {
                return existing;
            }

            var created = new ChatItem
            {
                Id = key,
                JID = key,
                Status = ChatStatus.Active,
                IsCommunityParent = true
            };
            _syntheticCommunities[key] = created;
            return created;
        }

        private static ChatItem FindProjectedCommunity(string jid, List<ChatItem> source)
        {
            if (string.IsNullOrWhiteSpace(jid) || source == null)
            {
                return null;
            }

            for (int i = 0; i < source.Count; i++)
            {
                ChatItem chat = source[i];
                if (chat != null &&
                    (chat.IsCommunity || chat.IsCommunityParent) &&
                    string.Equals(chat.JID, jid, StringComparison.OrdinalIgnoreCase))
                {
                    return chat;
                }
            }

            return null;
        }

        private void RemoveAll(System.Collections.IList items)
        {
            foreach (ChatItem item in items)
            {
                if (item == null) continue;
                int index = VisibleChats.IndexOf(item);
                if (index >= 0)
                {
                    VisibleChats.RemoveAt(index);
                }
            }
        }

        private bool MoveToMatchSource(ChatItem chat)
        {
            if (chat == null)
            {
                return false;
            }

            // PN/LID: catalogue Move may carry a different instance than the visible row.
            ChatItem visible = FindVisibleRowForMove(chat);
            if (visible == null)
            {
                if (!MatchesScope(chat))
                {
                    return true;
                }

                // Linked subgroups are painted via the hub. SortInPlace Moves them in Chats
                // during offline replay — that is not a visible tip miss (store≫visible gap).
                if (ChatListIncrementalMove.ShouldAbsorbHiddenCatalogueMove(chat, hasVisibleRow: false))
                {
                    return true;
                }

                return false;
            }

            if (!MatchesScope(visible))
            {
                int hiddenIndex = VisibleChats.IndexOf(visible);
                if (hiddenIndex >= 0)
                {
                    VisibleChats.RemoveAt(hiddenIndex);
                }

                return true;
            }

            // Linked children still need CommunityListProjector. Hubs already on Visible
            // reorder like any tip (was: any community shape → full rebuild → move-miss storm).
            if (ChatListIncrementalMove.RequiresCommunityProjectionRebuild(visible, chat))
            {
                return false;
            }

            // Unigram-style: walk only what is on screen. Do not re-sort the full catalogue
            // and do not trust raw Chats index (dedupe / SortForDisplay diverge from it).
            int visibleIndex = VisibleChats.IndexOf(visible);
            if (visibleIndex < 0)
            {
                return false;
            }

            // PN/LID: catalogue may hold the newer tip while Visible is a different instance.
            ChatItem orderProbe = PreferTipForOrder(visible, chat);
            int targetIndex = ChatListRowOrder.TargetIndex(VisibleChats, visible, orderProbe);
            targetIndex = Math.Min(targetIndex, VisibleChats.Count - 1);
            if (targetIndex < 0)
            {
                return false;
            }

            if (visibleIndex != targetIndex)
            {
                VisibleChats.Move(visibleIndex, targetIndex);
            }

            return true;
        }

        /// <summary>
        /// When the catalogue row and the on-screen row differ, order by the fresher tip.
        /// </summary>
        private static ChatItem PreferTipForOrder(ChatItem visible, ChatItem catalogue)
        {
            if (catalogue == null || ReferenceEquals(visible, catalogue))
            {
                return visible;
            }

            DateTime visibleTip = visible.LastMessageTimestampUtc ?? DateTime.MinValue;
            DateTime catalogueTip = catalogue.LastMessageTimestampUtc ?? DateTime.MinValue;
            return catalogueTip > visibleTip ? catalogue : visible;
        }

        /// <summary>
        /// Same conversation on screen as the catalogue row that just moved (ref or canonical).
        /// </summary>
        private ChatItem FindVisibleRowForMove(ChatItem chat)
        {
            if (chat == null)
            {
                return null;
            }

            int byRef = VisibleChats.IndexOf(chat);
            if (byRef >= 0)
            {
                return VisibleChats[byRef];
            }

            string key = GetCanonical(chat.JID);
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            for (int i = 0; i < VisibleChats.Count; i++)
            {
                ChatItem row = VisibleChats[i];
                if (row == null || string.IsNullOrWhiteSpace(row.JID))
                {
                    continue;
                }

                if (string.Equals(GetCanonical(row.JID), key, StringComparison.OrdinalIgnoreCase))
                {
                    return row;
                }
            }

            return null;
        }

        /// <summary>
        /// Points the selection back at the open conversation after the list moved underneath it.
        /// When the row is momentarily gone - a PN/LID merge removes and re-adds it - the JID is
        /// kept so a later change can find it again.
        /// </summary>
        private void RestoreSelection()
        {
            if (string.IsNullOrWhiteSpace(_lastSelectedChatJid))
            {
                return;
            }

            var restored = FindVisibleByJid(_lastSelectedChatJid);
            if (restored == null)
            {
                return;
            }

            _lastSelectedChatJid = restored.JID;
            SelectedChat = restored;
            SelectionRestored?.Invoke(this, restored);
        }

        private ChatItem FindVisibleByJid(string jid)
        {
            string canonical = GetCanonical(jid);
            return VisibleChats.FirstOrDefault(c =>
                c != null &&
                (string.Equals(c.JID, jid, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(GetCanonical(c.JID), canonical, StringComparison.OrdinalIgnoreCase)));
        }

        private string GetCanonical(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return jid;
            }

            // Peek via shared catalog when registered; never promote mid-build.
            if (_catalog != null)
            {
                return _catalog.PeekCanonical(jid);
            }

            string canonical = _jids.PeekCanonicalJid(jid);
            return string.IsNullOrWhiteSpace(canonical) ? jid : canonical;
        }

        private bool IsInSafeMode => _history.IsInitialSyncSafeMode;

        /// <summary>
        /// The first history sync persists before any row reaches the screen, so the UI thread is
        /// not fighting that bulk SQLite write. Toast deep-link also delays first materialize until
        /// the conversation has loaded.
        /// </summary>
        private bool IsListHeldForSync => _chatService.ShouldHoldChatListRows(
            _history.IsAwaitingFirstHistorySync,
            _deepLinkHold != null && _deepLinkHold.IsHeld,
            _listEverMaterialized);

        private bool IsDeepLinkHeld => _deepLinkHold != null && _deepLinkHold.IsHeld;

        private bool IsDeepLinkHeldPreferLoading =>
            _chatService.ShouldPreferDeepLinkLoadingOverlay(IsDeepLinkHeld, _listEverMaterialized);

        private bool IsWindowHidden =>
            _appVisibility != null && !_appVisibility.IsWindowVisible;

        private bool OwnsVisiblePaint() =>
            _attached &&
            ChatListVisiblePaintOwner.IsCurrent(this, _visiblePaintGeneration);

        private void TimelinePriority_Changed(object sender, EventArgs e)
        {
            if (!_attached)
            {
                return;
            }

            if (_timelinePriority != null && _timelinePriority.IsHeld)
            {
                // Defer only — do not mark order dirty just because open held the gate.
                // Marking dirty here forced refresh-visible on every Release (Mobile list→
                // detail→back lag after large-group open) even when the catalogue never moved.
                _refreshDeferredForTimelinePriority = true;
                if (ChatTimelineOpenPriority.ShouldMarkVisibleOrderDirtyOnTimelineHold(
                        _pendingVisibleRefreshSource != null,
                        IsRefreshing))
                {
                    _visibleOrderDirty = true;
                }

                _refreshCts?.Cancel();
                _refreshContinueCts?.Cancel();
                return;
            }

            if (!_refreshDeferredForTimelinePriority && !_visibleOrderDirty)
            {
                return;
            }

            _refreshDeferredForTimelinePriority = false;
            if (!ChatTimelineOpenPriority.ShouldScheduleVisibleRefreshOnTimelineRelease(
                    _visibleOrderDirty))
            {
                return;
            }

            if (_batchRendering || IsInSafeMode || IsListHeldForSync)
            {
                return;
            }

            if (IsWindowHidden)
            {
                _refreshDeferredForWindowHidden = true;
                return;
            }

            ScheduleRefreshVisibleChats();
        }

        private void AppVisibility_Changed(object sender, EventArgs e)
        {
            if (!_attached)
            {
                return;
            }

            if (IsWindowHidden)
            {
                // Defer only — do not force dirty. Marking dirty on every hide forced a full
                // BuildVisibleRefreshSource on resume (~24s on ARM for mutations=1) even when
                // the catalogue never moved while location-keepalive held the process.
                _refreshDeferredForWindowHidden = true;
                _refreshCts?.Cancel();
                _refreshContinueCts?.Cancel();
                return;
            }

            if (!_refreshDeferredForWindowHidden && !_visibleOrderDirty)
            {
                return;
            }

            bool wasDeferred = _refreshDeferredForWindowHidden;
            _refreshDeferredForWindowHidden = false;
            if (!_visibleOrderDirty)
            {
                TraceListLifecycle(
                    "refresh-visible-skip",
                    BuildListSnapshot("reason=resume-order-clean; deferred=" + wasDeferred),
                    flush: false);
                return;
            }

            if (_batchRendering || IsInSafeMode || IsListHeldForSync)
            {
                return;
            }

            if (_timelinePriority != null && _timelinePriority.IsHeld)
            {
                _refreshDeferredForTimelinePriority = true;
                return;
            }

            ScheduleRefreshVisibleChats();
        }

        private void DeepLinkHold_Changed(object sender, EventArgs e)
        {
            if (!_attached)
            {
                return;
            }

            RaiseChatListMaterialized();
            if (!IsListHeldForSync && !_batchRendering)
            {
                RefreshVisibleChats();
                NotifyListPaintReleased("deep-link-hold-released");
            }

            // Hold: stash any visible sync line and keep ChatList_Loading until conversation ready.
            // Release: re-present the deferred sync banner (catch-up, progress, etc.).
            if (IsDeepLinkHeld)
            {
                if (IsSyncStatusVisible && !string.IsNullOrEmpty(SyncStatusText))
                {
                    _pendingDeepLinkSyncMessage = SyncStatusText;
                    _pendingDeepLinkSyncVisible = true;
                }

                if (IsDeepLinkHeldPreferLoading)
                {
                    ShowDeepLinkLoadingOverlay();
                }
            }
            else
            {
                _ = FlushPendingDeepLinkSyncStatusAsync();
            }
        }

        private void ShowDeepLinkLoadingOverlay()
        {
            LoadingOverlayText = _strings == null
                ? string.Empty
                : _strings.Get("ChatList_Loading.Text", "Preparing conversations...");
            IsLoadingOverlayVisible = true;
            IsSyncStatusVisible = false;
            SyncStatusText = string.Empty;
        }

        private async Task FlushPendingDeepLinkSyncStatusAsync()
        {
            string pending = _pendingDeepLinkSyncMessage;
            bool visible = _pendingDeepLinkSyncVisible;
            _pendingDeepLinkSyncMessage = null;
            _pendingDeepLinkSyncVisible = false;

            if (_batchRendering)
            {
                UpdateBatchProgressText();
                return;
            }

            if (visible && !string.IsNullOrEmpty(pending))
            {
                await PresentSyncStatusAsync(pending, visible: true, source: "deep-link-hold-released")
                    .ConfigureAwait(false);
            }
        }

        private void RaiseChatListMaterialized()
        {
            bool materialized = IsChatListMaterialized;
            if (materialized)
            {
                _listEverMaterialized = true;
            }
            else if (_history.IsAwaitingFirstHistorySync)
            {
                // Wipe / first-sync hold again: allow a later toast to delay the next first paint.
                _listEverMaterialized = false;
            }

            RaiseProperties(nameof(IsChatListMaterialized));
            TraceListLifecycle(
                "raise-materialized",
                BuildListSnapshot("notify=" + materialized),
                flush: materialized);
        }

    }
}
