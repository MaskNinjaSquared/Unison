// =============================================================================
// HistoryCatchUpHostPortOwner
//
// IHistoryCatchUpHostPort for HistoryCatchUpHost. Quiet waits, enrichment and
// catalogue persist go straight to their owners; stopping the health monitor
// and publishing the connection status stay on the host (delegates).
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class HistoryCatchUpHostPortOwner : IHistoryCatchUpHostPort
    {
        private readonly Action<string> _stopConnectionHealthMonitor;
        private readonly Action<string> _publishConnectionStatus;
        private readonly PostSyncMaintenanceIo _postSyncIo;
        private readonly StartupQuietWaits _quietWaits;
        private readonly ChatCatalogPersistenceHost _catalogPersistence;

        public HistoryCatchUpHostPortOwner(
            Action<string> stopConnectionHealthMonitor,
            Action<string> publishConnectionStatus,
            PostSyncMaintenanceIo postSyncIo,
            StartupQuietWaits quietWaits,
            ChatCatalogPersistenceHost catalogPersistence)
        {
            _stopConnectionHealthMonitor = stopConnectionHealthMonitor
                ?? throw new ArgumentNullException(nameof(stopConnectionHealthMonitor));
            _publishConnectionStatus = publishConnectionStatus
                ?? throw new ArgumentNullException(nameof(publishConnectionStatus));
            _postSyncIo = postSyncIo ?? throw new ArgumentNullException(nameof(postSyncIo));
            _quietWaits = quietWaits ?? throw new ArgumentNullException(nameof(quietWaits));
            _catalogPersistence = catalogPersistence ?? throw new ArgumentNullException(nameof(catalogPersistence));
        }

        public void StopConnectionHealthMonitor(string reason) => _stopConnectionHealthMonitor(reason);

        public void PublishConnectionStatus(string status) => _publishConnectionStatus(status);

        public void TrySchedulePostMessageEnrichment(string reason) =>
            _postSyncIo.TrySchedulePostMessageEnrichment(reason);

        public Task<bool> WaitForStartupQuietAsync(TimeSpan budget, string reason, CancellationToken token) =>
            _quietWaits.WaitForQuietAsync(budget, reason, token);

        public void EnableScheduledPersist(string reason) => _catalogPersistence.EnableScheduledPersist(reason);
    }
}
