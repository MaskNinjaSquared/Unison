// =============================================================================
// BrokerReconnectConsumeHost
//
// Foreground side of the broker reconnect request: interprocess lease, broker
// ownership snapshot, and the teardown of the broker socket + Noise session.
// Orchestration lives in BrokerReconnectConsumeDispatch. Stays in Unison.Uwp
// because SocketActivityInformation is WinRT.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Background;
using Unison.Core.Contracts;
using Unison.Uwp.Transport;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Windows.Networking.Sockets;

namespace Unison.Uwp.Services.WhatsApp
{
    public sealed class BrokerReconnectConsumeHost : IBrokerReconnectConsumeHost
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _socketSlot;
        private readonly ConnectionHealthHost _health;
        private readonly IRuntimeDiagnostics _diagnostics;
        private BrokerInterprocessLease _lease;

        public BrokerReconnectConsumeHost(
            ConnectionSlot<IWhatsAppSocket> socketSlot,
            ConnectionHealthHost health,
            IRuntimeDiagnostics diagnostics)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _health = health ?? throw new ArgumentNullException(nameof(health));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public Task<bool> ConsumeAsync() => BrokerReconnectConsumeDispatch.RunAsync(this);

        async Task<bool> IBrokerReconnectConsumeHost.TryAcquireBrokerReconnectLeaseAsync()
        {
            _lease = await BrokerInterprocessLock.AcquireAsync(
                "foreground:consume-reconnect",
                TimeSpan.FromSeconds(8),
                CancellationToken.None).ConfigureAwait(false);
            return _lease != null;
        }

        async Task IBrokerReconnectConsumeHost.ReleaseBrokerReconnectLeaseAsync()
        {
            BrokerInterprocessLease lease = _lease;
            _lease = null;
            if (lease != null)
            {
                await lease.ReleaseAsync().ConfigureAwait(false);
            }
        }

        void IBrokerReconnectConsumeHost.WriteBrokerReconnectLockTimeout() =>
            _diagnostics.Write(
                "socket-broker",
                "reconnect-request-lock-timeout");

        async Task<BrokerReconnectOwnershipSnapshot> IBrokerReconnectConsumeHost.LoadBrokerOwnershipSnapshotAsync()
        {
            BrokerOwnershipState state = await BrokerOwnershipStore.LoadAsync().ConfigureAwait(false);
            if (state == null)
            {
                return null;
            }

            return new BrokerReconnectOwnershipSnapshot
            {
                ReconnectRequired = state.ReconnectRequired,
                OwnerIsBroker = string.Equals(state.Owner, "broker", StringComparison.Ordinal),
                UpdatedUtc = state.UpdatedUtc,
                BrokerSocketStillRegistered =
                    SocketActivityInformation.AllSockets.ContainsKey(state.SocketId),
                SocketId = state.SocketId,
                SocketClosedCount = state.SocketClosedCount,
                LastReason = state.LastReason
            };
        }

        void IBrokerReconnectConsumeHost.WriteBrokerReconnectConsumed(
            BrokerReconnectOwnershipSnapshot snapshot,
            bool brokerEntryMissing) =>
            _diagnostics.Write(
                "socket-broker",
                "reconnect-request-consumed",
                "id=" + snapshot.SocketId +
                "; closeCount=" + snapshot.SocketClosedCount +
                "; reason=" + snapshot.LastReason +
                "; brokerEntryMissing=" + brokerEntryMissing);

        async Task IBrokerReconnectConsumeHost.TearDownAfterBrokerReconnectConsumeAsync(
            BrokerReconnectOwnershipSnapshot snapshot)
        {
            _health.Stop("broker-reconnect-request");
            await SocketBrokerCoordinator.DisposeBrokerSocketAsync(snapshot.SocketId)
                .ConfigureAwait(false);

            IWhatsAppSocket staleSocket = _socketSlot.Current;
            _socketSlot.Current = null;
            if (staleSocket != null)
            {
                try { staleSocket.Disconnect(); } catch { }
                try { staleSocket.Dispose(); } catch { }
            }

            await NoiseSessionStore.ClearAsync().ConfigureAwait(false);
        }

        void IBrokerReconnectConsumeHost.RecordBrokerReconnectConsumeFailed(Exception error) =>
            _diagnostics.RecordException(
                "socket-broker",
                "reconnect-request-consume-failed",
                error);
    }
}
