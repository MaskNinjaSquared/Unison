// =============================================================================
// SoftReconnectCoordinator
//
// Owns soft auto-reconnect slot state: reconnect lock + isReconnecting, and the
// ScheduleAutoReconnect / claim / complete / pairing-slot entry points.
// WhatsAppService only supplies auth / socket / diagnostics via ISoftReconnectIoHost
// (same shape as OfflineReplayFlush / HistoryHydrationBackfill).
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.WhatsAppClient.Connection
{
    public sealed class SoftReconnectCoordinator : IScheduleAutoReconnectHost
    {
        private readonly object _lock = new object();
        private readonly ISoftReconnectIoHost _io;
        private bool _isReconnecting;
        private CancellationTokenSource _backoffCts;

        public SoftReconnectCoordinator(ISoftReconnectIoHost io)
        {
            _io = io ?? throw new ArgumentNullException(nameof(io));
        }

        /// <summary>True while a generic or pairing reconnect loop holds the slot.</summary>
        public bool IsReconnecting
        {
            get
            {
                lock (_lock)
                {
                    return _isReconnecting;
                }
            }
        }

        /// <summary>Schedule soft auto-reconnect (idempotent under the reconnect lock).</summary>
        public void Schedule(string reason) =>
            ScheduleAutoReconnectDispatch.Schedule(this, reason);

        /// <summary>
        /// Under the reconnect lock: claim the slot for pairing stage-2.
        /// False if already in flight.
        /// </summary>
        public bool TryClaimReconnectSlot()
        {
            lock (_lock)
            {
                if (_isReconnecting)
                {
                    return false;
                }

                _isReconnecting = true;
                return true;
            }
        }

        /// <summary>Clears the reconnect slot (pairing stage-2 exit / abort).</summary>
        public void ClearReconnectingFlag()
        {
            lock (_lock)
            {
                _isReconnecting = false;
                DisposeBackoffCts_NoLock();
            }
        }

        /// <summary>
        /// Awaits the reconnect backoff. Cancelled when <see cref="NotifyNetworkAvailable"/>
        /// runs while this coordinator still holds the reconnect slot.
        /// </summary>
        public async Task DelayBackoffAsync(TimeSpan delay)
        {
            if (delay <= TimeSpan.Zero)
            {
                return;
            }

            CancellationTokenSource cts;
            lock (_lock)
            {
                DisposeBackoffCts_NoLock();
                _backoffCts = new CancellationTokenSource();
                cts = _backoffCts;
            }

            try
            {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_backoffCts, cts))
                    {
                        DisposeBackoffCts_NoLock();
                    }
                }
            }
        }

        /// <summary>
        /// Cuts a pending backoff delay when the network path comes back. No-op unless a
        /// reconnect loop currently holds the slot (mirrors “networkUp only while retrying”).
        /// </summary>
        public void NotifyNetworkAvailable()
        {
            CancellationTokenSource cts;
            lock (_lock)
            {
                if (!_isReconnecting)
                {
                    return;
                }

                cts = _backoffCts;
            }

            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // --- IScheduleAutoReconnectHost --------------------------------------

        SoftReconnectScheduleAction IScheduleAutoReconnectHost.TryClaimAutoReconnectSlot(
            out bool skippedForPairing)
        {
            lock (_lock)
            {
                SoftReconnectScheduleAction schedule =
                    ConnectionSoftReconnectGates.DecideSchedule(
                        _io.SuppressReconnect,
                        _io.FatalSessionEnded,
                        _isReconnecting,
                        _io.PairingRestartPending);
                skippedForPairing = schedule == SoftReconnectScheduleAction.Skip &&
                                    _io.PairingRestartPending;
                if (schedule == SoftReconnectScheduleAction.StartLoop)
                {
                    _isReconnecting = true;
                }

                return schedule;
            }
        }

        void IScheduleAutoReconnectHost.LogAutoReconnectScheduled(string reason) =>
            _io.LogAutoReconnectScheduled(reason);

        void IScheduleAutoReconnectHost.WriteAutoReconnectScheduled(string reason) =>
            _io.WriteAutoReconnectScheduled(reason);

        void IScheduleAutoReconnectHost.TracePairingSkippedForPending(string reason) =>
            _io.TracePairingSkippedForPending(reason);

        void IScheduleAutoReconnectHost.TraceScheduleAutoReconnectReason(string reason) =>
            _io.TraceScheduleAutoReconnectReason(reason);

        void IScheduleAutoReconnectHost.FireAndForgetAutoReconnect(Func<Task> work) =>
            _io.FireAndForgetAutoReconnect(work);

        Task IScheduleAutoReconnectHost.RunAutoReconnectLoopAsync(string reason) =>
            _io.RunAutoReconnectLoopAsync(reason);

        SoftReconnectPostLoopAction IScheduleAutoReconnectHost.CompleteAutoReconnectLoop()
        {
            lock (_lock)
            {
                _isReconnecting = false;
                DisposeBackoffCts_NoLock();
                return ConnectionSoftReconnectGates.DecidePostLoop(
                    _io.SuppressReconnect,
                    _io.FatalSessionEnded,
                    _io.PairingRestartPending,
                    _io.IsAuthPresent,
                    _io.IsAuthRegistered,
                    _io.IsConnected);
            }
        }

        void IScheduleAutoReconnectHost.ScheduleAutoReconnect(string reason) =>
            Schedule(reason);

        void IScheduleAutoReconnectHost.TryStartPairingStage2Reconnect(string reason) =>
            _io.TryStartPairingStage2Reconnect(reason);

        private void DisposeBackoffCts_NoLock()
        {
            CancellationTokenSource cts = _backoffCts;
            _backoffCts = null;
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            cts.Dispose();
        }
    }
}
