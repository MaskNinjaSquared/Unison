// =============================================================================
// IncomingChatMessageSnapshot
//
// Builds the ChatMessageContentSnapshot the incoming pump hands to
// MessageFacade.GetChatMessage. Kept out of the model type so Models does not
// depend on Helpers (MessageRenderInfo).
// =============================================================================
using System.Collections.Generic;
using Unison.Core.Models;
using Unison.Core.Helpers;

namespace Unison.WhatsAppClient.Helpers
{
    public static class IncomingChatMessageSnapshot
    {
        /// <summary>
        /// Media flags and caption come from <paramref name="renderInfo"/> when present;
        /// quote/forward fields are already resolved by the caller.
        /// </summary>
        public static ChatMessageContentSnapshot FromRender(
            MessageRenderInfo renderInfo,
            string text,
            bool isForwarded,
            string quotedText,
            ChatPreviewKind quotedKind,
            string quotedSenderName,
            string quotedParticipantJid,
            string quotedMessageId,
            List<string> mentionedJids,
            bool mentionAll = false)
        {
            return new ChatMessageContentSnapshot
            {
                Text = text,
                IsImage = renderInfo?.IsImage == true,
                IsVideo = renderInfo?.IsVideo == true,
                IsSticker = renderInfo?.IsSticker == true,
                IsAudio = renderInfo?.IsAudio == true,
                IsVoice = renderInfo?.IsVoice == true,
                IsDocument = renderInfo?.IsDocument == true,
                IsContact = renderInfo?.IsContact == true,
                Kind = ResolveKind(renderInfo),
                Caption = renderInfo?.Caption ?? string.Empty,
                IsForwarded = isForwarded,
                QuotedText = quotedText,
                QuotedKind = quotedKind,
                QuotedSenderName = quotedSenderName,
                QuotedParticipantJid = quotedParticipantJid,
                QuotedMessageId = quotedMessageId,
                MentionedJids = mentionedJids,
                MentionAll = mentionAll
            };
        }

        /// <summary>
        /// Kinds with no media flag on the snapshot; the mapper resolves the media ones from flags.
        /// </summary>
        private static ChatMessageKind ResolveKind(MessageRenderInfo renderInfo)
        {
            if (renderInfo?.IsContact == true)
            {
                return ChatMessageKind.Contact;
            }

            if (renderInfo?.IsLocation == true)
            {
                return ChatMessageKind.Location;
            }

            return ChatMessageKind.Text;
        }
    }
}
