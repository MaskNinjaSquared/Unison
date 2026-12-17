// =============================================================================
// PostSyncMaintenanceIo
//
// Owns the three post-sync ports together, because each schedules the next:
// IPostSyncMaintenanceIoHost (what PostSyncMaintenanceOwner runs),
// IPostReplayMaintenanceHost (messages first after a replay) and
// IPostMessageEnrichmentHost (names / groups / avatars after messages).
// Product decisions arrive as delegates; the façades are resolved lazily.
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class PostSyncMaintenanceIo :
        IPostSyncMaintenanceIoHost,
        IPostReplayMaintenanceHost,
        IPostMessageEnrichmentHost
    {
        /// <summary>Post-replay knobs the product layer decides.</summary>
        public sealed class ReplayPolicy
        {
            public Func<TimeSpan> QuietWait { get; set; }

            public Func<int, bool> RunDelayedBulkAfterReplay { get; set; }
        }

        /// <summary>Façades and owners resolved on use (they are built after this one).</summary>
        public sealed class LateBound
        {
            public Func<IChatService> Chats { get; set; }

            public Func<IContactService> Contacts { get; set; }

            public Func<IGroupService> Groups { get; set; }

            public Func<IDeferredAvatarResolution> DeferredAvatars { get; set; }

            public Func<StartupMaintenanceHost> Startup { get; set; }
        }

        private readonly ReplayPolicy _replay;
        private readonly LateBound _late;
        private readonly ConnectionSlot<IWireConnection> _socket;
        private readonly IAppVisibility _visibility;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly HistoryOnDemandRegistry _historyRequests;
        private readonly ChatListInitialPaintGate _listPaintGate;
        private readonly StartupQuietWaits _quietWaits;
        private readonly SyncStatusChannel _syncStatus;
        private readonly SyncWorkGate _syncWork;
        private readonly IEnrichmentTuning _enrichmentTuning;
        private readonly IAppMemoryInfo _appMemory;
        private readonly IRuntimeDiagnostics _diagnostics;
        private int _enrichmentAwaitingListPaint;

        public PostSyncMaintenanceIo(
            ReplayPolicy replay,
            LateBound late,
            ConnectionSlot<IWireConnection> socket,
            IAppVisibility visibility,
            HistoryCatchUpHost historyCatchUp,
            HistoryOnDemandRegistry historyRequests,
            ChatListInitialPaintGate listPaintGate,
            StartupQuietWaits quietWaits,
            SyncStatusChannel syncStatus,
            SyncWorkGate syncWork,
            IEnrichmentTuning enrichmentTuning,
            IAppMemoryInfo appMemory,
            IRuntimeDiagnostics diagnostics)
        {
            _replay = replay ?? throw new ArgumentNullException(nameof(replay));
            if (_replay.QuietWait == null || _replay.RunDelayedBulkAfterReplay == null)
            {
                throw new ArgumentException("Replay policy delegates are required.", nameof(replay));
            }

            _late = late ?? throw new ArgumentNullException(nameof(late));
            if (_late.Chats == null || _late.Contacts == null || _late.Groups == null ||
                _late.DeferredAvatars == null || _late.Startup == null)
            {
                throw new ArgumentException("Late-bound resolvers are required.", nameof(late));
            }

            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _visibility = visibility ?? throw new ArgumentNullException(nameof(visibility));
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            _historyRequests = historyRequests ?? throw new ArgumentNullException(nameof(historyRequests));
            _listPaintGate = listPaintGate ?? throw new ArgumentNullException(nameof(listPaintGate));
            _quietWaits = quietWaits ?? throw new ArgumentNullException(nameof(quietWaits));
            _syncStatus = syncStatus ?? throw new ArgumentNullException(nameof(syncStatus));
            _syncWork = syncWork ?? throw new ArgumentNullException(nameof(syncWork));
            _enrichmentTuning = enrichmentTuning ?? throw new ArgumentNullException(nameof(enrichmentTuning));
            _appMemory = appMemory ?? throw new ArgumentNullException(nameof(appMemory));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _listPaintGate.Released += OnChatListInitialPaintReleased;
        }

        private bool IsConnected
        {
            get
            {
                IWireConnection socket = _socket.Current;
                return socket != null && socket.IsConnected && socket.IsHandshakeComplete;
            }
        }

        private bool IsListPaintPending => !_listPaintGate.IsReleased;

        /// <summary>Schedules names / groups / avatars after messages (skips while heavy history is owed).</summary>
        public void TrySchedulePostMessageEnrichment(string reason) =>
            PostMessageEnrichmentDispatch.TrySchedule(this, reason);

        private void OnChatListInitialPaintReleased(object sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref _enrichmentAwaitingListPaint, 0) != 1)
            {
                return;
            }

            TrySchedulePostMessageEnrichment("list-paint-released");
        }

        /// <summary>
        /// These are raised from socket threads, so a façade that throws would otherwise take the
        /// read loop down with it. Report and keep going.
        /// </summary>
        private static void RaiseReport(Action raise, string name)
        {
            try
            {
                raise();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WhatsAppService] " + name + " subscriber failed: " + ex.Message);
            }
        }

        // --- IPostSyncMaintenanceIoHost --------------------------------------

        Task IPostSyncMaintenanceIoHost.RunPostReplayMaintenanceAsync(int offlineCount, CancellationToken token) =>
            // Messages first: keep the socket and UI free for live traffic and catch-up.
            // Names / groups / avatars wait for SchedulePostMessageEnrichment.
            PostReplayMaintenanceDispatch.RunAsync(this, offlineCount, token);

        Task IPostSyncMaintenanceIoHost.RunPostMessageEnrichmentAsync(string reason, CancellationToken token) =>
            PostMessageEnrichmentDispatch.RunAsync(this, reason, token);

        void IPostSyncMaintenanceIoHost.ClearEnrichmentAwaitingHeavyHistory() =>
            _historyCatchUp.HeavyHistoryEnrichment.SetAwaitingHeavyHistory(false);

        void IPostSyncMaintenanceIoHost.LogPostMessageEnrichment(string message) =>
            Debug.WriteLine("[WhatsAppService] " + message);

        void IPostSyncMaintenanceIoHost.WritePostMessageEnrichmentScheduled(string reason) =>
            _diagnostics.Write("startup", "post-message-enrichment-scheduled", "reason=" + reason);

        // --- IPostReplayMaintenanceHost --------------------------------------

        TimeSpan IPostReplayMaintenanceHost.PostReplayQuietWait => _replay.QuietWait();

        bool IPostReplayMaintenanceHost.RunDelayedBulkAfterReplay(int offlineCount) =>
            _replay.RunDelayedBulkAfterReplay(offlineCount);

        bool IPostReplayMaintenanceHost.IsConnected => IsConnected;

        bool IPostReplayMaintenanceHost.IsWindowVisible => _visibility.IsWindowVisible;

        bool IPostReplayMaintenanceHost.IsHistoryCatchUpActive => _historyCatchUp.IsHistoryCatchUpActive;

        bool IPostReplayMaintenanceHost.IsListPaintPending => IsListPaintPending;

        Task<bool> IPostReplayMaintenanceHost.WaitForStartupQuietAsync(TimeSpan timeout, CancellationToken token) =>
            _quietWaits.WaitForQuietAsync(timeout, "post-replay", token);

        Task<bool> IPostReplayMaintenanceHost.WaitForMemoryHeadroomAsync(CancellationToken token) =>
            _quietWaits.WaitForMemoryHeadroomAsync("post-replay", token);

        void IPostReplayMaintenanceHost.ClearSyncStatus() => _syncStatus.Raise(null);

        void IPostReplayMaintenanceHost.WriteMemorySkipped() =>
            _diagnostics.Write(
                "startup",
                "post-replay-maintenance-skipped",
                "reason=memory; level=" + _appMemory.UsageLevel);

        void IPostReplayMaintenanceHost.MarkEnrichmentAwaitingHeavyHistory() =>
            _historyCatchUp.HeavyHistoryEnrichment.SetAwaitingHeavyHistory(true);

        void IPostReplayMaintenanceHost.WriteDeferred(string catchUpDeferReason, int offlineCount)
        {
            _diagnostics.Write(
                "startup",
                "post-replay-maintenance-deferred",
                "reason=" + catchUpDeferReason + "; offlineCount=" + offlineCount);
            Debug.WriteLine(
                "[WhatsAppService] Post-replay maintenance deferred (" +
                catchUpDeferReason + "; offlineCount=" + offlineCount + ")");
        }

        void IPostReplayMaintenanceHost.WriteListPaintDeferred() =>
            _diagnostics.Write("preview-tip", "reconcile-deferred-list-paint", "reason=post-replay");

        async Task IPostReplayMaintenanceHost.NotifyPostReplayMaintenanceAsync(
            int offlineCount,
            bool runDelayedBulk,
            CancellationToken token)
        {
            IChatService chats = _late.Chats();
            if (chats == null)
            {
                return;
            }

            await chats.NotifyPostReplayMaintenanceAsync(offlineCount, runDelayedBulk, token)
                .ConfigureAwait(false);
        }

        void IPostReplayMaintenanceHost.WriteComplete(int offlineCount) =>
            _diagnostics.Write(
                "startup",
                "post-replay-message-maintenance-complete",
                "offlineCount=" + offlineCount);

        void IPostReplayMaintenanceHost.TrySchedulePostMessageEnrichment(string reason) =>
            TrySchedulePostMessageEnrichment(reason);

        void IPostReplayMaintenanceHost.RecordFailed(Exception ex, int offlineCount) =>
            _diagnostics.RecordException(
                "startup",
                "post-replay-maintenance-failed",
                ex,
                "offlineCount=" + offlineCount);

        // --- IPostMessageEnrichmentHost --------------------------------------

        bool IPostMessageEnrichmentHost.EnrichmentAwaitingHeavyHistory =>
            _historyCatchUp.HeavyHistoryEnrichment.IsAwaitingHeavyHistory;

        bool IPostMessageEnrichmentHost.IsHistoryCatchUpActive => _historyCatchUp.IsHistoryCatchUpActive;

        bool IPostMessageEnrichmentHost.IsFullHistoryInFlight => _historyRequests.IsFullInFlight;

        bool IPostMessageEnrichmentHost.IsListPaintPending => IsListPaintPending;

        bool IPostMessageEnrichmentHost.IsConnected => IsConnected;

        bool IPostMessageEnrichmentHost.IsWindowVisible => _visibility.IsWindowVisible;

        bool IPostMessageEnrichmentHost.SerializePostSyncEnrichment =>
            _enrichmentTuning.SerializePostSyncEnrichment;

        TimeSpan IPostMessageEnrichmentHost.EnrichmentQuietWait =>
            _enrichmentTuning.PostSyncEnrichmentQuietWait;

        void IPostMessageEnrichmentHost.LogDeferUntilHeavyFinishes(string reason) =>
            Debug.WriteLine(
                "[WhatsAppService] Post-message enrichment deferred until heavy history finishes (" +
                reason + ")");

        void IPostMessageEnrichmentHost.MarkAwaitingHeavyHistory() =>
            _historyCatchUp.HeavyHistoryEnrichment.SetAwaitingHeavyHistory(true);

        void IPostMessageEnrichmentHost.WriteCatchUpDeferred(string reason, string catchUpDeferReason)
        {
            Debug.WriteLine(
                "[WhatsAppService] Post-message enrichment deferred (" + catchUpDeferReason +
                "; " + reason + ")");
            _diagnostics.Write(
                "startup",
                "post-message-enrichment-deferred",
                "reason=" + (reason ?? string.Empty) + "; " + catchUpDeferReason);
        }

        void IPostMessageEnrichmentHost.LogArmAfterFullHistory(string reason) =>
            Debug.WriteLine(
                "[WhatsAppService] Post-message enrichment armed for after FULL_HISTORY (" +
                reason + ")");

        void IPostMessageEnrichmentHost.MarkAwaitingListPaint() =>
            Interlocked.Exchange(ref _enrichmentAwaitingListPaint, 1);

        void IPostMessageEnrichmentHost.WriteListPaintDeferred(string reason)
        {
            Debug.WriteLine(
                "[WhatsAppService] Post-message enrichment deferred until chat list paint (" +
                reason + ")");
            _diagnostics.Write(
                "startup",
                "post-message-enrichment-deferred-list-paint",
                "reason=" + (reason ?? string.Empty));
        }

        void IPostMessageEnrichmentHost.BeginEnrichmentSchedule(string reason) =>
            _late.Startup().ScheduleEnrichment(reason);

        Task<bool> IPostMessageEnrichmentHost.WaitForStartupQuietAsync(
            TimeSpan timeout,
            string phase,
            CancellationToken token) =>
            _quietWaits.WaitForQuietAsync(timeout, phase, token);

        void IPostMessageEnrichmentHost.ClearSyncStatus() => _syncStatus.Raise(null);

        async Task IPostMessageEnrichmentHost.ResolveMissingNamesAsync(CancellationToken token)
        {
            using (_quietWaits.TracePhase("post-replay-names"))
            {
                // Serialized enrichment owns groups later (post-replay-groups). Embedding
                // QueryAllGroups(force) here held the names phase ~200s on Mobile Low.
                await (_late.Contacts()?.ResolveMissingNamesAsync(includeGroupListing: false)
                    ?? Task.CompletedTask)
                    .ConfigureAwait(false);
            }
        }

        async Task IPostMessageEnrichmentHost.RefreshContactNamesAsync(CancellationToken token)
        {
            using (_quietWaits.TracePhase("post-replay-contacts"))
            {
                await (_late.Contacts()?.RefreshContactNamesAsync(includeGroups: false, force: false)
                    ?? Task.CompletedTask).ConfigureAwait(false);
            }
        }

        void IPostMessageEnrichmentHost.TriggerBackgroundResolution() =>
            _late.Contacts()?.TriggerBackgroundResolution();

        bool IPostMessageEnrichmentHost.TryDeferAvatarFetch(out string reason) =>
            _syncWork.ShouldDeferAvatarFetch(out reason);

        void IPostMessageEnrichmentHost.ScheduleDeferredAvatars(string reason) =>
            _late.DeferredAvatars()?.Schedule(reason);

        async Task IPostMessageEnrichmentHost.RetrieveContactPicturesAsync(CancellationToken token)
        {
            IContactService contacts = _late.Contacts();
            if (contacts == null)
            {
                return;
            }

            using (_quietWaits.TracePhase("post-replay-avatars"))
            {
                _late.DeferredAvatars()?.Cancel();
                await contacts.RetrieveContactPicturesAsync(token).ConfigureAwait(false);
            }
        }

        void IPostMessageEnrichmentHost.NotifyGroupListingDue() =>
            RaiseReport(
                () => _late.Groups()?.NotifyGroupListingDue(),
                nameof(IGroupService.NotifyGroupListingDue));

        Task IPostMessageEnrichmentHost.ReconcileGroupCommunityTitlesAsync(CancellationToken token)
        {
            IGroupService groups = _late.Groups();
            return groups == null ? Task.CompletedTask : groups.ReconcileGroupCommunityTitlesAsync(token);
        }

        void IPostMessageEnrichmentHost.WriteComplete(string reason, bool serialized) =>
            _diagnostics.Write(
                "startup",
                "post-message-enrichment-complete",
                "reason=" + reason + "; serial=" + serialized);

        void IPostMessageEnrichmentHost.RecordFailed(Exception ex, string reason) =>
            _diagnostics.RecordException(
                "startup",
                "post-message-enrichment-failed",
                ex,
                "reason=" + reason);
    }
}
