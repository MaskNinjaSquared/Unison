// =============================================================================
// PeriodicCatchUpDecision
//
// Pure gates for the Spike C TimeTrigger tick: mark a LocalSettings pending flag
// when the broker is not holding the socket, so the foreground can EnsureConnected
// + FULL history on the next wake. No WA login in the Background winmd (C2 later).
// Linked into Unison.Background (no Domain project reference from the winmd).
// =============================================================================
using System;

namespace Unison.Core.Helpers.Background
{
    /// <summary>What the periodic catch-up TimeTrigger should do on one tick.</summary>
#if NETSTANDARD
    public
#else
    internal
#endif
    enum PeriodicCatchUpTickAction
    {
        SkipNoSession = 0,
        SkipBrokerOwnsSocket = 1,
        SkipAlreadyPending = 2,
        MarkPending = 3
    }

    /// <summary>
    /// Timer UX/wakeup only — never opens a second WhatsApp session from Background.
    /// Kill-switch: when the broker already owns the socket, do nothing (dual-session risk).
    /// </summary>
#if NETSTANDARD
    public
#else
    internal
#endif
    static class PeriodicCatchUpDecision
    {
        /// <summary>
        /// Owners that mean the out-of-process broker (or its closed-but-still-tagged
        /// handoff) still holds the live socket — TimeTrigger must not invent a second login.
        /// </summary>
        public static bool IsBrokerOwner(string owner)
        {
            if (string.IsNullOrWhiteSpace(owner))
            {
                return false;
            }

            return string.Equals(owner, "background", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "broker", StringComparison.OrdinalIgnoreCase);
        }

        public static PeriodicCatchUpTickAction Decide(
            bool hasRegisteredSession,
            bool brokerOwnsSocket,
            bool alreadyPending)
        {
            if (!hasRegisteredSession)
            {
                return PeriodicCatchUpTickAction.SkipNoSession;
            }

            if (brokerOwnsSocket)
            {
                return PeriodicCatchUpTickAction.SkipBrokerOwnsSocket;
            }

            if (alreadyPending)
            {
                return PeriodicCatchUpTickAction.SkipAlreadyPending;
            }

            return PeriodicCatchUpTickAction.MarkPending;
        }
    }
}
