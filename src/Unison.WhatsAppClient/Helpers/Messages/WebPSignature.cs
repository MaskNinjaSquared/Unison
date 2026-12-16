using System;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>Recognises a WebP attachment by MIME or by its container bytes.</summary>
    public static class WebPSignature
    {
        public static bool IsWebPMime(string mimeType)
        {
            return !string.IsNullOrWhiteSpace(mimeType)
                && mimeType.IndexOf("webp", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>RIFF....WEBP container signature.</summary>
        public static bool IsWebPPayload(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 12)
            {
                return false;
            }

            return bytes[0] == (byte)'R'
                && bytes[1] == (byte)'I'
                && bytes[2] == (byte)'F'
                && bytes[3] == (byte)'F'
                && bytes[8] == (byte)'W'
                && bytes[9] == (byte)'E'
                && bytes[10] == (byte)'B'
                && bytes[11] == (byte)'P';
        }
    }
}
