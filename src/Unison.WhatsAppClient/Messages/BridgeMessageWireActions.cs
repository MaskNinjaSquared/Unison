// =============================================================================
// BridgeMessageWireActions
//
// Forwards IMessageWireActions to the live IMessageWireSocket from the bridge.
// =============================================================================
using System;
using System.Threading.Tasks;
using Proto;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Messages
{
    /// <summary>
    /// Internal: constructor takes the UWP bridge provider (<c>internal</c>).
    /// </summary>
    public sealed class BridgeMessageWireActions : IMessageWireActions
    {
        private readonly Func<IMessageWireSocket> _socket;

        public BridgeMessageWireActions(Func<IMessageWireSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool CanSubscribePresence
        {
            get
            {
                IMessageWireSocket socket = _socket();
                return socket != null && socket.IsConnected;
            }
        }

        public bool CanSendPin => _socket() != null;

        public bool CanSendDeleteForMe => _socket() != null;

        public bool CanSendDeleteForEveryone => _socket() != null;

        public bool CanSendEdit => _socket() != null;

        public bool CanSendReaction => _socket() != null;

        public bool CanSendStar => _socket() != null;

        public bool CanSendContact => _socket() != null;

        public bool CanSendSticker => _socket() != null;

        public bool CanSendLocation => _socket() != null;

        public Task PresenceSubscribeAsync(string jid)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null || !socket.IsConnected)
            {
                return Task.CompletedTask;
            }

            return socket.PresenceSubscribeAsync(jid);
        }

        public Task SendOwnAvailabilityAsync(bool available)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null || !socket.IsConnected)
            {
                return Task.CompletedTask;
            }

            return socket.SendAvailabilityAsync(available);
        }

        public Task SendPinInChatMessageAsync(
            string chatJid,
            MessageKey targetKey,
            bool pin,
            uint durationSeconds)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the message pin was not sent.");
            }

            return socket.SendPinInChatMessageAsync(chatJid, targetKey, pin, durationSeconds);
        }

        public Task DeleteMessageForMeAsync(
            string chatJid,
            string messageId,
            bool fromMe,
            long messageTimestampUnixSeconds,
            bool deleteMedia)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                return Task.CompletedTask;
            }

            return socket.DeleteMessageForMeAsync(
                chatJid,
                messageId,
                fromMe,
                messageTimestampUnixSeconds,
                deleteMedia);
        }

        public Task SendDeleteForEveryoneAsync(string chatJid, MessageKey targetKey)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the message revoke was not sent.");
            }

            return socket.SendDeleteMessageAsync(chatJid, targetKey);
        }

        public Task SendEditAsync(string chatJid, MessageKey targetKey, string newText)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the message edit was not sent.");
            }

            return socket.SendEditMessageAsync(chatJid, targetKey, newText);
        }

        public Task SendReactionMessageAsync(string chatJid, MessageKey targetKey, string emoji)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the reaction was not sent.");
            }

            return socket.SendReactionMessageAsync(chatJid, targetKey, emoji);
        }

        public Task StarMessageAsync(string chatJid, string messageId, bool fromMe, bool starred)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the star was not sent.");
            }

            return socket.StarMessageAsync(chatJid, messageId, fromMe, starred);
        }

        public Task<string> SendContactMessageAsync(
            string chatJid,
            string displayName,
            System.Collections.Generic.IList<string> vcards,
            string explicitMessageId = null)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the contact was not sent.");
            }

            return socket.SendContactMessageAsync(chatJid, displayName, vcards, explicitMessageId);
        }

        public Task<string> SendStickerMessageAsync(
            string chatJid,
            byte[] webpBytes,
            int width,
            int height,
            bool animated,
            string explicitMessageId = null)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the sticker was not sent.");
            }

            return socket.SendStickerMessageAsync(chatJid, webpBytes, width, height, animated, explicitMessageId);
        }

        public Task<string> SendLocationMessageAsync(
            string chatJid,
            double latitude,
            double longitude,
            string name,
            string address,
            string explicitMessageId = null)
        {
            IMessageWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: the location was not sent.");
            }

            return socket.SendLocationMessageAsync(
                chatJid,
                latitude,
                longitude,
                name,
                address,
                explicitMessageId);
        }
    }
}
