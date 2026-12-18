// =============================================================================
// PeriodicCatchUpDecision
//
// Pure gates for the Spike C TimeTrigger tick.
// C1: MarkPending for foreground EnsureConnected + FULL → SQLite.
// C2: SkipKeepAliveAlive (in-process already updating); StartSilentConnect when
//     process is dead/fully suspended (BG login behind arch exception; until then
//     maps to MarkPending). DrainBrokerSocket when AllSockets still holds a socket.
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
        /// <summary>LocationKeepAlive (or equivalent) holds the process + socket — early return.</summary>
        SkipKeepAliveAlive = 3,
        /// <summary>Broker socket still in AllSockets — drain / leave to activity; do not second-login.</summary>
        DrainBrokerSocket = 4,
        /// <summary>Process dead or fully suspended — start silent MD connect (or MarkPending until wired).</summary>
        StartSilentConnect = 5,
        MarkPending = 6
    }

    /// <summary>
    /// Timer gates only. Never open a second WhatsApp session while keep-alive or the
    /// broker already owns the live socket.
    /// </summary>
#if NETSTANDARD
    public
#else
    internal
#endif
    static class PeriodicCatchUpDecision
    {
        /// <summary>
        /// Owners that mean the out-of-process broker still holds the live socket.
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

        /// <param name="hasRegisteredSession">Linked auth present.</param>
        /// <param name="brokerOwnsSocket">Ownership owner is background/broker.</param>
        /// <param name="keepAliveProcessAlive">
        /// LocationKeepAlive (or hold-in-process) enabled and <see cref="ForegroundAliveHeartbeat"/> fresh.
        /// </param>
        /// <param name="brokerSocketStillRegistered">Managed socket id still in AllSockets.</param>
        /// <param name="alreadyPending">PeriodicCatchUpPending already set.</param>
        public static PeriodicCatchUpTickAction Decide(
            bool hasRegisteredSession,
            bool brokerOwnsSocket,
            bool keepAliveProcessAlive,
            bool brokerSocketStillRegistered,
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

            // In-process socket (keep-alive early-return path) — already updating.
            if (keepAliveProcessAlive)
            {
                return PeriodicCatchUpTickAction.SkipKeepAliveAlive;
            }

            if (brokerSocketStillRegistered)
            {
                return PeriodicCatchUpTickAction.DrainBrokerSocket;
            }

            if (alreadyPending)
            {
                return PeriodicCatchUpTickAction.SkipAlreadyPending;
            }

            return PeriodicCatchUpTickAction.StartSilentConnect;
        }
    }
}
