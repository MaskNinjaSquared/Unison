// =============================================================================
// CallDirectionMap
//
// Chrome kind + who initiated → Recents stripe category.
// =============================================================================
using Unison.Core.Models;

namespace Unison.Core.Helpers.Calls
{
    public static class CallDirectionMap
    {
        public static CallDirection FromChrome(CallEventChromeKind kind, bool callerIsSelf)
        {
            return FromChrome(kind, callerIsSelf, localIsInbound: null);
        }

        /// <param name="localIsInbound">
        /// When set, this device's call-screen origin wins over wire <c>from=</c>
        /// (peer Accept on an outbound dial otherwise looks Incoming).
        /// </param>
        public static CallDirection FromChrome(
            CallEventChromeKind kind,
            bool callerIsSelf,
            bool? localIsInbound)
        {
            if (kind == CallEventChromeKind.Missed)
            {
                return CallDirection.Missed;
            }

            // AnsweredElsewhere is still an inbound outcome for the Recents stripe.
            if (kind == CallEventChromeKind.AnsweredElsewhere)
            {
                return CallDirection.Incoming;
            }

            if (localIsInbound.HasValue)
            {
                return localIsInbound.Value ? CallDirection.Incoming : CallDirection.Outgoing;
            }

            return callerIsSelf ? CallDirection.Outgoing : CallDirection.Incoming;
        }
    }
}
