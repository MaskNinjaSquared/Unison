// =============================================================================
// IWhatsAppSessionProvider (UWP bridge extension)
//
// Extends the portable Application provider with the app-side IWhatsAppSocket
// surface (legacy events / modules). Facades still in UWP take this type;
// portable façades take Unison.WhatsAppClient.Abstractions.IWhatsAppSessionProvider.
// =============================================================================
using System;
using Unison.Socket.Session;
using Unison.Uwp.Client;
using Unison.WhatsAppClient.Abstractions;
using AppSessionProvider = Unison.WhatsAppClient.Abstractions.IWhatsAppSessionProvider;

namespace Unison.Uwp.Services.Socket
{
    internal interface IWhatsAppSessionProvider : AppSessionProvider, IWhatsAppSocketProvider
    {
    }

    /// <summary>
    /// Reads the session out of the connection the service currently holds, when that connection
    /// is the bridge. Asking the service each time rather than caching is deliberate: the socket
    /// is replaced on every reconnect, and a facade holding yesterday's session would send into
    /// a closed one.
    /// </summary>
    internal sealed class BridgeSessionProvider : IWhatsAppSessionProvider, IAvatarSocketProvider
    {
        private readonly Func<IWireConnection> _socket;

        public BridgeSessionProvider(Func<IWireConnection> socket)
        {
            if (socket == null)
            {
                throw new ArgumentNullException(nameof(socket));
            }

            _socket = socket;
        }

        public WhatsAppSession Current
        {
            get
            {
                var bridge = _socket() as SocketBridge;
                return bridge != null ? bridge.Session : null;
            }
        }

        public IWhatsAppSocket Socket
        {
            get
            {
                // Only when the bridge is the one connected: under the legacy stack the socket
                // exists but none of what a new-stack facade asks of it does.
                return Current != null ? _socket() as IWhatsAppSocket : null;
            }
        }

        IAvatarSocket IAvatarSocketProvider.Socket => Socket;

        public bool IsReady
        {
            get
            {
                var session = Current;
                return session != null && session.Connection.IsConnected;
            }
        }

        public bool IsTransportReady
        {
            get
            {
                var socket = _socket();
                return socket != null && socket.IsHandshakeComplete;
            }
        }
    }
}
