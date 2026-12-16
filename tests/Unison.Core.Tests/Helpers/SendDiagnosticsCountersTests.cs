using System;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class SendDiagnosticsCountersTests
    {
        [Fact]
        public void Starts_at_never()
        {
            var counters = new SendDiagnosticsCounters();

            Assert.Equal(0, counters.AttemptCount);
            Assert.Equal(DateTime.MinValue, counters.LastAttemptUtc);
            Assert.Equal(DateTime.MinValue, counters.LastFailureUtc);
        }

        [Fact]
        public void Each_record_counts_and_stamps_its_own_slot()
        {
            var counters = new SendDiagnosticsCounters();
            DateTime before = DateTime.UtcNow;

            counters.RecordAttempt();
            counters.RecordAttempt();
            counters.RecordSuccess();

            Assert.Equal(2, counters.AttemptCount);
            Assert.Equal(1, counters.SuccessCount);
            Assert.Equal(0, counters.FailureCount);
            Assert.True(counters.LastAttemptUtc >= before);
            Assert.Equal(DateTimeKind.Utc, counters.LastSuccessUtc.Kind);
            Assert.Equal(DateTime.MinValue, counters.LastFailureUtc);
        }
    }
}
