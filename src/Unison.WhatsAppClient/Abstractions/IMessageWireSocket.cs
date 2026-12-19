// =============================================================================
// IMessageWireSocket
//
// Message stanzas on the live socket: sends, protocol edits (pin, revoke, edit,
// reaction), text Status, per-message delete-for-me and presence.
// =============================================================================
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IMessageWireSocket : IWireSocket
    {
        Task PresenceSubscribeAsync(string toJid);

        /// <summary>
        /// Account-wide online state. The server only forwards contacts' presence to a device
        /// that is available.
        /// </summary>
        Task SendAvailabilityAsync(bool available);

        /// <summary>
        /// Deletes one message for this account only (app-state deleteMessageForMe).
        /// Timestamp is Unix seconds.
        /// </summary>
        Task DeleteMessageForMeAsync(
            string jid,
            string messageId,
            bool fromMe,
            long messageTimestampUnixSeconds,
            bool deleteMedia = false);

        Task<string> SendTextMessageAsync(
            string jid,
            string text,
            string explicitMessageId = null,
            IList<string> mentions = null,
            bool mentionAll = false,
            OutgoingQuote quote = null,
            bool markAsForwarded = false,
            uint forwardingScore = 0);

        /// <summary>
        /// Publishes a text Status to status@broadcast for <paramref name="statusJidList"/>.
        /// Returns the message id.
        /// </summary>
        Task<string> SendTextStatusAsync(
            string text,
            uint backgroundArgb,
            uint textArgb,
            int font,
            IList<string> statusJidList);

        /// <summary>
        /// Publishes a JPEG image Status to status@broadcast for <paramref name="statusJidList"/>
        /// and waits for the server ack. Returns the message id.
        /// </summary>
        Task<string> SendImageStatusAsync(
            byte[] imageBytes,
            string caption,
            IList<string> statusJidList);

        /// <summary>
        /// Publishes a video Status to status@broadcast for <paramref name="statusJidList"/> and
        /// waits for the server ack. The bytes are sent as given (no transcoding);
        /// <paramref name="thumbnail"/> is the JPEG preview. Returns the message id.
        /// </summary>
        Task<string> SendVideoStatusAsync(
            byte[] videoBytes,
            string mimeType,
            int seconds,
            int width,
            int height,
            byte[] thumbnail,
            string caption,
            IList<string> statusJidList);

        Task<string> SendImageMessageAsync(
            string jid,
            byte[] imageBytes,
            string caption = null,
            string explicitMessageId = null);

        /// <summary>
        /// Sends a WebP sticker. <paramref name="webpBytes"/> is the final file (the wire
        /// layer does no transcoding); <paramref name="width"/> / <paramref name="height"/>
        /// are its pixel size and <paramref name="animated"/> mirrors the WebP animation flag.
        /// </summary>
        Task<string> SendStickerMessageAsync(
            string jid,
            byte[] webpBytes,
            int width,
            int height,
            bool animated,
            string explicitMessageId = null);

        Task<string> SendAudioMessageAsync(
            string jid,
            byte[] audioBytes,
            string mimeType,
            uint durationSeconds,
            bool isVoiceMessage = false,
            string explicitMessageId = null,
            bool viewOnce = false);

        Task<string> SendDocumentMessageAsync(
            string jid,
            byte[] documentBytes,
            string mimeType,
            string fileName,
            string caption = null,
            string explicitMessageId = null);

        Task<string> SendPinInChatMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            bool pin,
            uint durationSeconds = 604800);

        /// <summary>Revokes a message for everyone (protocol DeleteContent).</summary>
        Task<string> SendDeleteMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey);

        /// <summary>Replaces the text of one of our own sent messages (protocol MessageEdit).</summary>
        Task<string> SendEditMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            string newText);

        /// <summary>
        /// Baileys reactionMessage on <paramref name="targetKey"/>. Empty emoji removes.
        /// </summary>
        Task<string> SendReactionMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            string emoji);

        /// <summary>App-state starAction for one message.</summary>
        Task StarMessageAsync(string jid, string messageId, bool fromMe, bool starred);

        /// <summary>Sends a ContactMessage / ContactsArrayMessage built from vCard bodies.</summary>
        Task<string> SendContactMessageAsync(
            string jid,
            string displayName,
            IList<string> vcards,
            string explicitMessageId = null);

        /// <summary>Sends a LocationMessage for the given coordinates.</summary>
        Task<string> SendLocationMessageAsync(
            string jid,
            double latitude,
            double longitude,
            string name,
            string address,
            string explicitMessageId = null);
    }
}
