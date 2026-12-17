using System;
using Unison.Voip.Engine.Media;
using Unison.Voip.Engine.Rtp;
using Xunit;

namespace Unison.Core.Tests.Voip.Media
{
    public sealed class VideoSenderTests
    {
        [Fact]
        public void PackAccessUnitForRtp_drops_aud_and_joins_nalus()
        {
            byte[] au =
            {
                0x00, 0x00, 0x00, 0x01, 0x09, 0x10, // AUD
                0x00, 0x00, 0x00, 0x01, 0x67, 0x42,
                0x00, 0x00, 0x00, 0x01, 0x65, 0x88
            };

            byte[] packed = VideoSender.PackAccessUnitForRtp(au);
            Assert.NotNull(packed);
            Assert.Equal(0x67, packed[0]);
            Assert.Contains((byte)0x65, packed);
        }

        [Fact]
        public void VideoRtpDurationSamples_fallback_and_30fps()
        {
            Assert.Equal(VideoSender.DefaultRtpStepSamples, VideoSender.VideoRtpDurationSamples(TimeSpan.Zero));
            Assert.Equal(
                VideoSender.DefaultRtpStepSamples,
                VideoSender.VideoRtpDurationSamples(TimeSpan.FromMilliseconds(1000.0 / 30.0)));
        }

        [Fact]
        public void AccessUnitHasIdr_detects_type5()
        {
            byte[] au = { 0x00, 0x00, 0x00, 0x01, 0x65, 0x01 };
            Assert.True(H264Codec.AccessUnitHasIdr(au));
        }
    }
}
