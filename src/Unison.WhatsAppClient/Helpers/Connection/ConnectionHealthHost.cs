// =============================================================================
// ConnectionHealthHost
//
// Starts / stops the connection-health monitor and the silent FULL_HISTORY
// chain around it, and supplies the loop bodies ConnectionHealthMonitorOwner
// runs. The owner keeps the CTS / Task.Run slots.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Helpers;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Connection;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ConnectionHealthHost : IConnectionHealthMonitorIoHost, IConnectionHealthOwnerPort
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _socketSlot;
        private readonly ConnectionSessionFlags _sessionFlags;
        private readonly IncomingMessagePump _incomingPump;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IUsyncGate _usyncGate;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly SoftReconnectCoordinator _softReconnect;
        private readonly ConnectionSessionHost _connectionSession;
        private readonly IHistorySyncTuning _historyTuning;
        private readonly ConnectionHealthMonitorOwner _monitors;

        public ConnectionHealthHost(
            ConnectionSlot<IWhatsAppSocket> socketSlot,
            ConnectionSessionFlags sessionFlags,
            IncomingMessagePump incomingPump,
            IRuntimeDiagnostics diagnostics,
            IUsyncGate usyncGate,
            HistoryCatchUpHost historyCatchUp,
            SoftReconnectCoordinator softReconnect,
            ConnectionSessionHost connectionSession,
            IHistorySyncTuning historyTuning)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _sessionFlags = sessionFlags ?? throw new ArgumentNullException(nameof(sessionFlags));
            _incomingPump = incomingPump ?? throw new ArgumentNullException(nameof(incomingPump));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _usyncGate = usyncGate;
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            _softReconnect = softReconnect ?? throw new ArgumentNullException(nameof(softReconnect));
            _connectionSession = connectionSession ?? throw new ArgumentNullException(nameof(connectionSession));
            _historyTuning = historyTuning ?? throw new ArgumentNullException(nameof(historyTuning));
            _monitors = new ConnectionHealthMonitorOwner(this);
        }

        public void Start(IWhatsAppSocket socket)
        {
            _monitors.Start(socket);
            // Mobile (cascade off): silent probes are the progressive path after
            // empty-ack ghost. High keeps cascade + periodic safety instead.
            if (SilentFullHistoryPolicy.ShouldArmOnHealthStart(_historyTuning.AllowStagnantRepairCascade))
            {
                // Arm only — first fire waits for loud catch-up finish + tip stale.
                _historyCatchUp.ArmSilentChain("post-init", fireSoon: false);
            }
        }

        public void Stop(string reason)
        {
            // Always disarm — Arm is Low/Mobile-only, but Stop is cheap and keeps
            // a leftover schedule from firing after socket teardown.
            _historyCatchUp.StopSilentChain(reason ?? string.Empty);
            _monitors.Stop(reason);
        }

        // --- IConnectionHealthMonitorIoHost ----------------------------------

        Task IConnectionHealthMonitorIoHost.RunHealthLoopAsync(object socket, CancellationToken token)
        {
            var typed = socket as IWhatsAppSocket;
            if (typed == null)
            {
                return Task.CompletedTask;
            }

            // ConnectionStabilityExperiment: defer-aware (usync / FULL_HISTORY) by default.
            // Flip Enabled off to restore the pure 1.8.3 force-reconnect loop for A/B.
            var host = new ConnectionHealthSocketHost(
                this,
                typed,
                _socketSlot,
                _sessionFlags,
                _incomingPump,
                _diagnostics,
                _usyncGate);
            if (ConnectionStabilityExperiment.UseDeferAwareHealthMonitor)
            {
                return ConnectionHealthMonitor.RunDeferAwareAsync(host, token);
            }

            return ConnectionHealthMonitor.RunLegacy183Async(host, token);
        }

        Task IConnectionHealthMonitorIoHost.RunPeriodicFullHistorySafetyLoopAsync(CancellationToken token) =>
            _historyCatchUp.RunPeriodicFullHistorySafetyLoopAsync(token);

        // --- IConnectionHealthOwnerPort --------------------------------------

        bool IConnectionHealthOwnerPort.IsHistoryCatchUpActive => _historyCatchUp.IsHistoryCatchUpActive;

        void IConnectionHealthOwnerPort.RequestSoftReconnect(string reason) => _softReconnect.Schedule(reason);

        void IConnectionHealthOwnerPort.LatchFatalAndReportStream(string code)
        {
            _connectionSession.LatchFatalSession("health-" + code);
            _connectionSession.ReportStreamError(code);
        }
    }
}
