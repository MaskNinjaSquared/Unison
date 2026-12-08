// =============================================================================
// ActiveCallEventPolicy
//
// Which live call statuses open or close the call screen. A fresh offer from
// someone else rings when nothing is up; any later status for the same call id
// ends it. Offers replayed from the offline queue are older than a ring lasts
// and must not pop a screen for a call that is long over.
// =============================================================================
using System;
using Unison.Core.Models;

namespace Unison.Core.Helpers.Calls
{
    public enum ActiveCallEventAction
    {
        Ignore,
        Ring,
        /// <summary>Outbound dialing: peer accepted — move to Connected/media.</summary>
        Connect,
        End
    }

    public static class ActiveCallEventPolicy
    {
        /// <summary>WhatsApp stops ringing well inside a minute.</summary>
        public static readonly TimeSpan RingFreshWindow = TimeSpan.FromSeconds(60);

        public static ActiveCallEventAction Decide(
            CallEventNotifyRequest callEvent,
            bool callerIsSelf,
            ActiveCallSnapshot current,
            DateTime nowUtc,
            bool eventFromIsSelf = false)
        {
            if (callEvent == null || string.IsNullOrWhiteSpace(callEvent.CallId))
            {
                return ActiveCallEventAction.Ignore;
            }

            bool sameCall = current != null &&
                            current.Phase != ActiveCallPhase.Ended &&
                            string.Equals(current.CallId, callEvent.CallId.Trim(), StringComparison.Ordinal);

            // Outbound: peer accept → Connect; reject/terminate/timeout → End.
            // ActionTag wins over Kind — accept must Connect even if chrome Kind is odd.
            if (sameCall &&
                current.Phase == ActiveCallPhase.Dialing &&
                !current.IsInbound)
            {
                if (string.Equals(callEvent.ActionTag, "accept", StringComparison.OrdinalIgnoreCase))
                {
                    return ActiveCallEventAction.Connect;
                }

                // Completed alone is not enough — accept chrome is also Completed.
                // Only end on explicit terminal tags / missed / answered-elsewhere.
                if (callEvent.Kind == CallEventChromeKind.Missed ||
                    callEvent.Kind == CallEventChromeKind.AnsweredElsewhere ||
                    IsOutboundTerminalTag(callEvent.ActionTag))
                {
                    return ActiveCallEventAction.End;
                }

                // Still dialing: ignore chrome Completed / odd tags until accept or hangup.
                return ActiveCallEventAction.Ignore;
            }

            // Another of our companions reject/busy/terminate must not tear down the
            // call we are already Connecting/Active on (live dump: :60 reject busy).
            if (sameCall &&
                eventFromIsSelf &&
                current.Phase != ActiveCallPhase.Ringing &&
                current.Phase != ActiveCallPhase.Dialing)
            {
                return ActiveCallEventAction.Ignore;
            }

            if (callEvent.Kind != CallEventChromeKind.Incoming)
            {
                return sameCall ? ActiveCallEventAction.End : ActiveCallEventAction.Ignore;
            }

            // Video: toast-only on the companion — answer on the primary phone.
            if (callEvent.IsVideo)
            {
                return ActiveCallEventAction.Ignore;
            }

            if (callerIsSelf || (current != null && current.Phase != ActiveCallPhase.Ended))
            {
                return ActiveCallEventAction.Ignore;
            }

            TimeSpan age = nowUtc - callEvent.TimestampUtc;
            return age <= RingFreshWindow
                ? ActiveCallEventAction.Ring
                : ActiveCallEventAction.Ignore;
        }

        private static bool IsOutboundTerminalTag(string actionTag) =>
            string.Equals(actionTag, "terminate", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(actionTag, "reject", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(actionTag, "timeout", StringComparison.OrdinalIgnoreCase);
    }
}
