namespace Unison.Core.Models
{
    /// <summary>
    /// The 32-byte <c>messageSecret</c> an original message carried. Later secret-encrypted
    /// envelopes about that message (edits) can only be decrypted with it.
    /// </summary>
    public sealed class HistoryMessageSecret
    {
        public string MessageId { get; set; }

        public byte[] Secret { get; set; }
    }
}
