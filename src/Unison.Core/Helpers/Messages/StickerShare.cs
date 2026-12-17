// =============================================================================
// StickerShare
//
// A sticker ready to send: the finished WebP file and the facts the wire needs
// next to it. Counterpart of ContactCardShare for the sticker picker.
// =============================================================================
using System;

namespace Unison.Core.Helpers
{
    /// <summary>A WebP sticker file with its pixel size and animation flag.</summary>
    public sealed class StickerShare
    {
        /// <summary>WhatsApp's sticker canvas edge, in pixels.</summary>
        public const int MaxEdgePixels = 512;

        public StickerShare(byte[] bytes, int width, int height, bool isAnimated)
        {
            Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
            Width = width;
            Height = height;
            IsAnimated = isAnimated;
        }

        /// <summary>The WebP file, exactly as it goes on the wire.</summary>
        public byte[] Bytes { get; }

        public int Width { get; }

        public int Height { get; }

        public bool IsAnimated { get; }

        /// <summary>Bytes present and a positive size — the minimum to build a StickerMessage.</summary>
        public bool IsValid => Bytes.Length > 0 && Width > 0 && Height > 0;

        /// <summary>
        /// Size after fitting inside <see cref="MaxEdgePixels"/> square, keeping the aspect
        /// ratio. Never enlarges. Each edge is at least 1.
        /// </summary>
        public static void FitWithin(int width, int height, out int fittedWidth, out int fittedHeight)
        {
            if (width <= 0 || height <= 0)
            {
                fittedWidth = 0;
                fittedHeight = 0;
                return;
            }

            int longest = Math.Max(width, height);
            if (longest <= MaxEdgePixels)
            {
                fittedWidth = width;
                fittedHeight = height;
                return;
            }

            double scale = MaxEdgePixels / (double)longest;
            fittedWidth = Math.Max(1, (int)Math.Round(width * scale));
            fittedHeight = Math.Max(1, (int)Math.Round(height * scale));
        }
    }
}
