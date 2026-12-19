using System.Reflection;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Factories;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Core.Tests.Helpers;
using Unison.Core.ViewModels;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Core.Tests.ViewModels
{
    /// <summary>
    /// Leaving the chat list must cancel the preview reconcile and stop batch
    /// release from painting rows onto a detached surface.
    /// </summary>
    public sealed class ChatListDetachCancelTests
    {
        [Fact]
        public async Task Detach_cancels_the_in_flight_list_preview_reconcile()
        {
            var history = new MutableHistory();
            var chats = new WaitingReconcileChats();
            ChatListViewModel vm = CreateVm(history, chats);
            vm.Attach();

            history.RaiseMessageChunk("5511999990001@s.whatsapp.net");
            await chats.Started.WaitAsync(TimeSpan.FromSeconds(2));

            vm.Detach();

            Task finished = await Task.WhenAny(chats.Finished, Task.Delay(800));
            Assert.Same(chats.Finished, finished);
            Assert.True(chats.SawCancel);
        }

        [Fact]
        public async Task Detach_stops_batch_release_from_repainting_visible_chats()
        {
            var history = new MutableHistory { AwaitingFirst = true, SafeMode = true };
            var store = new ChatStateStore(new CountingDispatcher());
            store.Chats.Add(new ChatItem { JID = "5511999990001@s.whatsapp.net", Name = "A" });
            store.Chats.Add(new ChatItem { JID = "5511999990002@s.whatsapp.net", Name = "B" });

            ChatListViewModel vm = CreateVm(history, new RecordingChats(), store);
            vm.Attach();
            Assert.Empty(vm.VisibleChats);

            history.AwaitingFirst = false;
            history.RaiseInitialSyncCompleted();
            await Task.Delay(220);
            Assert.NotEmpty(vm.VisibleChats);

            vm.Detach();
            Assert.Empty(vm.VisibleChats);

            await Task.Delay(320);
            Assert.Empty(vm.VisibleChats);
        }

        private static ChatListViewModel CreateVm(
            MutableHistory history,
            IChatService chats,
            ChatStateStore? store = null)
        {
            var dispatcher = new CountingDispatcher();
            store ??= new ChatStateStore(dispatcher);
            return new ChatListViewModel(
                store,
                EmptyProxy.Create<IMessageService>(),
                EmptyProxy.Create<IContactService>(),
                EmptyProxy.Create<IConnectionService>(),
                history,
                EmptyProxy.Create<IShortcutService>(),
                chatStore: null,
                dispatcher,
                new FallbackStrings(),
                theme: null,
                statusBar: null,
                dialogService: null,
                EmptyProxy.Create<INewChatDialogViewModelFactory>(),
                new JidResolver(new JidAliasTable()),
                chats,
                chatListUi: new FixedListUi());
        }

        private sealed class FallbackStrings : IStringResources
        {
            public string Get(string key, string? fallback = null) => fallback ?? key;
        }

        private sealed class FixedListUi : IChatListUiTuning
        {
            public int ChatListReleaseBatchSize => 8;
            public int PreviewHydrateBatchSize => 8;
        }

        private sealed class MutableHistory : IHistoryService
        {
            public bool AwaitingFirst { get; set; }
            public bool SafeMode { get; set; }

            public event EventHandler<string>? SyncStatusChanged;
            public event EventHandler<HistorySyncNotice>? HistorySyncReceived;
            public event EventHandler<InitialSyncProgressEventArgs>? InitialSyncProgress;
            public event EventHandler<HistoryChatPreviewChunkEventArgs>? ChatPreviewChunkPersisted;
            public event EventHandler<HistoryMessageChunkEventArgs>? HistoryMessageChunkPersisted;

            public bool IsLoadingPersistedChats => false;
            public bool IsInitialSyncSafeMode => SafeMode;
            public bool IsHistoryCatchUpQuiet => false;
            public bool IsAwaitingFirstHistorySync => AwaitingFirst;
            public bool IsPairingBootstrapActive => false;
            public bool IsPairingBootstrapChunkSeenOrApplying => false;
            public int InitialSyncProcessedConversations => 0;
            public int InitialSyncTotalConversations => 0;

            public void RaiseMessageChunk(string jid) =>
                HistoryMessageChunkPersisted?.Invoke(
                    this,
                    new HistoryMessageChunkEventArgs { ChatJids = new[] { jid } });

            public void RaiseInitialSyncCompleted() =>
                InitialSyncProgress?.Invoke(
                    this,
                    new InitialSyncProgressEventArgs { IsCompleted = true });

            public Task TrackHistoryChunkStartedAsync(string syncType) => Task.CompletedTask;
            public Task TrackHistoryChunkCompletedAsync(string syncType, int conversationCount) =>
                Task.CompletedTask;
            public Task ResetHistorySqliteAsync(string reason = null) => Task.CompletedTask;
            public void NotifySqliteHistoryChunkApplied(string syncType, int conversationCount) { }
            public Task ResyncConversationsAsync(IProgress<ConversationResyncPhase>? progress = null) =>
                Task.CompletedTask;
            public Task<bool> RequestFullHistoryOnDemandAsync(string reason = null, bool force = false) =>
                Task.FromResult(false);
            public Task<bool> EnsureChatPageAsync(string jid, int count) => Task.FromResult(false);
            public bool IsChatPagePending(string jid) => false;
            public void ArmSessionOpenOnDemandPending(string jid) { }
            public void DisarmSessionOpenOnDemandPending(IReadOnlyList<string> jids) { }
            public int PeekSessionOpenOnDemandPendingCount() => 0;
            public IReadOnlyList<string> TakeSessionOpenOnDemandPending() => Array.Empty<string>();
            public void HandleOnDemandAck(string ackClass, string ackId, string ackError) { }
            public void NotifyHistorySyncReceived(HistorySyncNotice notice) { }
            public void NotifySessionCleared() { }
            public void NotifyBackgroundHistorySyncBounced() { }
            public void NotifyCatchUpIdleBatch(
                string requestId,
                bool ackAccepted,
                int progressSignals,
                string triggerReason,
                int idleMs)
            {
            }
        }

        private sealed class WaitingReconcileChats : IChatService
        {
            private readonly RecordingChats _inner = new RecordingChats();
            private readonly TaskCompletionSource<bool> _started =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource<bool> _finished =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task Started => _started.Task;
            public Task Finished => _finished.Task;
            public bool SawCancel { get; private set; }

            public event EventHandler? FavoritesMembershipChanged
            {
                add { }
                remove { }
            }

            public event EventHandler? VisibleOrderInvalidated
            {
                add { }
                remove { }
            }

            public async Task ReconcileChatPreviewsFromSqliteAsync(
                IReadOnlyList<string>? chatJids = null,
                string? reason = null,
                CancellationToken cancellationToken = default)
            {
                _started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    SawCancel = true;
                    throw;
                }
                finally
                {
                    _finished.TrySetResult(true);
                }
            }

            public void StartNewChat(string jid, string displayName = null) =>
                _inner.StartNewChat(jid, displayName);
            public void StartNewCommunity(string parentJid, string displayName) =>
                _inner.StartNewCommunity(parentJid, displayName);
            public Task SetPinnedAsync(ChatItem chat, bool pinned) => _inner.SetPinnedAsync(chat, pinned);
            public Task SetFavoriteAsync(ChatItem chat, bool favorite) => _inner.SetFavoriteAsync(chat, favorite);
            public Task MarkReadAsync(ChatItem chat) => _inner.MarkReadAsync(chat);
            public Task EnsurePendingMarkReadReceiptsAsync(ChatItem chat) =>
                _inner.EnsurePendingMarkReadReceiptsAsync(chat);
            public Task CommitInboundHistoryReadAsync(ChatItem chat) =>
                _inner.CommitInboundHistoryReadAsync(chat);
            public Task DeleteChatAsync(ChatItem chat) => _inner.DeleteChatAsync(chat);
            public Task ApplyAppStateDeleteChatAsync(string jid) => _inner.ApplyAppStateDeleteChatAsync(jid);
            public void SetActiveChatJid(string jid) => _inner.SetActiveChatJid(jid);
            public Task ClearUnreadForChatAsync(string jid) => _inner.ClearUnreadForChatAsync(jid);
            public int GetTotalUnreadCount() => _inner.GetTotalUnreadCount();
            public void PersistChatListRows(IList<ChatItem> chats) => _inner.PersistChatListRows(chats);
            public Task<LiveIncomingChatListApplyResult> ApplyLiveIncomingChatListAsync(
                LiveIncomingChatListApplyRequest request) =>
                _inner.ApplyLiveIncomingChatListAsync(request);
            public void RecordOfflineReplayTip(OfflineReplayTipRequest request) =>
                _inner.RecordOfflineReplayTip(request);
            public Task ApplyIncomingEnvelopePreviewAsync(IncomingEnvelopePreviewRequest request) =>
                _inner.ApplyIncomingEnvelopePreviewAsync(request);
            public Task ApplyIncomingJournalRecoveryPreviewsAsync(
                IEnumerable<KeyValuePair<string, ChatMessage>> latestByChat) =>
                _inner.ApplyIncomingJournalRecoveryPreviewsAsync(latestByChat);
            public Task FlushOfflineReplayTipsAsync(string reason) => _inner.FlushOfflineReplayTipsAsync(reason);
            public bool IsOfflineReplayTipBusy => _inner.IsOfflineReplayTipBusy;
            public Task RefreshChatPreviewAsync(
                string chatJid,
                string previewText,
                DateTime timestamp,
                bool isFromMe,
                ChatPreviewKind? kindHint = null,
                string authorPrefix = null,
                string participantJid = null,
                string senderName = null) =>
                _inner.RefreshChatPreviewAsync(
                    chatJid, previewText, timestamp, isFromMe, kindHint, authorPrefix, participantJid, senderName);
            public Task RefreshAllChatPreviewsFromStoredAsync(string reason) =>
                _inner.RefreshAllChatPreviewsFromStoredAsync(reason);
            public Task ReconcileChatListFromStoredAsync(string reason) =>
                _inner.ReconcileChatListFromStoredAsync(reason);
            public void RequestChatListDedup(string reason) => _inner.RequestChatListDedup(reason);
            public Task DeduplicateChatListAsync(string reason) => _inner.DeduplicateChatListAsync(reason);
            public Task CollapseTransientDirectChatAsync(string transientJid, string canonicalJid, string reason) =>
                _inner.CollapseTransientDirectChatAsync(transientJid, canonicalJid, reason);
            public Task ShowLocalSendPreviewAsync(
                string chatJid,
                string preview,
                DateTime timestamp,
                ChatPreviewKind? kindHint = null,
                IList<string>? mentionedJids = null,
                string messageId = null,
                string status = null) =>
                _inner.ShowLocalSendPreviewAsync(chatJid, preview, timestamp, kindHint, mentionedJids, messageId, status);
            public Task RepairLegacyDeletedPreviewsAsync() => _inner.RepairLegacyDeletedPreviewsAsync();
            public Task NotifyPostReplayMaintenanceAsync(
                int offlineCount,
                bool runDelayedBulkRepair,
                CancellationToken cancellationToken) =>
                _inner.NotifyPostReplayMaintenanceAsync(offlineCount, runDelayedBulkRepair, cancellationToken);
            public Task NotifyDeferredStartupListRepairAsync() => _inner.NotifyDeferredStartupListRepairAsync();
            public HistoryChatPreviewHydrateResult ApplyHistoryChatPreviewHydrate(
                HistoryChatPreviewHydrateRequest request) =>
                _inner.ApplyHistoryChatPreviewHydrate(request);
            public void SyncListStripFromTimeline(
                ChatItem chat,
                string requestedJid,
                IReadOnlyList<ChatMessage> visibleMessages) =>
                _inner.SyncListStripFromTimeline(chat, requestedJid, visibleMessages);
            public void ApplyLocalStateAliasFallback(ChatItem chat) => _inner.ApplyLocalStateAliasFallback(chat);
            public void RememberPinnedUnderAliases(string jid, bool pinned, long? pinnedTimestamp = null) =>
                _inner.RememberPinnedUnderAliases(jid, pinned, pinnedTimestamp);
            public long MuteUntilEightHoursFromNow() => _inner.MuteUntilEightHoursFromNow();
            public long MuteUntilOneWeekFromNow() => _inner.MuteUntilOneWeekFromNow();
            public long MuteForeverUnixSeconds => _inner.MuteForeverUnixSeconds;
            public List<ChatItem> SortChatsForDisplay(IEnumerable<ChatItem> source) =>
                _inner.SortChatsForDisplay(source);
            public List<ChatItem> DeduplicateChatsByCanonicalJid(
                IEnumerable<ChatItem> source,
                Func<string, string> getCanonical) =>
                _inner.DeduplicateChatsByCanonicalJid(source, getCanonical);
            public List<ChatItem> ProjectCommunityList(
                IReadOnlyList<ChatItem> source,
                Func<string, ChatItem> resolveParent,
                Func<string, ChatItem> getOrCreateSynthetic,
                Func<string, string> getCanonical) =>
                _inner.ProjectCommunityList(source, resolveParent, getOrCreateSynthetic, getCanonical);
            public bool MatchesChatListQuery(
                ChatItem chat,
                string query,
                Func<string> resolveChatName,
                Func<string, string> resolveMentionName) =>
                _inner.MatchesChatListQuery(chat, query, resolveChatName, resolveMentionName);
            public bool ShouldArmDeepLinkListHold(bool appWasAlreadyOpen) =>
                _inner.ShouldArmDeepLinkListHold(appWasAlreadyOpen);
            public bool ShouldSuppressDeepLinkSyncBanner(bool deepLinkHeld) =>
                _inner.ShouldSuppressDeepLinkSyncBanner(deepLinkHeld);
            public bool ShouldPreferDeepLinkLoadingOverlay(bool deepLinkHeld, bool listAlreadyMaterialized) =>
                _inner.ShouldPreferDeepLinkLoadingOverlay(deepLinkHeld, listAlreadyMaterialized);
            public bool RequiresNamesAppliedVisibleRebuild(string searchQuery) =>
                _inner.RequiresNamesAppliedVisibleRebuild(searchQuery);
            public bool RequiresVisibleReorder(string propertyName) =>
                _inner.RequiresVisibleReorder(propertyName);
            public bool RequiresCommunityProjection(string propertyName) =>
                _inner.RequiresCommunityProjection(propertyName);
            public bool ShouldHoldChatListRows(
                bool isAwaitingFirstHistorySync,
                bool deepLinkDetailFirst,
                bool listAlreadyMaterialized) =>
                isAwaitingFirstHistorySync;
            public bool MatchesListEnrichmentPhase(string syncStatus) =>
                _inner.MatchesListEnrichmentPhase(syncStatus);
            public void ClearInMemoryTimelines() => _inner.ClearInMemoryTimelines();
        }

        private class EmptyProxy : DispatchProxy
        {
            public static T Create<T>() where T : class => DispatchProxy.Create<T, EmptyProxy>();

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                if (targetMethod?.Name != null &&
                    (targetMethod.Name.StartsWith("add_", StringComparison.Ordinal) ||
                     targetMethod.Name.StartsWith("remove_", StringComparison.Ordinal)))
                {
                    return null;
                }

                Type? returnType = targetMethod?.ReturnType;
                if (returnType == null || returnType == typeof(void))
                {
                    return null;
                }

                if (returnType == typeof(Task))
                {
                    return Task.CompletedTask;
                }

                if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    Type result = returnType.GetGenericArguments()[0];
                    object? value = result.IsValueType ? Activator.CreateInstance(result) : null;
                    return typeof(Task)
                        .GetMethod(nameof(Task.FromResult))!
                        .MakeGenericMethod(result)
                        .Invoke(null, new[] { value });
                }

                if (returnType == typeof(string))
                {
                    return string.Empty;
                }

                return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
            }
        }
    }
}
