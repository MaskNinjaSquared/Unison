// =============================================================================
// CallRuntimeDiagnostics
//
// Compact active-call fields for the health snapshot (no key material).
// =============================================================================
using System;

namespace Unison.Core.Models
{
    public sealed class CallRuntimeDiagnostics
    {
        public string CallId { get; set; }

        public string Phase { get; set; }

        public bool IsInbound { get; set; }

        public bool HasCallKey { get; set; }

        public bool HasRelayKey { get; set; }

        public int RelayEndpointCount { get; set; }

        public bool MediaLoop { get; set; }

        /// <summary>True after first inbound RTP decoded (meowcaller media ready).</summary>
        public bool MediaReady { get; set; }

        public int UnprotectFailCount { get; set; }

        public int DecodedAudioFrames { get; set; }

        /// <summary>Outbound RTP packets protected and sent (meowcaller first_rtp_sent).</summary>
        public long PacketsSent { get; set; }

        /// <summary>Peer LID used for E2E recv (FormatE2E shape).</summary>
        public string PeerMediaLid { get; set; }

        public DateTime DialDeadlineUtc { get; set; }

        public string LastCallTag { get; set; }

        public string LastCallDecision { get; set; }

        /// <summary>Local mic muted (chrome + send-loop flag).</summary>
        public bool IsMuted { get; set; }
    }
}
