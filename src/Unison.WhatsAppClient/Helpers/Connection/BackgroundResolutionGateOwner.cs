// =============================================================================
// BackgroundResolutionGateOwner
//
// Owns IBackgroundResolutionGate for BackgroundResolutionPass: quiet wait,
// handshake, replay / catch-up / avatar gates and the status side effects.
// Every answer is read off shared DI state; nothing here holds its own.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class BackgroundResolutionGateOwner : IBackgroundResolutionGate
    {
        private readonly StartupQuietWaits _quietWaits;
        private readonly ConnectionSlot<IWireConnection> _socket;
        private readonly SyncWorkGate _syncWork;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly SyncStatusChannel _syncStatus;
        private readonly IRuntimeDiagnostics _diagnostics;

        public BackgroundResolutionGateOwner(
            StartupQuietWaits quietWaits,
            ConnectionSlot<IWireConnection> socket,
            SyncWorkGate syncWork,
            HistoryCatchUpHost historyCatchUp,
            SyncStatusChannel syncStatus,
            IRuntimeDiagnostics diagnostics)
        {
            _quietWaits = quietWaits ?? throw new ArgumentNullException(nameof(quietWaits));
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _syncWork = syncWork ?? throw new ArgumentNullException(nameof(syncWork));
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            _syncStatus = syncStatus ?? throw new ArgumentNullException(nameof(syncStatus));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public Task<bool> WaitForQuietAsync(TimeSpan budget, string reason, CancellationToken token) =>
            _quietWaits.WaitForQuietAsync(budget, reason, token);

        public bool IsHandshakeReady
        {
            get
            {
                IWireConnection socket = _socket.Current;
                return socket != null && socket.IsHandshakeComplete;
            }
        }

        public bool ShouldDeferReplay => _syncWork.IsReplayDrainActive;

        public bool IsHistoryCatchUpActive => _historyCatchUp.IsHistoryCatchUpActive;

        public bool ShouldDeferAvatarFetch(out string reason) =>
            _syncWork.ShouldDeferAvatarFetch(out reason);

        public void MarkEnrichmentAwaitingHeavyHistory() =>
            _historyCatchUp.HeavyHistoryEnrichment.SetAwaitingHeavyHistory(true);

        public void ClearSyncStatus() => _syncStatus.Raise(null);

        public void PublishClearedSyncStatus() => _syncStatus.Publish(null);

        public IDisposable TracePhase(string phase) => _quietWaits.TracePhase(phase);

        public void WriteDeferredCatchUp(string reason) =>
            _diagnostics.Write(
                "startup",
                "background-resolution-deferred",
                "reason=" + (reason ?? string.Empty));
    }
}
