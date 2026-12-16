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
    public sealed class MediaCacheServiceTests : IDisposable
    {
        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task Save_then_TryGetUri_returns_the_ms_appdata_uri()
        {
            var cache = new MediaCacheService(_paths);

            string saved = await cache.SaveAsync(
                MediaCacheKind.Image, "msg1", ".jpg", new byte[] { 1, 2, 3 }, reuseExisting: false, CancellationToken.None);

            string found = await cache.TryGetUriAsync(MediaCacheKind.Image, "msg1", ".jpg");
            Assert.Equal(saved, found);
            Assert.Equal("ms-appdata:///local/MediaCache/Images/msg1.jpg", found);
            Assert.True(File.Exists(Path.Combine(_paths.LocalFolderPath, "MediaCache", "Images", "msg1.jpg")));
        }

        [Fact]
        public async Task Save_with_reuseExisting_does_not_overwrite()
        {
            var cache = new MediaCacheService(_paths);
            await cache.SaveAsync(MediaCacheKind.Audio, "a1", ".ogg", new byte[] { 9 }, reuseExisting: false, CancellationToken.None);

            await cache.SaveAsync(MediaCacheKind.Audio, "a1", ".ogg", new byte[] { 1, 2, 3 }, reuseExisting: true, CancellationToken.None);

            byte[] onDisk = File.ReadAllBytes(Path.Combine(_paths.LocalFolderPath, "MediaCache", "Audio", "a1.ogg"));
            Assert.Equal(new byte[] { 9 }, onDisk);
        }

        [Fact]
        public async Task TryGetUri_skips_empty_files()
        {
            var cache = new MediaCacheService(_paths);
            string folder = Path.Combine(_paths.LocalFolderPath, "MediaCache", "Documents");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "empty.bin"), Array.Empty<byte>());

            Assert.Null(await cache.TryGetUriAsync(MediaCacheKind.Document, "empty", ".bin"));
        }

        [Fact]
        public async Task TryRead_and_length_resolve_ms_appdata_uris()
        {
            var cache = new MediaCacheService(_paths);
            string uri = await cache.SaveAsync(
                MediaCacheKind.VideoPoster, "p1", ".jpg", new byte[] { 4, 5 }, reuseExisting: false, CancellationToken.None);

            Assert.Equal(new byte[] { 4, 5 }, await cache.TryReadAsync(uri));
            Assert.Equal(2L, await cache.TryGetLengthBytesAsync(uri));
        }
    }
}
