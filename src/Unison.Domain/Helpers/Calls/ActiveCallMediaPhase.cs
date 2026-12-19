// =============================================================================
// ActiveCallMediaPhase
//
// When the call screen counts the call as connected. A peer accept (outbound)
// or our answer (inbound) only reaches Connecting; the call turns Active — and
// the clock starts — when the first inbound RTP authenticates, matching
// meowcaller's onAccept → Connecting and first_rtp_in → Active.
// =============================================================================
using System;
using Unison.Core.Models;

namespace Unison.Core.Helpers.Calls
{
    public static class ActiveCallMediaPhase
    {
        /// <summary>Outbound accept: Connecting, or Active if peer audio already flows.</summary>
        public static ActiveCallSnapshot OnPeerAccepted(ActiveCallSnapshot call, bool mediaReady, DateTime nowUtc) =>
            AfterSignaledConnect(call, mediaReady, nowUtc);

        /// <summary>
        /// Inbound Answer: Connecting, or Active when first RTP already arrived while Ringing
        /// (caller media starts before we tap — live dump stuck on Connecting otherwise).
        /// </summary>
        public static ActiveCallSnapshot OnLocalAnswered(ActiveCallSnapshot call, bool mediaReady, DateTime nowUtc) =>
            AfterSignaledConnect(call, mediaReady, nowUtc);

        private static ActiveCallSnapshot AfterSignaledConnect(
            ActiveCallSnapshot call,
            bool mediaReady,
            DateTime nowUtc)
        {
            if (call == null)
            {
                return null;
            }

            return mediaReady
                ? call.With(phase: ActiveCallPhase.Active, connectedAtUtc: nowUtc)
                : call.With(phase: ActiveCallPhase.Connecting);
        }

        /// <summary>
        /// First inbound RTP: Connecting → Active. Same instance otherwise — Dialing must
        /// stay put so the later accept still runs the Connect path.
        /// </summary>
        public static ActiveCallSnapshot OnMediaReady(ActiveCallSnapshot call, string callId, DateTime nowUtc)
        {
            if (call == null ||
                call.Phase != ActiveCallPhase.Connecting ||
                string.IsNullOrWhiteSpace(callId) ||
                !string.Equals(call.CallId, callId.Trim(), StringComparison.Ordinal))
            {
                return call;
            }

            return call.With(phase: ActiveCallPhase.Active, connectedAtUtc: nowUtc);
        }
    }
}
