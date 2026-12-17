using System.Collections.Generic;

namespace Unison.Core.Models
{
    /// <summary>An image Status ready to publish: bytes, optional caption and resolved recipients.</summary>
    public sealed class StatusMediaPost
    {
        /// <summary>Picture bytes (JPEG on the wire).</summary>
        public byte[] ImageBytes { get; set; }

        public string MimeType { get; set; }

        public string Caption { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        /// <summary>Contacts that receive the Status. The account itself is added by the façade.</summary>
        public IReadOnlyList<string> RecipientJids { get; set; }
    }
}
