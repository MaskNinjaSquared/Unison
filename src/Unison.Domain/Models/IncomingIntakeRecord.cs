using System;

namespace Unison.Core.Models
{
    /// <summary>
    /// A decrypted message as it entered the incoming pump, kept until the pump has handed it
    /// on. <see cref="MessageBytes"/> is the serialized protobuf message.
    /// </summary>
    public sealed class IncomingIntakeRecord
    {
        /// <summary>Process that wrote the record; set by the journal.</summary>
        public string Session { get; set; }

        /// <summary>Order within <see cref="Session"/>; set by the journal.</summary>
        public long Sequence { get; set; }

        public string MessageId { get; set; }
        public string FromJid { get; set; }
        public string RecipientJid { get; set; }
        public string PeerRecipientPn { get; set; }
        public string PeerRecipientLid { get; set; }
        public string SenderLid { get; set; }
        public string ParticipantJid { get; set; }
        public string ParticipantAltJid { get; set; }
        public string VerifiedName { get; set; }
        public string PushName { get; set; }
        public DateTime Timestamp { get; set; }
        public bool IsOffline { get; set; }
        public bool IsFromMe { get; set; }
        public byte[] MessageBytes { get; set; }
    }
}
