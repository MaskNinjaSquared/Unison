// =============================================================================
// WebPHeader
//
// Reads the pixel size and the animation flag from a WebP container without a
// codec. A sticker pick needs only those three facts, and the native libwebp
// build on the device may be decode-only (or absent), so the answer must not
// depend on it.
//
// Layout (RIFF): "RIFF" size "WEBP" then the first chunk, which is one of
//   "VP8X" extended: flags byte (bit 1 = animation), 24-bit canvas w-1 / h-1
//   "VP8 "  lossy:    frame tag, start code 9D 01 2A, 14-bit w / h
//   "VP8L"  lossless: 0x2F signature, 14-bit w-1 / h-1
// =============================================================================
namespace Unison.Core.Helpers
{
    /// <summary>Width, height and animation flag of a WebP file.</summary>
    public static class WebPHeader
    {
        private const int ChunkOffset = 12;
        private const int PayloadOffset = 20;
        private const byte VP8XAnimationFlag = 0x02;
        private const byte VP8LSignature = 0x2F;

        /// <summary>
        /// True when <paramref name="bytes"/> is a WebP whose first chunk could be read.
        /// Dimensions are positive on success.
        /// </summary>
        public static bool TryRead(byte[] bytes, out int width, out int height, out bool animated)
        {
            width = 0;
            height = 0;
            animated = false;

            if (bytes == null || bytes.Length < PayloadOffset || !HasRiffWebPSignature(bytes))
            {
                return false;
            }

            string fourCc = FourCc(bytes, ChunkOffset);
            switch (fourCc)
            {
                case "VP8X":
                    return TryReadExtended(bytes, out width, out height, out animated);
                case "VP8 ":
                    return TryReadLossy(bytes, out width, out height);
                case "VP8L":
                    return TryReadLossless(bytes, out width, out height);
                default:
                    return false;
            }
        }

        private static bool TryReadExtended(byte[] bytes, out int width, out int height, out bool animated)
        {
            width = 0;
            height = 0;
            animated = false;
            if (bytes.Length < PayloadOffset + 10)
            {
                return false;
            }

            animated = (bytes[PayloadOffset] & VP8XAnimationFlag) != 0;
            width = 1 + Read24(bytes, PayloadOffset + 4);
            height = 1 + Read24(bytes, PayloadOffset + 7);
            return true;
        }

        private static bool TryReadLossy(byte[] bytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (bytes.Length < PayloadOffset + 10)
            {
                return false;
            }

            bool startCode = bytes[PayloadOffset + 3] == 0x9D
                && bytes[PayloadOffset + 4] == 0x01
                && bytes[PayloadOffset + 5] == 0x2A;
            if (!startCode)
            {
                return false;
            }

            width = (bytes[PayloadOffset + 6] | (bytes[PayloadOffset + 7] << 8)) & 0x3FFF;
            height = (bytes[PayloadOffset + 8] | (bytes[PayloadOffset + 9] << 8)) & 0x3FFF;
            return width > 0 && height > 0;
        }

        private static bool TryReadLossless(byte[] bytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (bytes.Length < PayloadOffset + 5 || bytes[PayloadOffset] != VP8LSignature)
            {
                return false;
            }

            uint bits = (uint)bytes[PayloadOffset + 1]
                | ((uint)bytes[PayloadOffset + 2] << 8)
                | ((uint)bytes[PayloadOffset + 3] << 16)
                | ((uint)bytes[PayloadOffset + 4] << 24);
            width = (int)(bits & 0x3FFF) + 1;
            height = (int)((bits >> 14) & 0x3FFF) + 1;
            return true;
        }

        private static bool HasRiffWebPSignature(byte[] bytes)
        {
            return bytes[0] == (byte)'R'
                && bytes[1] == (byte)'I'
                && bytes[2] == (byte)'F'
                && bytes[3] == (byte)'F'
                && bytes[8] == (byte)'W'
                && bytes[9] == (byte)'E'
                && bytes[10] == (byte)'B'
                && bytes[11] == (byte)'P';
        }

        private static string FourCc(byte[] bytes, int offset)
        {
            return new string(new[]
            {
                (char)bytes[offset],
                (char)bytes[offset + 1],
                (char)bytes[offset + 2],
                (char)bytes[offset + 3]
            });
        }

        private static int Read24(byte[] bytes, int offset)
        {
            return bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
        }
    }
}
