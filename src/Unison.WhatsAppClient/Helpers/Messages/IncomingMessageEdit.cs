// =============================================================================
// IncomingMessageEdit
//
// Reads a sender's "edit message" envelope: protocolMessage type MESSAGE_EDIT
// (usually wrapped in editedMessage) naming the original by key and carrying
// the replacement text or caption. Shared by the live pump and history sync.
// =============================================================================
using Proto;

namespace Unison.WhatsAppClient.Helpers
{
    public static class IncomingMessageEdit
    {
        public static bool IsPayload(Message message)
        {
            return GetProtocol(message) != null;
        }

        /// <summary>
        /// True when <paramref name="message"/> is an edit. <paramref name="text"/> is null when the
        /// edit carries nothing this client renders (the envelope is still consumed).
        /// </summary>
        public static bool TryRead(Message message, out string targetMessageId, out string text)
        {
            targetMessageId = null;
            text = null;
            Message.Types.ProtocolMessage protocol = GetProtocol(message);
            if (protocol == null)
            {
                return false;
            }

            string id = protocol.Key?.Id;
            targetMessageId = string.IsNullOrWhiteSpace(id) ? null : id.Trim();
            text = ReadText(protocol.EditedMessage);
            return true;
        }

        /// <summary>The text the edited message now shows: body for text, caption for media.</summary>
        public static string ReadText(Message edited)
        {
            Message unwrapped = ProtoMessageUnwrap.Run(edited);
            if (unwrapped == null)
            {
                return null;
            }

            if (unwrapped.HasConversation)
            {
                return unwrapped.Conversation;
            }

            if (unwrapped.ExtendedTextMessage != null)
            {
                return unwrapped.ExtendedTextMessage.Text ?? string.Empty;
            }

            if (unwrapped.ImageMessage != null)
            {
                return unwrapped.ImageMessage.Caption ?? string.Empty;
            }

            Message.Types.VideoMessage video = unwrapped.VideoMessage ?? unwrapped.PtvMessage;
            if (video != null)
            {
                return video.Caption ?? string.Empty;
            }

            if (unwrapped.DocumentMessage != null)
            {
                return unwrapped.DocumentMessage.Caption ?? string.Empty;
            }

            return null;
        }

        private static Message.Types.ProtocolMessage GetProtocol(Message message)
        {
            Message.Types.ProtocolMessage protocol = ProtoMessageUnwrap.Run(message)?.ProtocolMessage;
            return protocol != null &&
                   protocol.HasType &&
                   protocol.Type == Message.Types.ProtocolMessage.Types.Type.MessageEdit
                ? protocol
                : null;
        }
    }
}
