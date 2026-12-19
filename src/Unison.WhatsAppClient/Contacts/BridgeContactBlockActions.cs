// =============================================================================
// BridgeContactBlockActions
//
// Forwards block IQ to SocketBridge.UpdateBlockStatusAsync.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Contacts
{
    public sealed class BridgeContactBlockActions : IContactBlockActions
    {
        private readonly Func<IContactWireSocket> _socket;

        public BridgeContactBlockActions(Func<IContactWireSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool CanBlock
        {
            get
            {
                IContactWireSocket socket = _socket();
                return socket != null && socket.IsHandshakeComplete;
            }
        }

        public Task BlockAsync(string jid)
        {
            IContactWireSocket socket = _socket();
            if (socket == null || !socket.IsHandshakeComplete)
            {
                return Task.FromException(
                    new InvalidOperationException("Not connected: block was not sent."));
            }

            return socket.UpdateBlockStatusAsync(jid, block: true);
        }
    }
}
