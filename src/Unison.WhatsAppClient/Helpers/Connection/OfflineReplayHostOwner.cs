// =============================================================================
// OfflineReplayHostOwner
//
// IOfflineReplayHost for the façades: open-chat / window checks, catalogue save
// scheduling and the first-offline-release completion.
// =============================================================================
using System;
using Unison.Core.Contracts;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class OfflineReplayHostOwner : IOfflineReplayHost
    {
        private readonly ActiveChat _activeChat;
        private readonly IAppVisibility _appVisibility;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly ChatCatalogPersistenceHost _catalogPersistence;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly Action<string> _publishConnectionStatus;

        public OfflineReplayHostOwner(
            ActiveChat activeChat,
            IAppVisibility appVisibility,
            HistoryCatchUpHost historyCatchUp,
            ChatCatalogPersistenceHost catalogPersistence,
            IRuntimeDiagnostics diagnostics,
            Action<string> publishConnectionStatus)
        {
            _activeChat = activeChat ?? throw new ArgumentNullException(nameof(activeChat));
            _appVisibility = appVisibility ?? throw new ArgumentNullException(nameof(appVisibility));
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            _catalogPersistence = catalogPersistence ?? throw new ArgumentNullException(nameof(catalogPersistence));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _publishConnectionStatus = publishConnectionStatus
                ?? throw new ArgumentNullException(nameof(publishConnectionStatus));
        }

        public bool IsActiveChat(string canonicalJid) => _activeChat.IsOpen(canonicalJid);

        public bool IsWindowVisible => _appVisibility.IsWindowVisible;

        public void NoteCatchUpProgress(string reason) => _historyCatchUp.NoteFullHistoryCatchUpProgress(reason);

        public void SchedulePersist() => _catalogPersistence.SchedulePersist();

        public void ReportFlushFailure(string reason, Exception error) =>
            _diagnostics.RecordException(
                "messages",
                "offline-summary-apply-failed",
                error,
                "reason=" + reason);

        public void CompleteFirstOfflineRelease(string reason)
        {
            _publishConnectionStatus("synced");
            _catalogPersistence.EnableScheduledPersist("offline completion (" + reason + ")");
            _ = _historyCatchUp.TryConsumeMessageStoreForceHistoryRepairAsync(reason);
        }
    }
}
