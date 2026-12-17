// =============================================================================
// BridgeStatusWireActions
//
// Forwards IStatusWireActions to the live IMessageWireSocket from the bridge.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Status
{
    public sealed class BridgeStatusWireActions : IStatusWireActions
    {
        private readonly Func<IMessageWireSocket> _socket;

        public BridgeStatusWireActions(Func<IMessageWireSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool CanPublish
        {
            get
            {
                IMessageWireSocket socket = _socket();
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
            IMessageWireSocket socket = _socket();
            if (socket == null || !socket.IsConnected)
            {
                throw new InvalidOperationException("Not connected: the Status was not published.");
            }

            return socket.SendTextStatusAsync(text, backgroundArgb, textArgb, font, statusJidList);
        }

        public Task<string> SendImageStatusAsync(
            byte[] imageBytes,
            string caption,
            IList<string> statusJidList)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null || !socket.IsConnected)
            {
                throw new InvalidOperationException("Not connected: the Status was not published.");
            }

            return socket.SendImageStatusAsync(imageBytes, caption, statusJidList);
        }

        public Task<string> SendVideoStatusAsync(
            byte[] videoBytes,
            string mimeType,
            int seconds,
            int width,
            int height,
            byte[] thumbnail,
            string caption,
            IList<string> statusJidList)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null || !socket.IsConnected)
            {
                throw new InvalidOperationException("Not connected: the Status was not published.");
            }

            return socket.SendVideoStatusAsync(
                videoBytes, mimeType, seconds, width, height, thumbnail, caption, statusJidList);
        }
    }
}
