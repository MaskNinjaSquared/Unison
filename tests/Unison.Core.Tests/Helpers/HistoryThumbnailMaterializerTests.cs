using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class HistoryThumbnailMaterializerTests : IDisposable
    {
        private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        private readonly TempMediaFiles _files = new TempMediaFiles();

        public void Dispose() => _files.Dispose();

        [Fact]
        public async Task Message_thumb_is_written_and_replaces_the_inline_bytes()
        {
            var message = new HistoryMessage { MessageId = "M1", Kind = ChatPreviewKind.Image, MediaThumbnailJpeg = Jpeg };

            await new HistoryThumbnailMaterializer(_files).MaterializeAsync(new List<HistoryMessage> { message });

            Assert.Null(message.MediaThumbnailJpeg);
            Assert.Equal("ms-appdata:///local/MediaCache/Image/M1_thumb.jpg", message.MediaLocalUri);
            Assert.Equal(Jpeg, File.ReadAllBytes(Path.Combine(_files.Root, "M1_thumb.jpg")));
        }

        [Fact]
        public async Task Video_thumb_becomes_the_poster()
        {
            var message = new HistoryMessage { MessageId = "V1", Kind = ChatPreviewKind.Video, MediaThumbnailJpeg = Jpeg };

            await new HistoryThumbnailMaterializer(_files).MaterializeAsync(new List<HistoryMessage> { message });

            Assert.Equal("ms-appdata:///local/MediaCache/Image/V1_thumb.jpg", message.MediaPosterUri);
            Assert.Null(message.MediaLocalUri);
        }

        [Fact]
        public async Task Png_payload_keeps_the_png_extension()
        {
            var status = new HistoryStatus { MessageId = "S1", Kind = ChatPreviewKind.Image, MediaThumbnailJpeg = Png };

            await new HistoryThumbnailMaterializer(_files).MaterializeAsync(new List<HistoryStatus> { status });

            Assert.Equal("ms-appdata:///local/MediaCache/Image/S1_thumb.png", status.MediaLocalUri);
            Assert.True(File.Exists(Path.Combine(_files.Root, "S1_thumb.png")));
        }

        [Fact]
        public async Task Status_keeps_an_existing_local_uri()
        {
            var status = new HistoryStatus
            {
                MessageId = "S2",
                Kind = ChatPreviewKind.Image,
                MediaThumbnailJpeg = Jpeg,
                MediaLocalUri = "ms-appdata:///local/MediaCache/Image/S2.jpg"
            };

            await new HistoryThumbnailMaterializer(_files).MaterializeAsync(new List<HistoryStatus> { status });

            Assert.Equal("ms-appdata:///local/MediaCache/Image/S2.jpg", status.MediaLocalUri);
            Assert.Null(status.MediaThumbnailJpeg);
        }

        private sealed class TempMediaFiles : IMediaCacheFiles, IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "unison-thumbs-" + Guid.NewGuid().ToString("N"));

            public string LocalFolderPath(MediaCacheKind kind) => Root;

            public string UriFor(MediaCacheKind kind, string fileName) =>
                "ms-appdata:///local/MediaCache/" + kind + "/" + fileName;

            public void Dispose()
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, true);
                }
            }
        }
    }
}
