// =============================================================================
// ConnectionBrokerTransferHost
//
// Socket / health / journal side of the foreground → broker transfer.
// Orchestration lives in ConnectionBrokerTransfer. Answers true only when the
// live socket reports ownership moved — never a fake handoff.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ConnectionBrokerTransferHost : IConnectionBrokerTransferHost
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _socketSlot;
        private readonly ConnectionHealthHost _health;
        private readonly BackgroundDisplayNamesPersistence _backgroundDisplayNames;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly Func<Task> _prepareForSuspend;
        private readonly Action<string> _publishStatus;

        public ConnectionBrokerTransferHost(
            ConnectionSlot<IWhatsAppSocket> socketSlot,
            ConnectionHealthHost health,
            BackgroundDisplayNamesPersistence backgroundDisplayNames,
            IRuntimeDiagnostics diagnostics,
            Func<Task> prepareForSuspend,
            Action<string> publishStatus)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _health = health ?? throw new ArgumentNullException(nameof(health));
            _backgroundDisplayNames = backgroundDisplayNames ?? throw new ArgumentNullException(nameof(backgroundDisplayNames));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _prepareForSuspend = prepareForSuspend ?? throw new ArgumentNullException(nameof(prepareForSuspend));
            _publishStatus = publishStatus ?? throw new ArgumentNullException(nameof(publishStatus));
        }

        public Task<bool> RunAsync(string reason) => ConnectionBrokerTransfer.RunAsync(this, reason);

        bool IConnectionBrokerTransferHost.HasReadyForegroundSocket
        {
            get
            {
                var socket = _socketSlot.Current;
                return ConnectionTransportReady.IsReady(
                    socket != null,
                    socket != null && socket.IsConnected,
                    socket != null && socket.IsHandshakeComplete);
            }
        }

        bool IConnectionBrokerTransferHost.IsAlreadyBrokerOwned
        {
            get
            {
                var socket = _socketSlot.Current;
                return socket != null && socket.IsSocketOwnedByBroker;
            }
        }

        void IConnectionBrokerTransferHost.StopHealthMonitor(string reason) => _health.Stop(reason);

        void IConnectionBrokerTransferHost.RestartHealthMonitor()
        {
            var socket = _socketSlot.Current;
            if (socket != null)
            {
                _health.Start(socket);
            }
        }

        Task IConnectionBrokerTransferHost.PersistBackgroundDisplayNamesAsync() =>
            _backgroundDisplayNames.PersistAsync();

        Task IConnectionBrokerTransferHost.PrepareForSuspendAsync() => _prepareForSuspend();

        Task<bool> IConnectionBrokerTransferHost.TransferSocketToBrokerAsync(string reason)
        {
            var socket = _socketSlot.Current;
            if (socket == null)
            {
                return Task.FromResult(false);
            }

            return socket.TransferSocketToBrokerAsync(reason);
        }

        void IConnectionBrokerTransferHost.PublishBackgroundConnection() => _publishStatus("background");

        void IConnectionBrokerTransferHost.WriteBrokerJournal(string eventName, string detail)
        {
            string enriched = detail;
            if (string.Equals(eventName, "service-transfer-complete", StringComparison.Ordinal))
            {
                var socket = _socketSlot.Current;
                enriched = "transport=" +
                    (socket != null ? socket.TransportName : string.Empty) +
                    "; " +
                    detail;
            }

            _diagnostics.Write("socket-broker", eventName, enriched);
        }

        void IConnectionBrokerTransferHost.RecordBrokerException(string eventName, Exception error) =>
            _diagnostics.RecordException("socket-broker", eventName, error);
    }
}
