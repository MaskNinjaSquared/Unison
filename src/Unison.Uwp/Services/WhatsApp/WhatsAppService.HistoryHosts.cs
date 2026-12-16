using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.Services.WhatsApp
{
    public partial class WhatsAppService : IHistoryCatchUpHostPort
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

        // --- IHistoryCatchUpHostPort -----------------------------------------

        void IHistoryCatchUpHostPort.StopConnectionHealthMonitor(string reason) =>
            StopConnectionHealthMonitor(reason);

        void IHistoryCatchUpHostPort.PublishConnectionStatus(string status) =>
            PublishConnectionUpdateDispatch.Run(this, status);

        void IHistoryCatchUpHostPort.TrySchedulePostMessageEnrichment(string reason) =>
            _postSyncIo.TrySchedulePostMessageEnrichment(reason);

        Task<bool> IHistoryCatchUpHostPort.WaitForStartupQuietAsync(
            TimeSpan budget,
            string reason,
            CancellationToken token) =>
            _quietWaits.WaitForQuietAsync(budget, reason, token);

        void IHistoryCatchUpHostPort.EnableScheduledPersist(string reason) =>
            EnableScheduledPersist(reason);
    }
}
