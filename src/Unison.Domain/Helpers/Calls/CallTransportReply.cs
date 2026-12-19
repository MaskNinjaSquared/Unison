// =============================================================================
// CallTransportReply
//
// WACRG SIG-05: peer ICE candidate transport-message-type="3" → callee replies
// with keepalive/reply type "9" (net omits protocol). Other types are ignored.
// =============================================================================
using System;

namespace Unison.Core.Helpers.Calls
{
    public static class CallTransportReply
    {
        public const string PeerIceCandidate = "3";
        public const string KeepaliveOrReply = "9";

        /// <summary>True when an inbound transport should get a type-9 reply.</summary>
        public static bool ShouldReplyType9(string transportMessageType) =>
            string.Equals(transportMessageType, PeerIceCandidate, StringComparison.Ordinal);
    }
}
