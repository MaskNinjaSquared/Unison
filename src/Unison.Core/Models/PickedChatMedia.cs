namespace Unison.Core.Models
{
    /// <summary>
    /// Platform-agnostic result of picking a chat attachment (image, audio, video or document).
    /// </summary>
    public sealed class PickedChatMedia
    {
        public byte[] Bytes { get; set; }
        public string MimeType { get; set; }
        public string FileName { get; set; }
        public bool IsImage { get; set; }
        public bool IsAudio { get; set; }
        public bool IsDocument { get; set; }
        public bool IsVideo { get; set; }

        /// <summary>Size of the file on disk; set even when <see cref="Bytes"/> was not read.</summary>
        public long SizeBytes { get; set; }

        /// <summary>Video only: rounded duration.</summary>
        public int DurationSeconds { get; set; }

        /// <summary>Video only: display size (rotation already applied).</summary>
        public int Width { get; set; }

        public int Height { get; set; }

        /// <summary>Video only: small JPEG poster, or null when the platform had none.</summary>
        public byte[] Thumbnail { get; set; }
    }
}
