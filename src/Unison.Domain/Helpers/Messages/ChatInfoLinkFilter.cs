// =============================================================================
// ChatInfoLinkFilter
//
// Chat-info "Links" pivot: a row qualifies when its body/caption contains a URL
// that MessageLinkParser would turn into a hyperlink.
// =============================================================================
using Unison.Core.Models;

namespace Unison.Core.Helpers
{
    public static class ChatInfoLinkFilter
    {
        public static bool ContainsLink(ChatMessage message)
        {
            if (message == null)
            {
                return false;
            }

            return TextHasLink(message.Content) || TextHasLink(message.Caption);
        }

        public static bool TextHasLink(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var segments = MessageLinkParser.Parse(text);
            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].IsLink)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
