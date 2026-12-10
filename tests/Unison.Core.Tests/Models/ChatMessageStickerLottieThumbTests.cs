using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Models
{
    /// <summary>
    /// Contract for Lottie stickers: a static PNG thumb on ImageUri must hide the error chrome.
    /// </summary>
    public class ChatMessageStickerLottieThumbTests
    {
        [Fact]
        public void A_lottie_sticker_with_png_thumb_does_not_show_error()
        {
            var message = new ChatMessage
            {
                Kind = ChatMessageKind.Sticker,
                ImageUri = "ms-appdata:///local/MediaCache/Images/abc_thumb.png",
                IsStickerFailed = false
            };

            Assert.True(message.HasImage);
            Assert.False(message.ShowStickerError);
            Assert.False(message.ShowStickerLoading);
        }

        [Fact]
        public void A_lottie_sticker_without_thumb_shows_error_when_failed()
        {
            var message = new ChatMessage
            {
                Kind = ChatMessageKind.Sticker,
                IsStickerFailed = true
            };

            Assert.False(message.HasImage);
            Assert.True(message.ShowStickerError);
        }

        [Fact]
        public void A_gif_with_poster_still_needs_download_until_video_uri_arrives()
        {
            var message = new ChatMessage
            {
                Kind = ChatMessageKind.Gif,
                VideoPosterUri = "ms-appdata:///local/MediaCache/Images/gif_thumb.jpg"
            };

            Assert.True(message.HasVideoPoster);
            Assert.True(message.NeedsVideoDownload);
            Assert.False(message.HasLocalVideo);
        }
    }
}
