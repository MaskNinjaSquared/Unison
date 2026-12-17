using System.Collections.Generic;

namespace Unison.Core.Models
{
    /// <summary>
    /// A video Status ready to publish: the file as picked (no trimming or transcoding), its
    /// metadata, an optional JPEG poster and the resolved recipients.
    /// </summary>
    public sealed class StatusVideoPost
    {
        public byte[] VideoBytes { get; set; }

        /// <summary>Container mime (<c>video/mp4</c> when empty).</summary>
        public string MimeType { get; set; }

        public string Caption { get; set; }

        public int Seconds { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        /// <summary>Small JPEG shown before the clip downloads; also the local poster of "My status".</summary>
        public byte[] Thumbnail { get; set; }

        /// <summary>Contacts that receive the Status. The account itself is added by the façade.</summary>
        public IReadOnlyList<string> RecipientJids { get; set; }
    }
}
