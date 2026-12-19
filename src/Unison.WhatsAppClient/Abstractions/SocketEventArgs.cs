// =============================================================================
// SocketEventArgs
//
// The shapes SocketBridge's legacy events raise. Not protocol types - Unison.Socket has its
// own, richer ones - but the host still speaks in these.
// =============================================================================
using System;

namespace Unison.WhatsAppClient.Abstractions
{
    public class DecryptedMessageEventArgs : EventArgs
    {
        public string FromJid { get; set; }
        public string Participant { get; set; }  // Actual sender JID in group messages
        public string ParticipantAlt { get; set; } // PN/LID alternate supplied by modern WA envelopes
        public string AddressingMode { get; set; }
        public string MessageId { get; set; }
        public Proto.Message Message { get; set; }
        public DateTime Timestamp { get; set; }
        public bool IsFromMe { get; set; }
        public string PushName { get; set; }
        public string VerifiedName { get; set; }
        public string SenderLid { get; set; }
        public string PeerRecipientPn { get; set; }
        public string PeerRecipientLid { get; set; }
        public string RecipientJid { get; set; }
        public bool IsOffline { get; set; }
    }

    public class MissingMessageEventArgs : EventArgs
    {
        public string ChatJid { get; set; }
        public string Participant { get; set; }
        public string MessageId { get; set; }
        public bool IsFromMe { get; set; }
        public DateTime Timestamp { get; set; }
        public string Reason { get; set; }
    }

    public sealed class OutgoingMessageStatusEventArgs : EventArgs
    {
        public string MessageId { get; set; }
        public string Status { get; set; }
        public string Error { get; set; }
    }

    public sealed class DirtyNotificationEventArgs : EventArgs
    {
        public string Type { get; set; }
        public string Timestamp { get; set; }
    }
}
