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

        public DateTime DialDeadlineUtc { get; set; }

        public string LastCallTag { get; set; }

        public string LastCallDecision { get; set; }
    }
}
