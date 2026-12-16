// =============================================================================
// ReconnectLifecycleOwner
//
// IReconnectLifecyclePort for ReconnectHost: pairing latch, health stop and
// status publish here; initialize / connect / pairing stage 2 stay host entry
// points reached through lazy delegates.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ReconnectLifecycleOwner : IReconnectLifecyclePort
    {
        private readonly ConnectionSessionHost _connectionSession;
        private readonly ConnectionHealthHost _health;
        private readonly Func<bool> _isConnected;
        private readonly Func<Task> _initialize;
        private readonly Func<Task> _connect;
        private readonly Func<Task> _runPairingStage2;
        private readonly Action<string> _publishStatus;
        private readonly Action<string> _pairingTrace;
        private readonly Action<string> _traceScheduleReason;

        public ReconnectLifecycleOwner(
            ConnectionSessionHost connectionSession,
            ConnectionHealthHost health,
            Func<bool> isConnected,
            Func<Task> initialize,
            Func<Task> connect,
            Func<Task> runPairingStage2,
            Action<string> publishStatus,
            Action<string> pairingTrace,
            Action<string> traceScheduleReason)
        {
            _connectionSession = connectionSession ?? throw new ArgumentNullException(nameof(connectionSession));
            _health = health ?? throw new ArgumentNullException(nameof(health));
            _isConnected = isConnected ?? throw new ArgumentNullException(nameof(isConnected));
            _initialize = initialize ?? throw new ArgumentNullException(nameof(initialize));
            _connect = connect ?? throw new ArgumentNullException(nameof(connect));
            _runPairingStage2 = runPairingStage2 ?? throw new ArgumentNullException(nameof(runPairingStage2));
            _publishStatus = publishStatus ?? throw new ArgumentNullException(nameof(publishStatus));
            _pairingTrace = pairingTrace ?? throw new ArgumentNullException(nameof(pairingTrace));
            _traceScheduleReason = traceScheduleReason ?? throw new ArgumentNullException(nameof(traceScheduleReason));
        }

        public bool IsConnected => _isConnected();

        public Task InitializeAsync() => _initialize();

        public Task ConnectAsync() => _connect();

        public void PublishReconnectingStatus() => _publishStatus("reconnecting");

        public void PairingTrace(string message) => _pairingTrace(message);

        public void TraceScheduleAutoReconnectReason(string reason) => _traceScheduleReason(reason);

        public void MarkPairingRestartPending(string reason) =>
            _connectionSession.MarkPairingRestartPending.Run(reason);

        public void StopConnectionHealthMonitor(string reason) => _health.Stop(reason);

        /// <summary>Reconnects after close code 515 to complete pairing stage 2.</summary>
        public void FireAndForgetPairingStage2Reconnect() => _ = _runPairingStage2();
    }
}
