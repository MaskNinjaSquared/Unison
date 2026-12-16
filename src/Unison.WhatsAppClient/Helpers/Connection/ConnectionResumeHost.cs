// =============================================================================
// ConnectionResumeHost
//
// Foreground resume side effects: broker reclaim, broker reconnect consume,
// force-fresh latch, pump restart and journal. Orchestration lives in
// ConnectionResume. Connect / registration stay on the host as delegates.
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Connection;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ConnectionResumeHost : IConnectionResumeHost
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _socketSlot;
        private readonly ConnectionSessionFlags _sessionFlags;
        private readonly ConnectionHealthHost _health;
        private readonly IncomingMessagePump _incomingPump;
        private readonly SoftReconnectCoordinator _softReconnect;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly Func<Task<bool>> _consumeBrokerReconnect;
        private readonly Func<Task<bool>> _isRegistered;
        private readonly Func<int, bool, Task> _ensureConnected;
        private readonly Func<bool> _hasSharedKeyStore;
        private readonly Action<string> _publishStatus;

        public ConnectionResumeHost(
            ConnectionSlot<IWhatsAppSocket> socketSlot,
            ConnectionSessionFlags sessionFlags,
            ConnectionHealthHost health,
            IncomingMessagePump incomingPump,
            SoftReconnectCoordinator softReconnect,
            IRuntimeDiagnostics diagnostics,
            Func<Task<bool>> consumeBrokerReconnect,
            Func<Task<bool>> isRegistered,
            Func<int, bool, Task> ensureConnected,
            Func<bool> hasSharedKeyStore,
            Action<string> publishStatus)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _sessionFlags = sessionFlags ?? throw new ArgumentNullException(nameof(sessionFlags));
            _health = health ?? throw new ArgumentNullException(nameof(health));
            _incomingPump = incomingPump ?? throw new ArgumentNullException(nameof(incomingPump));
            _softReconnect = softReconnect ?? throw new ArgumentNullException(nameof(softReconnect));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _consumeBrokerReconnect = consumeBrokerReconnect ?? throw new ArgumentNullException(nameof(consumeBrokerReconnect));
            _isRegistered = isRegistered ?? throw new ArgumentNullException(nameof(isRegistered));
            _ensureConnected = ensureConnected ?? throw new ArgumentNullException(nameof(ensureConnected));
            _hasSharedKeyStore = hasSharedKeyStore ?? throw new ArgumentNullException(nameof(hasSharedKeyStore));
            _publishStatus = publishStatus ?? throw new ArgumentNullException(nameof(publishStatus));
        }

        public Task RunAsync() => ConnectionResume.RunAsync(this);

        bool IConnectionResumeHost.IsFatalSessionEnded => _sessionFlags.FatalSessionEnded;

        void IConnectionResumeHost.ClearSuppressReconnect() => _sessionFlags.SuppressReconnect = false;

        Task<bool> IConnectionResumeHost.IsRegisteredAsync() => _isRegistered();

        Task<bool> IConnectionResumeHost.ConsumeBrokerReconnectRequestAsync() => _consumeBrokerReconnect();

        void IConnectionResumeHost.MarkForceFreshConnectOnResume() =>
            _sessionFlags.MarkForceFreshConnectOnResume();

        async Task<bool> IConnectionResumeHost.TryReclaimBrokerOwnedSocketAsync()
        {
            var brokerSocket = _socketSlot.Current;
            if (brokerSocket == null || !brokerSocket.IsSocketOwnedByBroker)
            {
                return false;
            }

            _diagnostics.Write(
                "socket-broker",
                "resume-reclaim-start",
                "transport=" + brokerSocket.TransportName);
            try
            {
                if (await brokerSocket.ReclaimSocketFromBrokerAsync())
                {
                    _sessionFlags.ClearForceFreshConnectOnResume();
                    _health.Start(brokerSocket);
                    _incomingPump.RestartIfNeeded();
                    _publishStatus("connected");
                    _diagnostics.Write(
                        "socket-broker",
                        "resume-reclaim-complete",
                        "transport=" + brokerSocket.TransportName);
                    return true;
                }
            }
            catch (Exception ex)
            {
                _diagnostics.RecordException(
                    "socket-broker",
                    "resume-reclaim-failed",
                    ex);
            }

            _sessionFlags.MarkForceFreshConnectOnResume();
            return false;
        }

        bool IConnectionResumeHost.ConsumeForceFreshConnectOnResume() =>
            _sessionFlags.ConsumeForceFreshConnectOnResume();

        Task IConnectionResumeHost.EnsureConnectedAsync(int timeoutMs, bool forceFreshTransport) =>
            _ensureConnected(timeoutMs, forceFreshTransport);

        void IConnectionResumeHost.RestartIncomingMessagePumpIfNeeded() =>
            _incomingPump.RestartIfNeeded();

        void IConnectionResumeHost.RequestSoftReconnect(string reason) =>
            _softReconnect.Schedule(reason);

        void IConnectionResumeHost.WriteResumeJournal(string eventName, string detail)
        {
            string enriched = string.Equals(eventName, "fast-resume-start", StringComparison.Ordinal)
                ? detail + "; sharedKeyStore=" + _hasSharedKeyStore()
                : detail;
            _diagnostics.Write("connection", eventName, enriched);
        }

        void IConnectionResumeHost.RecordResumeException(string eventName, Exception error)
        {
            Debug.WriteLine(
                "[WhatsAppService] Immediate resume reconnect failed: " +
                (error != null ? error.Message : string.Empty));
        }
    }
}
