// =============================================================================
// StartupQuietWaits
//
// The quiet period between a finished replay and the enrichment work that
// follows it, plus the diagnostics that make that period explainable.
//
// Startup enrichment used to sleep a flat 25 seconds on Windows Mobile and then
// give up silently if the device was not on its lowest memory level. From the
// outside that read as a minute of nothing followed by names appearing for no
// reason - so the wait now ends as soon as the sync actually settles, the
// pressure check retries instead of abandoning the pass, and both report what
// they are doing. Quiet floors come from ISyncPhaseTuning (product picks them).
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Helpers;
using Unison.Core.State;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class StartupQuietWaits
    {
        private readonly ActiveChat _activeChat;
        private readonly SyncStatusChannel _syncStatus;
        private readonly InitialSyncProgressState _initialSync;
        private readonly SyncWorkGate _syncWork;
        private readonly FirstSyncListHoldState _firstSyncHold;
        private readonly ISyncPhaseTuning _phaseTuning;
        private readonly ISyncLoadMode _loadMode;
        private readonly IAppMemoryInfo _appMemory;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IAppVisibility _visibility;

        public StartupQuietWaits(
            ActiveChat activeChat,
            SyncStatusChannel syncStatus,
            InitialSyncProgressState initialSync,
            SyncWorkGate syncWork,
            FirstSyncListHoldState firstSyncHold,
            ISyncPhaseTuning phaseTuning,
            ISyncLoadMode loadMode,
            IAppMemoryInfo appMemory,
            IRuntimeDiagnostics diagnostics,
            IAppVisibility visibility)
        {
            _activeChat = activeChat ?? throw new ArgumentNullException(nameof(activeChat));
            _syncStatus = syncStatus ?? throw new ArgumentNullException(nameof(syncStatus));
            _initialSync = initialSync ?? throw new ArgumentNullException(nameof(initialSync));
            _syncWork = syncWork ?? throw new ArgumentNullException(nameof(syncWork));
            _firstSyncHold = firstSyncHold ?? throw new ArgumentNullException(nameof(firstSyncHold));
            _phaseTuning = phaseTuning ?? throw new ArgumentNullException(nameof(phaseTuning));
            _loadMode = loadMode ?? throw new ArgumentNullException(nameof(loadMode));
            _appMemory = appMemory ?? throw new ArgumentNullException(nameof(appMemory));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _visibility = visibility;
        }

        /// <summary>Breathing room the UI gets before enrichment starts, even on a fast device.</summary>
        private TimeSpan StartupQuietFloor =>
            _phaseTuning.StartupQuietFloor(_firstSyncHold.IsInProgress(_initialSync.IsActive));

        /// <summary>
        /// Holds off enrichment until the list stops moving, up to <paramref name="budget"/>.
        /// Polls rather than sleeping the whole budget: on a device that settles in two seconds
        /// there is nothing left to protect, and the old flat sleep was pure dead time.
        /// </summary>
        /// <returns>False when cancelled.</returns>
        public Task<bool> WaitForQuietAsync(TimeSpan budget, string reason, CancellationToken token)
        {
            // Do not paint "Finishing startup…" over an open conversation.
            Action begin = string.IsNullOrWhiteSpace(_activeChat.Jid)
                ? (Action)(() => _syncStatus.Raise(SyncPhaseStatus.Format(SyncPhaseStatus.Settling)))
                : null;

            return StartupQuietGate.WaitUntilQuietAsync(
                budget,
                StartupQuietFloor,
                token,
                () => _initialSync.IsActive || _syncWork.IsReplayDrainActive,
                begin,
                () => _syncStatus.Raise(null),
                (waitedMs, budgetMs) => _diagnostics.Write(
                    "startup-phase",
                    "quiet-wait",
                    "reason=" + (reason ?? string.Empty) +
                    "; waitedMs=" + waitedMs +
                    "; budgetMs=" + budgetMs +
                    "; frugal=" + _loadMode.PreferFrugal +
                    "; memory=" + _appMemory.UsageLevel));
        }

        /// <summary>
        /// Waits for the device to fall back to low memory usage before an enrichment pass.
        /// This used to be a bare early return, which meant a device above the low watermark at
        /// that instant never resolved its names at all.
        /// </summary>
        /// <returns>True when there is headroom; false when every retry was spent or cancelled.</returns>
        public Task<bool> WaitForMemoryHeadroomAsync(string reason, CancellationToken token)
        {
            return StartupQuietGate.WaitForMemoryHeadroomAsync(
                token,
                () => _appMemory.IsLow,
                attempt =>
                {
                    _syncStatus.Raise(SyncPhaseStatus.Format(SyncPhaseStatus.LowMemory));
                    _diagnostics.Write(
                        "startup-phase",
                        "memory-retry",
                        "reason=" + (reason ?? string.Empty) +
                        "; attempt=" + attempt +
                        "; level=" + _appMemory.UsageLevel);
                },
                () => _diagnostics.Write(
                    "startup-phase",
                    "memory-abandoned",
                    "reason=" + (reason ?? string.Empty) +
                    "; level=" + _appMemory.UsageLevel));
        }

        /// <summary>
        /// Brackets a startup phase in the runtime journal with its duration and the memory level
        /// at both ends, so an exported report shows where the seconds went.
        /// </summary>
        public IDisposable TracePhase(string phase) =>
            new StartupPhaseTrace(phase, _appMemory, _diagnostics, _visibility);
    }
}
