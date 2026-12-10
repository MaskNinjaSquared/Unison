using Proto;
using Unison.Core.Helpers;
using Xunit;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Core.Tests.Helpers
{
    public class IncomingMediaHydrationTests
    {
        [Fact]
        public void A_sticker_and_an_image_are_both_planned()
        {
            var info = new MessageRenderInfo
            {
                IsSticker = true,
                StickerMessage = new Message.Types.StickerMessage { Mimetype = "image/webp" },
                IsImage = true,
                ImageMessage = new Message.Types.ImageMessage { Mimetype = "image/jpeg" }
            };

            IncomingMediaHydrationPlan plan = IncomingMediaHydrationPlan.From(info);

            Assert.True(plan.HasSticker);
            Assert.True(plan.HasImage);
            Assert.Same(info.StickerMessage, plan.Sticker);
            Assert.Same(info.ImageMessage, plan.Image);
        }

        [Fact]
        public void A_flag_without_the_sub_message_is_not_planned()
        {
            var info = new MessageRenderInfo { IsImage = true, ImageMessage = null };

            IncomingMediaHydrationPlan plan = IncomingMediaHydrationPlan.From(info);

            Assert.False(plan.HasImage);
            Assert.False(plan.HasAny);
        }

        [Fact]
        public void A_null_render_plans_nothing()
        {
            Assert.False(IncomingMediaHydrationPlan.From(null).HasAny);
        }

        [Fact]
        public void A_gif_video_is_planned_for_poster_hydrate()
        {
            var video = new Message.Types.VideoMessage
            {
                GifPlayback = true,
                Mimetype = "video/mp4",
                JpegThumbnail = Google.Protobuf.ByteString.CopyFrom(0xff, 0xd8, 0xff)
            };
            var info = new MessageRenderInfo
            {
                IsGif = true,
                VideoMessage = video
            };

            IncomingMediaHydrationPlan plan = IncomingMediaHydrationPlan.From(info);

            Assert.True(plan.HasVideo);
            Assert.True(plan.HasAny);
            Assert.Same(video, plan.Video);
            Assert.False(plan.HasImage);
            Assert.False(plan.HasSticker);
        }

        [Fact]
        public void A_plain_video_is_planned_for_poster_hydrate()
        {
            var info = new MessageRenderInfo
            {
                IsVideo = true,
                VideoMessage = new Message.Types.VideoMessage { Mimetype = "video/mp4" }
            };

            Assert.True(IncomingMediaHydrationPlan.From(info).HasVideo);
        }
    }
}
