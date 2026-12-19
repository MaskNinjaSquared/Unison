using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>
    /// <see cref="IConnectionSocketControl"/> over the shared socket slot.
    /// </summary>
    public sealed class SlotConnectionSocketControl : IConnectionSocketControl
    {
        private readonly ConnectionSlot<IWireConnection> _socketSlot;

        public SlotConnectionSocketControl(ConnectionSlot<IWireConnection> socketSlot)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
        }

        public object Current => _socketSlot.Current;

        public bool IsConnected
        {
            get
            {
                IWireConnection socket = _socketSlot.Current;
                return socket != null && socket.IsConnected && socket.IsHandshakeComplete;
            }
        }

        public bool IsTransportOpen
        {
            get
            {
                IWireConnection socket = _socketSlot.Current;
                return socket != null && socket.IsConnected;
            }
        }

        public bool IsHandshakeComplete
        {
            get
            {
                IWireConnection socket = _socketSlot.Current;
                return socket != null && socket.IsHandshakeComplete;
            }
        }

        public bool Holds(object socket) => _socketSlot.Holds(socket as IWireConnection);

        public object AuthOf(object socket) => (socket as IWireConnection)?.Auth;

        public Task LogoutAsync(string reason) => _socketSlot.Current.LogoutAsync(reason);

        public object DetachCurrent()
        {
            IWireConnection staleSocket = _socketSlot.Current;
            _socketSlot.Current = null;
            return staleSocket;
        }

        public void DisconnectAndDispose(object socket)
        {
            var typed = socket as IWireConnection;
            if (typed == null)
            {
                return;
            }

            try { typed.Disconnect(); } catch { }
            try { typed.Dispose(); } catch { }
        }
    }
}
