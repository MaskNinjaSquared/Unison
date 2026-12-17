// =============================================================================
// RuntimeSnapshotOwner
//
// Owns IRuntimeSnapshotSource: the connection and sync counters the health
// journal samples. Reads only; a diagnostic read must never interfere with the
// UI or protocol paths. Platform-only fields (codec probes) come from the host.
// =============================================================================
using System;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Socket.Signal;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Connection;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>Connection facts the snapshot still reads off the connection host.</summary>
    public sealed class RuntimeSnapshotHostFacts
    {
        public Func<bool> IsConnecting { get; set; }

        public Func<DateTime> LastConnectionEventUtc { get; set; }

        /// <summary>Optional platform-only fields (e.g. codec probes).</summary>
        public Action<RuntimeDiagnosticsSnapshot> AddPlatformFields { get; set; }
    }

    public sealed class RuntimeSnapshotOwner : IRuntimeSnapshotSource
    {
        private readonly RuntimeSnapshotHostFacts _host;
        private readonly ConnectionEventHub _events;
        private readonly ConnectionSlot<IWhatsAppSocket> _socket;
        private readonly ConnectionSessionFlags _sessionFlags;
        private readonly SoftReconnectCoordinator _softReconnect;
        private readonly InitialSyncProgressState _initialSync;
        private readonly SyncStatusChannel _syncStatus;
        private readonly HistoryOnDemandRegistry _historyRequests;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly DecryptedEventCounter _decryptedEvents;
        private readonly IncomingMessagePump _incomingPump;
        private readonly SendDiagnosticsCounters _sendCounters;
        private readonly ChatCatalogPersistenceHost _catalogPersistence;
        private readonly ChatStateStore _chatState;
        private readonly Func<IChatService> _chats;
        private readonly IAppMemoryInfo _appMemory;
        private readonly LidMappingStore _lidMappings;

        public RuntimeSnapshotOwner(
            RuntimeSnapshotHostFacts host,
            ConnectionEventHub events,
            ConnectionSlot<IWhatsAppSocket> socket,
            ConnectionSessionFlags sessionFlags,
            SoftReconnectCoordinator softReconnect,
            InitialSyncProgressState initialSync,
            SyncStatusChannel syncStatus,
            HistoryOnDemandRegistry historyRequests,
            HistoryCatchUpHost historyCatchUp,
            DecryptedEventCounter decryptedEvents,
            IncomingMessagePump incomingPump,
            SendDiagnosticsCounters sendCounters,
            ChatCatalogPersistenceHost catalogPersistence,
            ChatStateStore chatState,
            Func<IChatService> chats,
            IAppMemoryInfo appMemory,
            LidMappingStore lidMappings = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            if (_host.IsConnecting == null || _host.LastConnectionEventUtc == null)
            {
                throw new ArgumentException("Connection facts are required.", nameof(host));
            }

            _events = events ?? throw new ArgumentNullException(nameof(events));
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _sessionFlags = sessionFlags ?? throw new ArgumentNullException(nameof(sessionFlags));
            _softReconnect = softReconnect ?? throw new ArgumentNullException(nameof(softReconnect));
            _initialSync = initialSync ?? throw new ArgumentNullException(nameof(initialSync));
            _syncStatus = syncStatus ?? throw new ArgumentNullException(nameof(syncStatus));
            _historyRequests = historyRequests ?? throw new ArgumentNullException(nameof(historyRequests));
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            _decryptedEvents = decryptedEvents ?? throw new ArgumentNullException(nameof(decryptedEvents));
            _incomingPump = incomingPump ?? throw new ArgumentNullException(nameof(incomingPump));
            _sendCounters = sendCounters ?? throw new ArgumentNullException(nameof(sendCounters));
            _catalogPersistence = catalogPersistence ?? throw new ArgumentNullException(nameof(catalogPersistence));
            _chatState = chatState ?? throw new ArgumentNullException(nameof(chatState));
            _chats = chats ?? throw new ArgumentNullException(nameof(chats));
            _appMemory = appMemory ?? throw new ArgumentNullException(nameof(appMemory));
            _lidMappings = lidMappings;
        }

        public RuntimeDiagnosticsSnapshot CaptureRuntimeSnapshot()
        {
            IWhatsAppSocket socket = _socket.Current;
            bool catchUpBanner = _syncStatus.IsHistoryCatchUpShown;
            var snapshot = new RuntimeDiagnosticsSnapshot
            {
                CapturedUtc = DateTime.UtcNow,
                ConnectionStatus = _events.CurrentConnectionStatus,
                IsServiceConnected = socket != null && socket.IsConnected && socket.IsHandshakeComplete,
                IsConnecting = _host.IsConnecting(),
                SuppressReconnect = _sessionFlags.SuppressReconnect || _sessionFlags.FatalSessionEnded,
                HistorySyncProcessing = _initialSync.IsActive ||
                                        catchUpBanner ||
                                        _historyRequests.IsFullClaimed,
                HistoryCatchUpBannerActive = catchUpBanner,
                FullHistoryTriggerReason = null,
                FullHistoryAckAccepted = false,
                FullHistoryProgressSignalCount = 0,
                FullHistoryLastProgressReason = null,
                FullHistoryLastProgressUtc = DateTime.MinValue,
                EnrichmentAwaitingHeavyHistory = _historyCatchUp.HeavyHistoryEnrichment.IsAwaitingHeavyHistory,
                LastHistorySyncReceivedUtc = _historyCatchUp.LastHistorySyncReceivedUtc,
                LastHistorySyncType = _historyCatchUp.LastHistorySyncType,
                SqliteHistoryConversationsAccumulated = _historyCatchUp.HistoryChunks.ConversationsAccumulated,
                InitialSyncProcessedConversations = _initialSync.ProcessedConversations,
                InitialSyncTotalConversations = _initialSync.TotalConversations,
                DecryptedEventCount = _decryptedEvents.Count,
                AppliedMessageCount = _incomingPump.AppliedCount,
                SendAttemptCount = _sendCounters.AttemptCount,
                SendSuccessCount = _sendCounters.SuccessCount,
                SendFailureCount = _sendCounters.FailureCount,
                LastConnectionEventUtc = _host.LastConnectionEventUtc(),
                LastDecryptedEventUtc = DiagnosticUtcTicks.ToDateTime(_decryptedEvents.LastUtcTicks),
                LastAppliedMessageUtc = DiagnosticUtcTicks.ToDateTime(_incomingPump.LastAppliedUtcTicks),
                LastSendAttemptUtc = _sendCounters.LastAttemptUtc,
                LastSendSuccessUtc = _sendCounters.LastSuccessUtc,
                LastSendFailureUtc = _sendCounters.LastFailureUtc,
                MemoryUsageBytes = _appMemory.UsageBytes,
                MemoryLimitBytes = _appMemory.LimitBytes,
                MemoryUsageLevel = _appMemory.UsageLevel
            };

            _host.AddPlatformFields?.Invoke(snapshot);

            snapshot.IsReconnecting = _softReconnect.IsReconnecting;

            IncomingQueueSnapshot incoming = _incomingPump.Snapshot();
            snapshot.LiveIncomingQueueDepth = incoming.LiveDepth;
            snapshot.OfflineIncomingQueueDepth = incoming.OfflineDepth;
            snapshot.IncomingPumpRunning = incoming.Running;
            snapshot.IncomingPumpGeneration = incoming.Generation;
            snapshot.IncomingPumpStage = incoming.Stage;
            snapshot.IncomingPumpMessageId = incoming.CurrentMessageId;
            snapshot.IncomingPumpStageUtc = DiagnosticUtcTicks.ToDateTime(incoming.StageUtcTicks);

            snapshot.PersistPending = _catalogPersistence.IsPersistPending;
            snapshot.OfflinePersistPendingMessageCount = _catalogPersistence.OfflineReplayFlush.PendingCount;
            snapshot.OfflineReplayFlushRequested = _catalogPersistence.OfflineReplayFlush.IsFlushClaimed;

            if (socket != null)
            {
                snapshot.IsSocketConnected = socket.IsConnected;
                snapshot.IsHandshakeComplete = socket.IsHandshakeComplete;
                snapshot.TransportName = socket.TransportName;
                snapshot.IsSocketOwnedByBroker = socket.IsSocketOwnedByBroker;
                snapshot.LastInboundFrameUtc = socket.LastInboundFrameUtc;
                snapshot.LastNodeProgressUtc = socket.LastNodeProcessingProgressUtc;
                snapshot.SocketNodeQueueDepth = socket.QueuedNodeProcessingCount;
                snapshot.PendingQueryCount = socket.PendingQueryCount;
                snapshot.LastDispatchDurationMs = socket.LastDispatchDurationMs;
                snapshot.LastDispatchNodeTag = socket.LastDispatchNodeTag;
                snapshot.InboundFrameCount = socket.InboundFrameCount;
                snapshot.DecodedNodeCount = socket.DecodedNodeCount;
            }

            if (_lidMappings != null)
            {
                snapshot.LidCacheEntries = _lidMappings.MemoryCacheCount;
                snapshot.LidCacheMaxLockWaitMs = _lidMappings.MemoryCacheMaxLockWaitMs;
            }

            try
            {
                IChatService chats = _chats();
                snapshot.OfflineTipBusy = chats != null && chats.IsOfflineReplayTipBusy;
            }
            catch
            {
                snapshot.OfflineTipBusy = false;
            }

            try
            {
                snapshot.LoadedChatCount = _chatState.Chats.Count;
                snapshot.LoadedMessageCount = _chatState.MessagesByChat.TotalMessageCount();
            }
            catch
            {
                // A diagnostic read must never interfere with the current UI/protocol paths.
            }

            _historyRequests.ReadFullDiagnostics(out bool fullPending, out string fullId, out HistoryOnDemandRequest fullState);
            snapshot.FullHistoryOnDemandPending = fullPending;
            snapshot.FullHistoryOnDemandRequestId = fullId;
            if (fullState != null)
            {
                snapshot.FullHistoryTriggerReason = fullState.TriggerReason ?? fullState.Marker;
                snapshot.FullHistoryAckAccepted = fullState.AckAccepted;
                snapshot.FullHistoryProgressSignalCount = fullState.ProgressSignalCount;
                snapshot.FullHistoryLastProgressReason = fullState.LastProgressReason;
                snapshot.FullHistoryLastProgressUtc = fullState.LastProgressUtc;
            }

            return snapshot;
        }
    }
}
