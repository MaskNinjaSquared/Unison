using System;
using Unison.Core.Helpers.Calls;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class CallWireMetricsTests
    {
        private static readonly DateTime Fallback =
            new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void NormalizeDuration_zero_or_negative_is_zero()
        {
            Assert.Equal(0, CallWireMetrics.NormalizeDurationSeconds(0));
            Assert.Equal(0, CallWireMetrics.NormalizeDurationSeconds(-1));
        }

        [Fact]
        public void NormalizeDuration_seconds_pass_through()
        {
            Assert.Equal(44, CallWireMetrics.NormalizeDurationSeconds(44));
            Assert.Equal(3725, CallWireMetrics.NormalizeDurationSeconds(3725));
        }

        [Fact]
        public void NormalizeDuration_milliseconds_lookalike_becomes_seconds()
        {
            // 45 s sent as 45000 ms → would show as "12 h 30 min" without normalize.
            Assert.Equal(45, CallWireMetrics.NormalizeDurationSeconds(45_000));
            Assert.Equal(90, CallWireMetrics.NormalizeDurationSeconds(90_000));
        }

        [Fact]
        public void Timestamp_seconds_unix()
        {
            long seconds = new DateTimeOffset(Fallback).ToUnixTimeSeconds();
            Assert.Equal(Fallback, CallWireMetrics.TimestampUtcFromUnix(seconds, DateTime.UtcNow));
        }

        [Fact]
        public void Timestamp_milliseconds_unix()
        {
            long ms = new DateTimeOffset(Fallback).ToUnixTimeMilliseconds();
            Assert.Equal(Fallback, CallWireMetrics.TimestampUtcFromUnix(ms, DateTime.UtcNow));
        }

        [Fact]
        public void Timestamp_missing_uses_fallback()
        {
            Assert.Equal(Fallback, CallWireMetrics.TimestampUtcFromUnix(0, Fallback));
        }
    }
}
