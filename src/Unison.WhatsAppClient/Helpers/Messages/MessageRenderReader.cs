using System;
using System.Collections.Generic;
using System.Linq;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>
    /// What an incoming envelope should put on screen: the preview line, which kind of media it is,
    /// and the media sub-message the download path needs.
    /// </summary>
    public sealed class MessageRenderInfo
    {
        public string Content { get; set; }
        public bool IsImage { get; set; }
        public bool IsVideo { get; set; }
        public bool IsGif { get; set; }
        public bool IsSticker { get; set; }
        public string Caption { get; set; }
        public Proto.Message.Types.ImageMessage ImageMessage { get; set; }
        public Proto.Message.Types.StickerMessage StickerMessage { get; set; }
        public Proto.Message.Types.VideoMessage VideoMessage { get; set; }
        public bool IsAudio { get; set; }
        public bool IsVoice { get; set; }
        public bool IsDocument { get; set; }
        public Proto.Message.Types.DocumentMessage DocumentMessage { get; set; }
        public Proto.Message.Types.AudioMessage AudioMessage { get; set; }
        public bool IsContact { get; set; }
        public string ContactDisplayName { get; set; }
        public string ContactVcard { get; set; }
        public string ContactJid { get; set; }
        public string ContactPhoneDigits { get; set; }

        /// <summary>A pinned point or a live location share.</summary>
        public bool IsLocation { get; set; }

        public double LocationLatitude { get; set; }

        public double LocationLongitude { get; set; }

        public bool HasLocationCoordinates { get; set; }

        public string LocationName { get; set; }

        public string LocationAddress { get; set; }

        // Filled in by the caller from the envelope's context info, which needs name resolution.
        public string QuotedText { get; set; }
        public string QuotedSenderName { get; set; }
        public List<string> MentionedJids { get; set; }

        public ChatPreviewKind PreviewKind
        {
            get
            {
                if (IsSticker) return ChatPreviewKind.Sticker;
                if (IsImage) return ChatPreviewKind.Image;
                if (IsGif) return ChatPreviewKind.Gif;
                if (IsVideo) return ChatPreviewKind.Video;
                if (IsDocument) return ChatPreviewKind.Document;
                if (IsContact) return ChatPreviewKind.Contact;
                if (IsLocation) return ChatPreviewKind.Location;
                if (IsVoice || IsAudio) return ChatPreviewKind.Voice;
                return ChatPreviewKind.Text;
            }
        }
    }

    /// <summary>
    /// Reads an incoming envelope into <see cref="MessageRenderInfo"/>.
    /// </summary>
    /// <remarks>
    /// A cascade of "if this field is set, it is that kind of message", where the order of the arms
    /// is part of the meaning rather than an accident of writing: an envelope assembled field by
    /// field can arrive with more than one set, and the first match wins. Returning null means
    /// "this is not a row in the timeline" — a reaction or a revocation changes a message that is
    /// already there.
    /// </remarks>
    public static class MessageRenderReader
    {
        /// <param name="log">Optional diagnostics sink; the reader itself decides nothing by it.</param>
        public static MessageRenderInfo Read(Proto.Message msg, Action<string> log = null)
        {
            Proto.Message unwrapped = ProtoMessageUnwrap.Run(msg);
            if (unwrapped == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(unwrapped.Conversation))
            {
                return new MessageRenderInfo { Content = unwrapped.Conversation };
            }

            if (unwrapped.ExtendedTextMessage != null &&
                !string.IsNullOrEmpty(unwrapped.ExtendedTextMessage.Text))
            {
                return new MessageRenderInfo { Content = unwrapped.ExtendedTextMessage.Text };
            }

            // Sticker before image, and not by preference: a live envelope merged field by field can
            // leave both set, and the image in that case is the sticker's thumbnail.
            if (unwrapped.StickerMessage != null)
            {
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.Sticker,
                    IsSticker = true,
                    StickerMessage = unwrapped.StickerMessage
                };
            }

            if (unwrapped.ImageMessage != null)
            {
                string caption = unwrapped.ImageMessage.Caption ?? string.Empty;
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.ForImage(caption),
                    IsImage = true,
                    Caption = caption,
                    ImageMessage = unwrapped.ImageMessage
                };
            }

            // Baileys: ptvMessage is a VideoMessage (circle / status video note).
            Proto.Message.Types.VideoMessage video =
                unwrapped.VideoMessage ?? unwrapped.PtvMessage;
            if (video != null)
            {
                bool isGif = video.GifPlayback;
                return new MessageRenderInfo
                {
                    Content = isGif
                        ? MediaPreviewTag.WithCaption(MediaPreviewTag.Gif, video.Caption)
                        : MediaPreviewTag.ForVideo(video.Caption),
                    IsVideo = !isGif,
                    IsGif = isGif,
                    Caption = video.Caption ?? string.Empty,
                    VideoMessage = video
                };
            }

            if (unwrapped.DocumentMessage != null)
            {
                // The caption first: it is what the sender wrote, and the file name is only the
                // fallback for the common case of a document sent with nothing said about it.
                string label = !string.IsNullOrWhiteSpace(unwrapped.DocumentMessage.Caption)
                    ? unwrapped.DocumentMessage.Caption
                    : unwrapped.DocumentMessage.FileName;
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.ForDocument(label),
                    IsDocument = true,
                    DocumentMessage = unwrapped.DocumentMessage
                };
            }

            if (unwrapped.AudioMessage != null)
            {
                bool isVoice = unwrapped.AudioMessage.Ptt == true;
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.ForAudio(isVoice),
                    IsAudio = true,
                    IsVoice = isVoice,
                    AudioMessage = unwrapped.AudioMessage
                };
            }

            // Reaction envelopes are handled by IChatMessageMapper / IReactionMapper, not as rows.
            if (IncomingReactionEnvelope.IsPayload(unwrapped))
            {
                return null;
            }

            // Three of them, and the newest is the one in use: a poll sent by a current WhatsApp
            // arrives as V3. Only V1 was read here, so the ones people actually receive fell off
            // the end of this cascade as unknown and were never drawn — while the background task,
            // which reads all three, still raised the toast for them. A notification about a
            // message that was nowhere in the app.
            if (unwrapped.PollCreationMessageV3 != null)
            {
                return new MessageRenderInfo
                {
                    Content = "[Poll] " + unwrapped.PollCreationMessageV3.Name
                };
            }

            if (unwrapped.PollCreationMessageV2 != null)
            {
                return new MessageRenderInfo
                {
                    Content = "[Poll] " + unwrapped.PollCreationMessageV2.Name
                };
            }

            if (unwrapped.PollCreationMessage != null)
            {
                return new MessageRenderInfo
                {
                    Content = "[Poll] " + unwrapped.PollCreationMessage.Name
                };
            }

            if (unwrapped.ProtocolMessage != null)
            {
                MessageRenderInfo protocolRow;
                if (TryReadProtocolMessage(unwrapped.ProtocolMessage, log, out protocolRow))
                {
                    return protocolRow;
                }
            }

            if (unwrapped.ContactMessage != null)
            {
                ContactVcardInfo parsed = ContactVcardReader.Read(
                    unwrapped.ContactMessage.DisplayName,
                    unwrapped.ContactMessage.Vcard);
                string name = !string.IsNullOrWhiteSpace(parsed.DisplayName)
                    ? parsed.DisplayName
                    : unwrapped.ContactMessage.DisplayName;
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.ForContact(name),
                    IsContact = true,
                    ContactDisplayName = name ?? string.Empty,
                    ContactVcard = unwrapped.ContactMessage.Vcard,
                    ContactJid = parsed.Jid,
                    ContactPhoneDigits = parsed.PhoneDigits
                };
            }

            // Several cards at once: one envelope, no single name to put on it.
            // MVP keeps array cards as a text preview; single-card Kind.Contact is enough for chrome.
            if (unwrapped.ContactsArrayMessage != null)
            {
                return new MessageRenderInfo { Content = "[Contacts]" };
            }

            if (unwrapped.LocationMessage != null)
            {
                var loc = unwrapped.LocationMessage;
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.ForLocation(loc.Name, loc.Address),
                    IsLocation = true,
                    LocationLatitude = loc.DegreesLatitude,
                    LocationLongitude = loc.DegreesLongitude,
                    HasLocationCoordinates = loc.HasDegreesLatitude || loc.HasDegreesLongitude,
                    LocationName = loc.Name,
                    LocationAddress = loc.Address
                };
            }

            // Live location is its own field, not a LocationMessage that happens to move. It has
            // no name or address; the sender's caption is the only label it carries.
            if (unwrapped.LiveLocationMessage != null)
            {
                var live = unwrapped.LiveLocationMessage;
                return new MessageRenderInfo
                {
                    Content = MediaPreviewTag.ForLocation(live.Caption, null),
                    IsLocation = true,
                    LocationLatitude = live.DegreesLatitude,
                    LocationLongitude = live.DegreesLongitude,
                    HasLocationCoordinates = live.HasDegreesLatitude || live.HasDegreesLongitude,
                    LocationName = live.Caption
                };
            }

            if (unwrapped.CallLogMesssage != null)
            {
                return new MessageRenderInfo
                {
                    Content = CallLogMessagePreview.Format(unwrapped.CallLogMesssage)
                };
            }

            if (unwrapped.ScheduledCallCreationMessage != null)
            {
                return new MessageRenderInfo
                {
                    Content = "[Scheduled Call] " + unwrapped.ScheduledCallCreationMessage.Title
                };
            }

            if (unwrapped.Call != null)
            {
                return new MessageRenderInfo { Content = "[Call]" };
            }

            MessageRenderInfo business;
            if (TryReadBusinessMessage(unwrapped, out business))
            {
                return business;
            }

            if (unwrapped.SenderKeyDistributionMessage != null)
            {
                return null;
            }

            if (log != null)
            {
                log("Unknown message type, no content extracted: " + DescribeSetFields(unwrapped));
            }

            return null;
        }

        /// <summary>
        /// Business / official-account shells (template, interactive, buttons, list, HSM).
        /// Returns a placeholder when the type is present but carries no extractable text —
        /// same idea as the background preview's <c>[Message]</c> fallback.
        /// </summary>
        private static bool TryReadBusinessMessage(Proto.Message unwrapped, out MessageRenderInfo info)
        {
            info = null;
            if (unwrapped == null)
            {
                return false;
            }

            string text = FirstNonEmpty(
                unwrapped.InteractiveMessage?.Body?.Text,
                unwrapped.InteractiveMessage?.Header?.Title,
                unwrapped.InteractiveMessage?.Footer?.Text,
                unwrapped.TemplateMessage?.HydratedFourRowTemplate?.HydratedContentText,
                unwrapped.TemplateMessage?.HydratedFourRowTemplate?.HydratedTitleText,
                unwrapped.TemplateMessage?.HydratedTemplate?.HydratedContentText,
                unwrapped.TemplateMessage?.HydratedTemplate?.HydratedTitleText,
                unwrapped.TemplateMessage?.InteractiveMessageTemplate?.Body?.Text,
                unwrapped.ButtonsMessage?.ContentText,
                unwrapped.ButtonsMessage?.Text,
                unwrapped.ListMessage?.Title,
                unwrapped.ListMessage?.Description,
                unwrapped.ProductMessage?.Body,
                unwrapped.OrderMessage?.Message,
                unwrapped.OrderMessage?.OrderTitle,
                unwrapped.HighlyStructuredMessage?.HydratedHsm?.HydratedFourRowTemplate?.HydratedContentText,
                unwrapped.HighlyStructuredMessage?.HydratedHsm?.HydratedTemplate?.HydratedContentText);

            bool isBusinessShell =
                unwrapped.InteractiveMessage != null ||
                unwrapped.TemplateMessage != null ||
                unwrapped.ButtonsMessage != null ||
                unwrapped.ListMessage != null ||
                unwrapped.HighlyStructuredMessage != null ||
                unwrapped.ProductMessage != null ||
                unwrapped.OrderMessage != null ||
                unwrapped.InvoiceMessage != null;

            if (!isBusinessShell)
            {
                return false;
            }

            info = new MessageRenderInfo
            {
                Content = string.IsNullOrWhiteSpace(text) ? "[Message]" : text.Trim()
            };
            return true;
        }

        private static string FirstNonEmpty(params string[] candidates)
        {
            if (candidates == null)
            {
                return null;
            }

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(candidates[i]))
                {
                    return candidates[i];
                }
            }

            return null;
        }

        /// <summary>
        /// True when the protocol message is accounted for, whether or not it renders.
        /// </summary>
        private static bool TryReadProtocolMessage(
            Proto.Message.Types.ProtocolMessage protocol,
            Action<string> log,
            out MessageRenderInfo info)
        {
            info = null;

            // The delete, applied as an update to the message it names.
            if ((int)protocol.Type == 0)
            {
                return true;
            }

            // An edit is applied to the message it names (IncomingMessageEdit), never rendered.
            if (protocol.Type == Proto.Message.Types.ProtocolMessage.Types.Type.MessageEdit)
            {
                return true;
            }

            if (protocol.HistorySyncNotification != null)
            {
                return true;
            }

            if (protocol.PeerDataOperationRequestResponseMessage != null)
            {
                if (log != null)
                {
                    log(DescribePeerDataOperation(protocol.PeerDataOperationRequestResponseMessage));
                }

                return true;
            }

            return false;
        }

        private static string DescribePeerDataOperation(
            Proto.Message.Types.PeerDataOperationRequestResponseMessage response)
        {
            var result = response.PeerDataOperationResult == null
                ? null
                : response.PeerDataOperationResult.FirstOrDefault();

            string fullCode = result != null && result.FullHistorySyncOnDemandRequestResponse != null
                ? result.FullHistorySyncOnDemandRequestResponse.ResponseCode.ToString()
                : string.Empty;
            string chunkCode = result != null && result.HistorySyncChunkRetryResponse != null
                ? result.HistorySyncChunkRetryResponse.ResponseCode.ToString()
                : string.Empty;

            return "PeerDataOperationResponse message observed: type=" +
                   response.PeerDataOperationRequestType +
                   ", stanzaId=" + response.StanzaId +
                   ", fullHistoryCode=" + fullCode +
                   ", chunkRetryCode=" + chunkCode;
        }

        private static string DescribeSetFields(Proto.Message unwrapped)
        {
            IEnumerable<string> names = unwrapped
                .GetType()
                .GetProperties()
                .Where(p => p.PropertyType == typeof(object) || p.PropertyType.IsClass)
                .Where(p => p.GetValue(unwrapped) != null)
                .Select(p => p.Name);

            return string.Join(", ", names);
        }
    }
}
