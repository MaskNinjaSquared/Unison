using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Tests.Persistence;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    [Collection(TempAppData.Collection)]
    public sealed class AvatarCacheServiceTests : IDisposable
    {
        private const string Jid = "5511999999999@s.whatsapp.net";

        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task Saved_avatar_is_found_under_the_app_data_uri()
        {
            var cache = new AvatarCacheService(_paths, url => Task.FromResult(new byte[] { 1, 2, 3 }));

            string saved = await cache.SaveAsync(Jid, "https://pps.example/a.jpg", AvatarVariant.Preview, CancellationToken.None);

            Assert.True(cache.TryGet(Jid, AvatarVariant.Preview, out string uri, out _));
            Assert.Equal(saved, uri);
            Assert.StartsWith("ms-appdata:///local/MediaCache/Avatars/", uri);
            Assert.True(File.Exists(Path.Combine(_paths.LocalFolderPath, "MediaCache", "Avatars", "5511999999999_s_whatsapp_net.jpg")));
        }

        [Fact]
        public async Task Deleted_avatar_is_gone_from_disk_and_lookup()
        {
            var cache = new AvatarCacheService(_paths, url => Task.FromResult(new byte[] { 1 }));
            string uri = await cache.SaveAsync(Jid, "https://pps.example/a.jpg", AvatarVariant.HighResolution, CancellationToken.None);

            cache.DeleteIfCached(uri);

            Assert.False(cache.TryGet(Jid, AvatarVariant.HighResolution, out _, out _));
            Assert.Empty(Directory.GetFiles(Path.Combine(_paths.LocalFolderPath, "MediaCache", "Avatars")));
        }

        [Fact]
        public async Task Empty_download_writes_nothing()
        {
            var cache = new AvatarCacheService(_paths, url => Task.FromResult(new byte[0]));

            Assert.Null(await cache.SaveAsync(Jid, "https://pps.example/a.jpg", AvatarVariant.Preview, CancellationToken.None));
            Assert.False(cache.TryGet(Jid, AvatarVariant.Preview, out _, out _));
        }
    }
}
