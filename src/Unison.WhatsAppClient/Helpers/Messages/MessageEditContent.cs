// =============================================================================
// MessageEditContent
//
// Applies a sender's edit to an existing timeline bubble: replaces the text
// body (or the media caption and its preview tag) and marks it edited.
// =============================================================================
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Helpers
{
    public static class MessageEditContent
    {
        /// <summary>Returns false when the bubble cannot take an edit (revoked, or a kind with no text).</summary>
        public static bool Apply(ChatMessage target, string text)
        {
            if (target == null || target.IsRevoked || text == null)
            {
                return false;
            }

            switch (target.Kind)
            {
                case ChatMessageKind.Text:
                    target.Content = text;
                    break;
                case ChatMessageKind.Image:
                    target.Caption = text;
                    target.Content = MediaPreviewTag.ForImage(text);
                    break;
                case ChatMessageKind.Video:
                    target.Caption = text;
                    target.Content = MediaPreviewTag.ForVideo(text);
                    break;
                case ChatMessageKind.Gif:
                    target.Caption = text;
                    target.Content = MediaPreviewTag.WithCaption(MediaPreviewTag.Gif, text);
                    break;
                case ChatMessageKind.Document:
                    target.Caption = text;
                    target.Content = MediaPreviewTag.ForDocument(
                        string.IsNullOrWhiteSpace(text) ? target.DocumentFileName : text);
                    break;
                default:
                    return false;
            }

            target.IsEdited = true;
            return true;
        }
    }
}
