// =============================================================================
// SendDiagnosticsCounters
//
// Always-on send counters for the runtime snapshot. Independent of verbose
// logging; no message text or contact data. Written by the send host, read by
// the snapshot source.
// =============================================================================
using System;
using System.Threading;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class SendDiagnosticsCounters
    {
        private long _attemptCount;
        private long _successCount;
        private long _failureCount;
        private long _lastAttemptUtcTicks;
        private long _lastSuccessUtcTicks;
        private long _lastFailureUtcTicks;

        public long AttemptCount => Interlocked.Read(ref _attemptCount);

        public long SuccessCount => Interlocked.Read(ref _successCount);

        public long FailureCount => Interlocked.Read(ref _failureCount);

        public DateTime LastAttemptUtc => DiagnosticUtcTicks.ToDateTime(Interlocked.Read(ref _lastAttemptUtcTicks));

        public DateTime LastSuccessUtc => DiagnosticUtcTicks.ToDateTime(Interlocked.Read(ref _lastSuccessUtcTicks));

        public DateTime LastFailureUtc => DiagnosticUtcTicks.ToDateTime(Interlocked.Read(ref _lastFailureUtcTicks));

        public void RecordAttempt() => Record(ref _attemptCount, ref _lastAttemptUtcTicks);

        public void RecordSuccess() => Record(ref _successCount, ref _lastSuccessUtcTicks);

        public void RecordFailure() => Record(ref _failureCount, ref _lastFailureUtcTicks);

        private static void Record(ref long count, ref long lastUtcTicks)
        {
            Interlocked.Increment(ref count);
            Interlocked.Exchange(ref lastUtcTicks, DateTime.UtcNow.Ticks);
        }
    }
}
