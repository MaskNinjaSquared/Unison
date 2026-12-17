// =============================================================================
// IMessageWireActions
//
// Presence subscribe and pin-in-chat that today go through the UWP bridge socket.
// Portable MessageFacade calls this port; the adapter forwards to IMessageWireSocket.
// =============================================================================
using System.Threading.Tasks;
using Proto;

namespace Unison.WhatsAppClient.Abstractions
{
    /// <summary>Wire-side message actions that are not covered by IOutgoingMessageHost.</summary>
    public interface IMessageWireActions
    {
        /// <summary>Null / disconnected socket — presence subscribe is a no-op.</summary>
        bool CanSubscribePresence { get; }

        /// <summary>Null socket — pin must fail rather than pretend it was sent.</summary>
        bool CanSendPin { get; }

        /// <summary>Null socket — delete-for-me patch cannot be sent.</summary>
        bool CanSendDeleteForMe { get; }

        /// <summary>Null socket — delete-for-everyone revoke cannot be sent.</summary>
        bool CanSendDeleteForEveryone { get; }

        /// <summary>Null socket — message edit cannot be sent.</summary>
        bool CanSendEdit { get; }

        /// <summary>Null socket — reaction cannot be sent.</summary>
        bool CanSendReaction { get; }

        /// <summary>Null socket — star app-state patch cannot be sent.</summary>
        bool CanSendStar { get; }

        /// <summary>Null socket — contact card cannot be sent.</summary>
        bool CanSendContact { get; }

        /// <summary>Null socket — sticker cannot be sent.</summary>
        bool CanSendSticker { get; }

        /// <summary>Null socket — location cannot be sent.</summary>
        bool CanSendLocation { get; }

        Task PresenceSubscribeAsync(string jid);

        /// <summary>Account-wide online / offline. Null / disconnected socket — no-op.</summary>
        Task SendOwnAvailabilityAsync(bool available);

        Task SendPinInChatMessageAsync(
            string chatJid,
            MessageKey targetKey,
            bool pin,
            uint durationSeconds);

        /// <summary>
        /// Account-side delete-for-me app-state patch (Baileys chatModify deleteForMe).
        /// <paramref name="messageTimestampUnixSeconds"/> is WA message time in Unix seconds.
        /// </summary>
        Task DeleteMessageForMeAsync(
            string chatJid,
            string messageId,
            bool fromMe,
            long messageTimestampUnixSeconds,
            bool deleteMedia);

        /// <summary>Protocol revoke (delete for everyone) naming the target message key.</summary>
        Task SendDeleteForEveryoneAsync(string chatJid, MessageKey targetKey);

        /// <summary>Protocol edit replacing the text of <paramref name="targetKey"/> (our own message).</summary>
        Task SendEditAsync(string chatJid, MessageKey targetKey, string newText);

        /// <summary>
        /// Baileys reactionMessage: <paramref name="targetKey"/> is the reacted message;
        /// empty <paramref name="emoji"/> removes the sender's earlier reaction.
        /// </summary>
        Task SendReactionMessageAsync(string chatJid, MessageKey targetKey, string emoji);

        /// <summary>App-state starAction for one message.</summary>
        Task StarMessageAsync(string chatJid, string messageId, bool fromMe, bool starred);

        /// <summary>Sends a ContactMessage built from one or more vCard bodies.</summary>
        Task<string> SendContactMessageAsync(
            string chatJid,
            string displayName,
            System.Collections.Generic.IList<string> vcards,
            string explicitMessageId = null);

        /// <summary>Sends a finished WebP sticker (see <see cref="IMessageWireSocket.SendStickerMessageAsync"/>).</summary>
        Task<string> SendStickerMessageAsync(
            string chatJid,
            byte[] webpBytes,
            int width,
            int height,
            bool animated,
            string explicitMessageId = null);

        /// <summary>Sends a LocationMessage for the given coordinates.</summary>
        Task<string> SendLocationMessageAsync(
            string chatJid,
            double latitude,
            double longitude,
            string name,
            string address,
            string explicitMessageId = null);
    }
}
