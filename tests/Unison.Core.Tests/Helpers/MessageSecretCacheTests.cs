using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class MessageSecretCacheTests
    {
        [Fact]
        public void Clear_forgets_every_secret()
        {
            var cache = new MessageSecretCache(4);
            cache.Put("A", new byte[] { 1 });
            cache.Put("B", new byte[] { 2 });

            cache.Clear();

            Assert.Null(cache.Get("A"));
            Assert.Null(cache.Get("B"));
        }

        [Fact]
        public void Capacity_still_applies_after_clear()
        {
            var cache = new MessageSecretCache(1);
            cache.Put("A", new byte[] { 1 });
            cache.Clear();

            cache.Put("B", new byte[] { 2 });
            cache.Put("C", new byte[] { 3 });

            Assert.Null(cache.Get("B"));
            Assert.NotNull(cache.Get("C"));
        }
    }
}
