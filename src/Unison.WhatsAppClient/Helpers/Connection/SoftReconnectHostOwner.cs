// =============================================================================
// SoftReconnectHostOwner
//
// IConnectionSoftReconnectHost: the two scheduling entry points. The reconnect
// loop itself stays on SoftReconnectCoordinator / the host.
// =============================================================================
using System;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Connection;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class SoftReconnectHostOwner : IConnectionSoftReconnectHost
    {
        private readonly SoftReconnectCoordinator _softReconnect;
        private readonly HistoryCatchUpHost _historyCatchUp;

        public SoftReconnectHostOwner(SoftReconnectCoordinator softReconnect, HistoryCatchUpHost historyCatchUp)
        {
            _softReconnect = softReconnect ?? throw new ArgumentNullException(nameof(softReconnect));
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
        }

        public void ScheduleSoftReconnect(string reason) => _softReconnect.Schedule(reason);

        /// <summary>
        /// Soft-reconnect to pull another offline catch-up lot while the history banner stays up.
        /// Distinct from the long-cooldown freshness failure fallback.
        /// </summary>
        public void ScheduleCatchUpContinueReconnect(string reason) =>
            _historyCatchUp.ReconnectFallback.ScheduleCatchUpContinue(reason);
    }
}
