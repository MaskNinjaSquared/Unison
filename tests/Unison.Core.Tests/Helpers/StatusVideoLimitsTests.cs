using Unison.Core.Helpers;
using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class StatusVideoLimitsTests
    {
        [Theory]
        [InlineData(1024L, 10)]
        [InlineData(StatusVideoLimits.MaxBytes, StatusVideoLimits.MaxSeconds)]
        [InlineData(1024L, 0)]
        public void Clip_within_caps_is_ok(long sizeBytes, int seconds)
        {
            Assert.Equal(StatusVideoCheck.Ok, StatusVideoLimits.Check(sizeBytes, seconds));
        }

        [Fact]
        public void Clip_longer_than_the_cap_is_too_long()
        {
            Assert.Equal(
                StatusVideoCheck.TooLong,
                StatusVideoLimits.Check(1024L, StatusVideoLimits.MaxSeconds + 1));
        }

        [Fact]
        public void Clip_heavier_than_the_cap_is_too_large_even_when_also_too_long()
        {
            Assert.Equal(
                StatusVideoCheck.TooLarge,
                StatusVideoLimits.Check(StatusVideoLimits.MaxBytes + 1, StatusVideoLimits.MaxSeconds + 1));
        }

        [Fact]
        public void Megabyte_cap_matches_the_byte_cap()
        {
            Assert.Equal(StatusVideoLimits.MaxBytes, StatusVideoLimits.MaxMegabytes * 1024L * 1024L);
        }
    }
}
