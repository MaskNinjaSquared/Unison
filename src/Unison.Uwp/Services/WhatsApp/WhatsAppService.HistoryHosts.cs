using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.Services.WhatsApp
{
    public partial class WhatsAppService
    {
        private bool IsHistoryCatchUpActive() => _historyCatchUp.IsHistoryCatchUpActive;

        void IConnectionSoftReconnectHost.ScheduleSoftReconnect(string reason) =>
            _softReconnect.Schedule(reason);

        /// <summary>
        /// Soft-reconnect to pull another offline catch-up lot while the history banner stays up.
        /// Distinct from the long-cooldown freshness failure fallback.
        /// </summary>
        void IConnectionSoftReconnectHost.ScheduleCatchUpContinueReconnect(string reason) =>
            _historyCatchUp.ReconnectFallback.ScheduleCatchUpContinue(reason);
    }
}
