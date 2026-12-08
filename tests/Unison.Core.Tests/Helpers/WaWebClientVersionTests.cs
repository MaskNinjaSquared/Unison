using Unison.Core.Helpers.Connection;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class WaWebClientVersionTests
    {
        [Fact]
        public void Default_matches_socket_config_embedded_triplet()
        {
            Assert.Equal(new[] { 2, 3000, 1056491763 }, WaWebClientVersion.Default);
        }

        [Fact]
        public void Format_joins_three_parts_with_commas()
        {
            Assert.Equal("2,3000,1056491763", WaWebClientVersion.Format(new[] { 2, 3000, 1056491763 }));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("2,3000")]
        [InlineData("2,3000,x")]
        [InlineData("2.3000.1")]
        public void TryParse_rejects_invalid(string raw)
        {
            Assert.False(WaWebClientVersion.TryParse(raw, out int[] version));
            Assert.Null(version);
        }

        [Fact]
        public void TryParse_accepts_comma_triplet_with_spaces()
        {
            Assert.True(WaWebClientVersion.TryParse(" 2, 3000 , 1056491763 ", out int[] version));
            Assert.Equal(new[] { 2, 3000, 1056491763 }, version);
        }

        [Fact]
        public void Resolve_falls_back_to_default_when_cache_empty()
        {
            Assert.Equal(WaWebClientVersion.Default, WaWebClientVersion.Resolve(null));
            Assert.Equal(WaWebClientVersion.Default, WaWebClientVersion.Resolve(""));
        }

        [Fact]
        public void Resolve_returns_cached_triplet()
        {
            Assert.Equal(
                new[] { 2, 3000, 99 },
                WaWebClientVersion.Resolve("2,3000,99"));
        }

        [Fact]
        public void Equals_compares_all_three_parts()
        {
            Assert.True(WaWebClientVersion.Equals(
                new[] { 2, 3000, 1 },
                new[] { 2, 3000, 1 }));
            Assert.False(WaWebClientVersion.Equals(
                new[] { 2, 3000, 1 },
                new[] { 2, 3000, 2 }));
        }

        [Fact]
        public void TryParseBaileysJson_reads_version_array()
        {
            Assert.True(WaWebClientVersion.TryParseBaileysJson(
                "{\"version\":[2,3000,1056491763]}",
                out int[] version));
            Assert.Equal(new[] { 2, 3000, 1056491763 }, version);
        }

        [Fact]
        public void TryParseBaileysJson_rejects_garbage()
        {
            Assert.False(WaWebClientVersion.TryParseBaileysJson("{nope}", out int[] version));
            Assert.Null(version);
        }
    }
}
