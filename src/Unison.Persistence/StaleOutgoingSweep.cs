// =============================================================================
// StaleOutgoingSweep
//
// Pending outgoing rows survive process death for the reconnect outbox drain
// (OutgoingPendingResend). A late server ack or receipt still promotes them
// (MessageStatusProgression). This gate only ensures the one-shot latch still
// runs so callers keep awaiting a completed task.
// =============================================================================
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using SQLite;

namespace Unison.Persistence
{
    public static class StaleOutgoingSweep
    {
        private static Task _once;

        /// <summary>
        /// Completes once per process. Pending from-me rows are left alone so the
        /// open-path drain can resend them with the same message id.
        /// </summary>
        public static Task EnsureRanAsync(SQLiteAsyncConnection connection)
        {
            Task existing = Volatile.Read(ref _once);
            if (existing != null)
            {
                return existing;
            }

            var created = new TaskCompletionSource<bool>();
            existing = Interlocked.CompareExchange(ref _once, created.Task, null);
            if (existing != null)
            {
                return existing;
            }

            Debug.WriteLine("[StaleOutgoingSweep] Skipped fail-over; pending kept for outbox drain");
            created.TrySetResult(true);
            return created.Task;
        }
    }
}
