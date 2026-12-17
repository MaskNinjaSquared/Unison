// =============================================================================
// PendingOutgoingText
//
// One from-me text still waiting on the wire. Listed from SQLite for the
// reconnect drain when the in-memory timeline does not hold the bubble yet.
// =============================================================================
using System;

namespace Unison.Core.Models
{
    public sealed class PendingOutgoingText
    {
        public string ChatJid { get; set; }

        public string MessageId { get; set; }

        public string Body { get; set; }

        public DateTime TimestampUtc { get; set; }

        public string MentionedJidsCsv { get; set; }

        public string QuotedMessageId { get; set; }

        public string QuotedParticipantJid { get; set; }

        public string QuotedBody { get; set; }

        public bool IsForwarded { get; set; }
    }
}
