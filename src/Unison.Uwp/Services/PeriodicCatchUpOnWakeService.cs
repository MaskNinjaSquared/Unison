// =============================================================================
// PeriodicCatchUpOnWakeService
//
// Spike C foreground consumer: TimeTrigger sets PeriodicCatchUpPending; on
// resume / connected status we EnsureConnected (reclaim/drain journal silently)
// + FULL history so missing rows land in SQLite. No second session from Background.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers.Background;

namespace Unison.Uwp.Services
{
    public sealed class PeriodicCatchUpOnWakeService : IPeriodicCatchUpOnWake
    {
        private readonly IConnectionService _connection;
        private readonly IHistoryService _history;
        private readonly ILocalSettings _settings;
        private int _started;
        private int _running;

        public PeriodicCatchUpOnWakeService(
            IConnectionService connection,
            IHistoryService history,
            ILocalSettings settings)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
            {
                return;
            }

            _connection.StatusChanged += OnStatusChanged;
            _connection.SessionEstablished += OnSessionEstablished;
        }

        public async Task TryRunAsync()
        {
            if (!_settings.Get<bool>(LocalSettingsConstants.PeriodicCatchUpPending))
            {
                return;
            }

            if (Interlocked.Exchange(ref _running, 1) != 0)
            {
                return;
            }

            try
            {
                // Clear first so a crash mid-run does not loop forever on every wake.
                _settings.Set(LocalSettingsConstants.PeriodicCatchUpPending, false);
                ForegroundAliveHeartbeat.Touch(_settings);

                if (!await _connection.IsRegisteredAsync().ConfigureAwait(false))
                {
                    RuntimeDiagnosticsService.Instance.Write(
                        "periodic-catch-up",
                        "consume-skipped",
                        "reason=not-registered");
                    return;
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "periodic-catch-up",
                    "consume-start",
                    "drain-then-sqlite=1");

                // Resume/EnsureConnected reclaims broker journal into the live session
                // (silent drain). FULL history then fills SQLite gaps for anything not
                // already persisted — Background never writes SQLite itself.
                await _connection.EnsureConnectedAsync().ConfigureAwait(false);
                bool requested = await _history
                    .RequestFullHistoryOnDemandAsync("periodic-catch-up-timer")
                    .ConfigureAwait(false);

                RuntimeDiagnosticsService.Instance.Write(
                    "periodic-catch-up",
                    "consume-complete",
                    "fullHistoryRequested=" + requested +
                    "; connected=" + _connection.IsConnected);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "periodic-catch-up",
                    "consume-failed",
                    ex);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }

        private void OnStatusChanged(object sender, string status)
        {
            if (!IsLiveStatus(status))
            {
                return;
            }

            _ = TryRunAsync();
        }

        private void OnSessionEstablished(object sender, EventArgs e)
        {
            _ = TryRunAsync();
        }

        private static bool IsLiveStatus(string status)
        {
            if (string.IsNullOrWhiteSpace(status))
            {
                return false;
            }

            string normalized = status.Trim();
            return string.Equals(normalized, "connected", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "open", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "synced", StringComparison.OrdinalIgnoreCase);
        }
    }
}
