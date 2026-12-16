// =============================================================================
// BridgeStatusWireActions
//
// Forwards IStatusWireActions to the live IWhatsAppSocket from the bridge.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Status
{
    public sealed class BridgeStatusWireActions : IStatusWireActions
    {
        private readonly IWhatsAppSocketProvider _sessions;

        public BridgeStatusWireActions(IWhatsAppSocketProvider sessions)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        }

        public bool CanPublish
        {
            get
            {
                IWhatsAppSocket socket = _sessions.Socket;
                return socket != null && socket.IsConnected;
            }
        }

        public Task<string> SendTextStatusAsync(
            string text,
            uint backgroundArgb,
            uint textArgb,
            int font,
            IList<string> statusJidList)
        {
            IWhatsAppSocket socket = _sessions.Socket;
            if (socket == null || !socket.IsConnected)
            {
                throw new InvalidOperationException("Not connected: the Status was not published.");
            }

            return socket.SendTextStatusAsync(text, backgroundArgb, textArgb, font, statusJidList);
        }
    }
}
