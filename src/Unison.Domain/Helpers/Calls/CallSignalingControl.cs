// =============================================================================
// CallSignalingControl
//
// Call action tags that only feed the call engine (deferred accept, relay
// election, transport) — never chat chrome, CallLog or toasts.
// =============================================================================
using System;

namespace Unison.Core.Helpers.Calls
{
    public static class CallSignalingControl
    {
        public static bool IsControlTag(string actionTag)
        {
            // preaccept is Ringing in CallStatusReader and was dropped by chrome map —
            // keep it as control so outbound dialing still sees the peer start ringing.
            // "relay" = offer-ack allocation (meowcaller onCallAck); not a chrome status.
            return string.Equals(actionTag, "mute_v2", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(actionTag, "relaylatency", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(actionTag, "transport", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(actionTag, "preaccept", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(actionTag, "relay", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(actionTag, "video", StringComparison.OrdinalIgnoreCase);
        }
    }
}
