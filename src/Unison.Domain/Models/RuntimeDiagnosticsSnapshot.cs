using System;
using System.Collections.Generic;
using System.Text;

namespace Unison.Core.Models
{
    /// <summary>
    /// Immutable-at-capture diagnostic snapshot. It deliberately contains counters and
    /// transport state only; message bodies and contact names are never included.
    /// </summary>
    public sealed class RuntimeDiagnosticsSnapshot
    {
        public DateTime CapturedUtc { get; set; }
        public string ConnectionStatus { get; set; }

        /// <summary>
        /// WhatsApp Web client version triplet for Noise payload (cache / embedded),
        /// displayed as <c>primary.secondary.tertiary</c> for Debug.
        /// </summary>
        public string WaWebClientVersion { get; set; }

        public bool IsServiceConnected { get; set; }
        public bool IsSocketConnected { get; set; }
        public bool IsHandshakeComplete { get; set; }
        public string TransportName { get; set; }
        public bool IsSocketOwnedByBroker { get; set; }
        public bool IsConnecting { get; set; }
        public bool IsReconnecting { get; set; }
        public bool SuppressReconnect { get; set; }
        public bool IncomingPumpRunning { get; set; }
        public int IncomingPumpGeneration { get; set; }
        public string IncomingPumpStage { get; set; }
        public string IncomingPumpMessageId { get; set; }
        public DateTime IncomingPumpStageUtc { get; set; }
        public bool HistorySyncProcessing { get; set; }
        public bool HistoryCatchUpBannerActive { get; set; }
        public bool FullHistoryOnDemandPending { get; set; }
        public string FullHistoryOnDemandRequestId { get; set; }
        public string FullHistoryTriggerReason { get; set; }
        public bool FullHistoryAckAccepted { get; set; }
        public int FullHistoryProgressSignalCount { get; set; }
        public string FullHistoryLastProgressReason { get; set; }
        public DateTime FullHistoryLastProgressUtc { get; set; }
        public bool EnrichmentAwaitingHeavyHistory { get; set; }
        public DateTime LastHistorySyncReceivedUtc { get; set; }
        public string LastHistorySyncType { get; set; }
        public int SqliteHistoryConversationsAccumulated { get; set; }
        public int InitialSyncProcessedConversations { get; set; }
        public int InitialSyncTotalConversations { get; set; }
        public bool PersistPending { get; set; }
        public bool OfflineReplayFlushRequested { get; set; }
        public int LiveIncomingQueueDepth { get; set; }
        public int OfflineIncomingQueueDepth { get; set; }
        public int SocketNodeQueueDepth { get; set; }
        public int PendingQueryCount { get; set; }
        public long LastDispatchDurationMs { get; set; }
        public string LastDispatchNodeTag { get; set; }
        public int OfflinePersistPendingMessageCount { get; set; }
        public int LoadedChatCount { get; set; }
        public int LoadedMessageCount { get; set; }
        public long InboundFrameCount { get; set; }
        public long DecodedNodeCount { get; set; }
        public long DecryptedEventCount { get; set; }
        public long AppliedMessageCount { get; set; }
        public long SendAttemptCount { get; set; }
        public long SendSuccessCount { get; set; }
        public long SendFailureCount { get; set; }
        public DateTime LastConnectionEventUtc { get; set; }
        public DateTime LastInboundFrameUtc { get; set; }
        public DateTime LastNodeProgressUtc { get; set; }
        public DateTime LastDecryptedEventUtc { get; set; }
        public DateTime LastAppliedMessageUtc { get; set; }
        public DateTime LastSendAttemptUtc { get; set; }
        public DateTime LastSendSuccessUtc { get; set; }
        public DateTime LastSendFailureUtc { get; set; }
        public ulong MemoryUsageBytes { get; set; }
        public ulong MemoryLimitBytes { get; set; }
        public string MemoryUsageLevel { get; set; }

        /// <summary>Keys in the LID memory cache (two per pair).</summary>
        public int LidCacheEntries { get; set; }

        /// <summary>Longest wait any caller saw on the LID memory cache lock this process.</summary>
        public long LidCacheMaxLockWaitMs { get; set; }

        /// <summary>How many <c>ui-hold-timeout</c> events this process logged.</summary>
        public long UiHoldTimeoutCount { get; set; }

        /// <summary>Whether the offline tip book (or its post-flush quiet) is busy right now.</summary>
        public bool OfflineTipBusy { get; set; }

        /// <summary>Lifecycle baseline lines (startup, chat open, list refresh, holds), or null.</summary>
        public IReadOnlyList<string> LifecycleBaseline { get; set; }

        /// <summary>Active call id, or null when none.</summary>
        public string CallId { get; set; }

        /// <summary>ActiveCallPhase name, or null.</summary>
        public string CallPhase { get; set; }

        public bool CallIsInbound { get; set; }

        public bool CallIsMuted { get; set; }

        public bool CallHasCallKey { get; set; }

        public bool CallHasRelayKey { get; set; }

        public int CallRelayEndpointCount { get; set; }

        public bool CallMediaLoop { get; set; }

        public bool CallMediaReady { get; set; }

        public int CallUnprotectFailCount { get; set; }

        public int CallDecodedAudioFrames { get; set; }

        public long CallPacketsSent { get; set; }

        public string CallPeerMediaLid { get; set; }

        public DateTime CallDialDeadlineUtc { get; set; }

        public string CallLastTag { get; set; }

        public string CallLastDecision { get; set; }

        /// <summary>
        /// Result of <c>WebPHelpers.HasWebPCodec</c> (ApiContract 7 + WebpDecoderId in enumerator).
        /// Can be a false positive on Mobile if a codec pack registers the id but XAML still fails.
        /// </summary>
        public bool WebPSupportEnabled { get; set; }

        public bool WebPApiContract7 { get; set; }

        public bool WebPDecoderIdListed { get; set; }

        /// <summary>
        /// Last libwebp decode attempt: ok / DllNotFound / fail / pngEncodeFail / empty / notProbed.
        /// </summary>
        public string WebPDecodeStatus { get; set; }

        /// <summary>Whether <c>libwebp.dll</c> is at the package root (DllImport path).</summary>
        public string WebPLibInPackage { get; set; }

        /// <summary>Whether <c>libsharpyuv.dll</c> is at the package root.</summary>
        public string WebPSharpYuvInPackage { get; set; }

        public bool IsPotentiallyStalled
        {
            get
            {
                if (!IsServiceConnected || IsSocketOwnedByBroker)
                {
                    return false;
                }

                if (LastInboundFrameUtc != DateTime.MinValue &&
                    CapturedUtc - LastInboundFrameUtc > TimeSpan.FromSeconds(70))
                {
                    return true;
                }

                if (SocketNodeQueueDepth > 0 && LastNodeProgressUtc != DateTime.MinValue &&
                    CapturedUtc - LastNodeProgressUtc > TimeSpan.FromSeconds(75))
                {
                    return true;
                }

                if ((LiveIncomingQueueDepth + OfflineIncomingQueueDepth) > 0 && !IncomingPumpRunning)
                {
                    return true;
                }

                if (IncomingPumpRunning &&
                    IncomingPumpStageUtc != DateTime.MinValue &&
                    CapturedUtc - IncomingPumpStageUtc > TimeSpan.FromSeconds(18) &&
                    (!string.IsNullOrWhiteSpace(IncomingPumpMessageId) ||
                     LiveIncomingQueueDepth + OfflineIncomingQueueDepth > 0))
                {
                    return true;
                }

                return false;
            }
        }

        public string ToCompactLine()
        {
            return string.Format(
                "status={0}; service={1}; socket={2}; handshake={3}; transport={4}; brokerOwned={5}; connecting={6}; reconnecting={7}; " +
                "qLive={8}; qOffline={9}; qNode={10}; pendingIq={11}; pump={12}; pumpStage={13}; pumpGen={14}; history={15}; " +
                "frames={16}; nodes={17}; decrypted={18}; applied={19}; send={20}/{21}/{22}; mem={23}/{24}MB; stalled={25}; " +
                "lidCache={26}; lidCacheMaxWaitMs={27}",
                ConnectionStatus ?? string.Empty,
                IsServiceConnected,
                IsSocketConnected,
                IsHandshakeComplete,
                TransportName ?? string.Empty,
                IsSocketOwnedByBroker,
                IsConnecting,
                IsReconnecting,
                LiveIncomingQueueDepth,
                OfflineIncomingQueueDepth,
                SocketNodeQueueDepth,
                PendingQueryCount,
                IncomingPumpRunning,
                IncomingPumpStage ?? string.Empty,
                IncomingPumpGeneration,
                HistorySyncProcessing,
                InboundFrameCount,
                DecodedNodeCount,
                DecryptedEventCount,
                AppliedMessageCount,
                SendAttemptCount,
                SendSuccessCount,
                SendFailureCount,
                MemoryUsageBytes / (1024UL * 1024UL),
                MemoryLimitBytes / (1024UL * 1024UL),
                IsPotentiallyStalled,
                LidCacheEntries,
                LidCacheMaxLockWaitMs);
        }

        public string ToDisplayText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("UNISON RUNTIME HEALTH");
            sb.AppendLine("Captured (UTC): " + FormatUtc(CapturedUtc));
            sb.AppendLine();
            sb.AppendLine("Connection");
            sb.AppendLine("  Status: " + (ConnectionStatus ?? "<none>"));
            sb.AppendLine("  WA Web version: " + (WaWebClientVersion ?? "<none>"));
            sb.AppendLine("  Service ready: " + YesNo(IsServiceConnected));
            sb.AppendLine("  WebSocket: " + YesNo(IsSocketConnected));
            sb.AppendLine("  Handshake: " + YesNo(IsHandshakeComplete));
            sb.AppendLine("  Transport: " + (TransportName ?? "<none>"));
            sb.AppendLine("  Socket owned by broker: " + YesNo(IsSocketOwnedByBroker));
            sb.AppendLine("  Connecting / reconnecting: " + YesNo(IsConnecting) + " / " + YesNo(IsReconnecting));
            sb.AppendLine("  Reconnect suppressed: " + YesNo(SuppressReconnect));
            sb.AppendLine();
            sb.AppendLine("Active call");
            sb.AppendLine("  Call id: " + (CallId ?? "<none>"));
            sb.AppendLine("  Phase: " + (CallPhase ?? "<none>"));
            sb.AppendLine("  Inbound: " + YesNo(CallIsInbound));
            sb.AppendLine("  Mic muted: " + YesNo(CallIsMuted));
            sb.AppendLine("  Has callKey / relayKey: " + YesNo(CallHasCallKey) + " / " + YesNo(CallHasRelayKey));
            sb.AppendLine("  Relay endpoints: " + CallRelayEndpointCount);
            sb.AppendLine("  Media loop: " + YesNo(CallMediaLoop));
            sb.AppendLine("  Media ready (first decoded RTP): " + YesNo(CallMediaReady));
            sb.AppendLine("  Decoded / unprotect-fail: " + CallDecodedAudioFrames + " / " + CallUnprotectFailCount);
            sb.AppendLine("  RTP sent: " + CallPacketsSent);
            sb.AppendLine("  Peer media LID: " + (CallPeerMediaLid ?? "<none>"));
            sb.AppendLine("  Dial deadline: " + FormatUtc(CallDialDeadlineUtc));
            sb.AppendLine("  Last tag / decision: " + (CallLastTag ?? "<none>") + " / " + (CallLastDecision ?? "<none>"));
            sb.AppendLine();
            sb.AppendLine("Queues");
            sb.AppendLine("  Live / offline messages: " + LiveIncomingQueueDepth + " / " + OfflineIncomingQueueDepth);
            sb.AppendLine("  Incoming pump running: " + YesNo(IncomingPumpRunning));
            sb.AppendLine("  Incoming pump stage: " + (IncomingPumpStage ?? "<none>"));
            sb.AppendLine("  Incoming pump generation: " + IncomingPumpGeneration);
            sb.AppendLine("  Incoming pump message: " + (IncomingPumpMessageId ?? "<none>"));
            sb.AppendLine("  Incoming pump stage time: " + FormatUtc(IncomingPumpStageUtc));
            sb.AppendLine("  Protocol nodes: " + SocketNodeQueueDepth);
            sb.AppendLine("  Pending IQ queries: " + PendingQueryCount);
            sb.AppendLine(
                "  Last dispatch: " + LastDispatchDurationMs + " ms tag=" +
                (string.IsNullOrEmpty(LastDispatchNodeTag) ? "<none>" : LastDispatchNodeTag));
            sb.AppendLine("  Pending persistence messages: " + OfflinePersistPendingMessageCount);
            sb.AppendLine("  History sync: " + YesNo(HistorySyncProcessing));
            sb.AppendLine("  History catch-up banner: " + YesNo(HistoryCatchUpBannerActive));
            sb.AppendLine("  FULL_HISTORY pending: " + YesNo(FullHistoryOnDemandPending));
            sb.AppendLine("  FULL_HISTORY request id: " + (FullHistoryOnDemandRequestId ?? "<none>"));
            sb.AppendLine("  FULL_HISTORY trigger: " + (FullHistoryTriggerReason ?? "<none>"));
            sb.AppendLine("  FULL_HISTORY ack accepted: " + YesNo(FullHistoryAckAccepted));
            sb.AppendLine("  FULL_HISTORY progress signals: " + FullHistoryProgressSignalCount);
            sb.AppendLine("  FULL_HISTORY last progress: " + (FullHistoryLastProgressReason ?? "<none>"));
            sb.AppendLine("  FULL_HISTORY last progress at: " + FormatUtc(FullHistoryLastProgressUtc));
            sb.AppendLine("  Enrichment waiting on history: " + YesNo(EnrichmentAwaitingHeavyHistory));
            sb.AppendLine("  Last history sync type: " + (LastHistorySyncType ?? "<none>"));
            sb.AppendLine("  Last history sync received: " + FormatUtc(LastHistorySyncReceivedUtc));
            sb.AppendLine("  SQLite history conversations (chunk accum): " + SqliteHistoryConversationsAccumulated);
            sb.AppendLine("  Initial sync processed/total: " + InitialSyncProcessedConversations + " / " + InitialSyncTotalConversations);
            sb.AppendLine();
            sb.AppendLine("Counters");
            sb.AppendLine("  Inbound frames / decoded nodes: " + InboundFrameCount + " / " + DecodedNodeCount);
            sb.AppendLine("  Decrypted / applied: " + DecryptedEventCount + " / " + AppliedMessageCount);
            sb.AppendLine("  Send attempts / success / failure: " + SendAttemptCount + " / " + SendSuccessCount + " / " + SendFailureCount);
            sb.AppendLine("  Loaded chats / messages: " + LoadedChatCount + " / " + LoadedMessageCount);
            sb.AppendLine();
            sb.AppendLine("Last activity (UTC)");
            sb.AppendLine("  Connection event: " + FormatUtc(LastConnectionEventUtc));
            sb.AppendLine("  Inbound frame: " + FormatUtc(LastInboundFrameUtc));
            sb.AppendLine("  Protocol progress: " + FormatUtc(LastNodeProgressUtc));
            sb.AppendLine("  Decrypted event: " + FormatUtc(LastDecryptedEventUtc));
            sb.AppendLine("  Applied message: " + FormatUtc(LastAppliedMessageUtc));
            sb.AppendLine("  Send attempt: " + FormatUtc(LastSendAttemptUtc));
            sb.AppendLine("  Send success: " + FormatUtc(LastSendSuccessUtc));
            sb.AppendLine("  Send failure: " + FormatUtc(LastSendFailureUtc));
            sb.AppendLine();
            sb.AppendLine("Memory");
            sb.AppendLine("  Usage / limit: " + (MemoryUsageBytes / (1024UL * 1024UL)) + " / " + (MemoryLimitBytes / (1024UL * 1024UL)) + " MB");
            sb.AppendLine("  Level: " + (MemoryUsageLevel ?? "unknown"));
            sb.AppendLine("  LID cache keys / max lock wait: " + LidCacheEntries + " / " + LidCacheMaxLockWaitMs + " ms");
            sb.AppendLine("  UI hold timeouts / offline-tip busy: " + UiHoldTimeoutCount + " / " + YesNo(OfflineTipBusy));
            sb.AppendLine();
            sb.AppendLine("Lifecycle baseline (ms)");
            if (LifecycleBaseline == null || LifecycleBaseline.Count == 0)
            {
                sb.AppendLine("  <none>");
            }
            else
            {
                foreach (string line in LifecycleBaseline)
                {
                    sb.AppendLine("  " + line);
                }
            }

            sb.AppendLine();
            sb.AppendLine("Media");
            sb.AppendLine("  webpSupportEnabled: " + (WebPSupportEnabled ? "true" : "false"));
            sb.AppendLine("  webpApiContract7: " + (WebPApiContract7 ? "true" : "false"));
            sb.AppendLine("  webpDecoderIdListed: " + (WebPDecoderIdListed ? "true" : "false"));
            sb.AppendLine("  webpDecode: " + (WebPDecodeStatus ?? "notProbed"));
            sb.AppendLine("  libwebpInPackage: " + (WebPLibInPackage ?? "unknown"));
            sb.AppendLine("  libsharpyuvInPackage: " + (WebPSharpYuvInPackage ?? "unknown"));
            sb.AppendLine();
            sb.AppendLine("Potential stall detected: " + YesNo(IsPotentiallyStalled));
            return sb.ToString();
        }

        private static string YesNo(bool value)
        {
            return value ? "yes" : "no";
        }

        private static string FormatUtc(DateTime value)
        {
            return value == DateTime.MinValue ? "<none>" : value.ToUniversalTime().ToString("O");
        }
    }
}
