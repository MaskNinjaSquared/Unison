using Unison.Core.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class WebPHeaderTests
    {
        [Fact]
        public void Extended_header_reports_canvas_size_and_animation_flag()
        {
            byte[] webp = Riff("VP8X", payload: 10, fill: p =>
            {
                p[0] = 0x02; // animation
                Write24(p, 4, 511);  // width - 1
                Write24(p, 7, 255);  // height - 1
            });

            Assert.True(WebPHeader.TryRead(webp, out int width, out int height, out bool animated));
            Assert.Equal(512, width);
            Assert.Equal(256, height);
            Assert.True(animated);
        }

        [Fact]
        public void Extended_header_without_the_animation_bit_is_static()
        {
            byte[] webp = Riff("VP8X", payload: 10, fill: p =>
            {
                p[0] = 0x10; // alpha only
                Write24(p, 4, 99);
                Write24(p, 7, 49);
            });

            Assert.True(WebPHeader.TryRead(webp, out int width, out int height, out bool animated));
            Assert.Equal(100, width);
            Assert.Equal(50, height);
            Assert.False(animated);
        }

        [Fact]
        public void Lossy_header_reads_the_14_bit_frame_size()
        {
            byte[] webp = Riff("VP8 ", payload: 10, fill: p =>
            {
                p[3] = 0x9D;
                p[4] = 0x01;
                p[5] = 0x2A;
                p[6] = 0x00;
                p[7] = 0x02; // 512
                p[8] = 0x00;
                p[9] = 0x01; // 256
            });

            Assert.True(WebPHeader.TryRead(webp, out int width, out int height, out bool animated));
            Assert.Equal(512, width);
            Assert.Equal(256, height);
            Assert.False(animated);
        }

        [Fact]
        public void Lossy_header_ignores_the_scale_bits_above_the_14_bit_size()
        {
            byte[] webp = Riff("VP8 ", payload: 10, fill: p =>
            {
                p[3] = 0x9D;
                p[4] = 0x01;
                p[5] = 0x2A;
                p[6] = 0x40;
                p[7] = 0xC0; // scale bits set, width = 64
                p[8] = 0x20;
                p[9] = 0x40; // scale bits set, height = 32
            });

            Assert.True(WebPHeader.TryRead(webp, out int width, out int height, out _));
            Assert.Equal(64, width);
            Assert.Equal(32, height);
        }

        [Fact]
        public void Lossy_header_without_the_start_code_is_rejected()
        {
            byte[] webp = Riff("VP8 ", payload: 10, fill: p => p[6] = 1);

            Assert.False(WebPHeader.TryRead(webp, out _, out _, out _));
        }

        [Fact]
        public void Lossless_header_reads_the_packed_size()
        {
            byte[] webp = Riff("VP8L", payload: 5, fill: p =>
            {
                p[0] = 0x2F;
                uint bits = (uint)(512 - 1) | ((uint)(128 - 1) << 14);
                p[1] = (byte)bits;
                p[2] = (byte)(bits >> 8);
                p[3] = (byte)(bits >> 16);
                p[4] = (byte)(bits >> 24);
            });

            Assert.True(WebPHeader.TryRead(webp, out int width, out int height, out bool animated));
            Assert.Equal(512, width);
            Assert.Equal(128, height);
            Assert.False(animated);
        }

        [Fact]
        public void Not_a_webp_or_a_truncated_one_is_rejected()
        {
            Assert.False(WebPHeader.TryRead(null, out _, out _, out _));
            Assert.False(WebPHeader.TryRead(new byte[4], out _, out _, out _));
            Assert.False(WebPHeader.TryRead(new byte[40], out _, out _, out _));

            byte[] truncated = Riff("VP8X", payload: 10, fill: p => { });
            System.Array.Resize(ref truncated, 24);
            Assert.False(WebPHeader.TryRead(truncated, out _, out _, out _));
        }

        [Fact]
        public void Unknown_first_chunk_is_rejected()
        {
            byte[] webp = Riff("JUNK", payload: 10, fill: p => { });

            Assert.False(WebPHeader.TryRead(webp, out _, out _, out _));
        }

        private static byte[] Riff(string fourCc, int payload, System.Action<byte[]> fill)
        {
            byte[] data = new byte[20 + payload];
            Put(data, 0, "RIFF");
            Put(data, 8, "WEBP");
            Put(data, 12, fourCc);
            data[16] = (byte)payload;
            byte[] body = new byte[payload];
            fill(body);
            System.Buffer.BlockCopy(body, 0, data, 20, payload);
            return data;
        }

        private static void Put(byte[] data, int offset, string ascii)
        {
            for (int i = 0; i < ascii.Length; i++)
            {
                data[offset + i] = (byte)ascii[i];
            }
        }

        private static void Write24(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
        }
    }

    public sealed class StickerShareTests
    {
        [Theory]
        [InlineData(1024, 512, 512, 256)]
        [InlineData(512, 512, 512, 512)]
        [InlineData(300, 200, 300, 200)]
        [InlineData(4000, 1, 512, 1)]
        [InlineData(1000, 3000, 171, 512)]
        public void FitWithin_keeps_the_aspect_ratio_and_never_enlarges(
            int width, int height, int expectedWidth, int expectedHeight)
        {
            StickerShare.FitWithin(width, height, out int fittedWidth, out int fittedHeight);

            Assert.Equal(expectedWidth, fittedWidth);
            Assert.Equal(expectedHeight, fittedHeight);
        }

        [Fact]
        public void FitWithin_of_an_empty_size_is_empty()
        {
            StickerShare.FitWithin(0, 100, out int width, out int height);

            Assert.Equal(0, width);
            Assert.Equal(0, height);
        }

        [Fact]
        public void A_sticker_without_bytes_or_size_is_not_valid()
        {
            Assert.False(new StickerShare(new byte[0], 512, 512, false).IsValid);
            Assert.False(new StickerShare(new byte[] { 1 }, 0, 512, false).IsValid);
            Assert.True(new StickerShare(new byte[] { 1 }, 512, 512, true).IsValid);
        }
    }
}
