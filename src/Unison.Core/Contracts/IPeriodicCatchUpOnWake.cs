using System.Threading.Tasks;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Spike C: when the TimeTrigger left <c>PeriodicCatchUpPending</c>, ensure the
    /// socket and ask for FULL history. Hosts that do not run the timer no-op.
    /// </summary>
    public interface IPeriodicCatchUpOnWake
    {
        /// <summary>
        /// Subscribes to connection status so a cold start also drains the pending flag.
        /// </summary>
        void Start();

        /// <summary>
        /// If pending, clear the flag, EnsureConnected, and RequestFullHistoryOnDemand.
        /// Safe to call often; no-ops when nothing is pending.
        /// </summary>
        Task TryRunAsync();
    }
}
