using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Core.Contracts;
using Unison.Socket.UseCases.Newsletter;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class AvatarFetcherTests
    {
        private readonly FakeSocketProvider _sockets = new FakeSocketProvider();
        private readonly FakeAvatarCache _cache = new FakeAvatarCache();

        private AvatarFetcher Create() => new AvatarFetcher(_sockets, new OpenGate(), _cache);

        [Fact]
        public async Task Preview_without_a_socket_is_not_connected()
        {
            ProfilePictureResult result = await Create().FetchPreviewAsync(new[] { "a@s.whatsapp.net" }, CancellationToken.None);

            Assert.Equal("not-connected", result.FailureReason);
        }

        [Fact]
        public async Task Preview_before_handshake_is_not_connected()
        {
            _sockets.Socket = new FakeSocket { IsHandshakeComplete = false };

            ProfilePictureResult result = await Create().FetchPreviewAsync(new[] { "a@s.whatsapp.net" }, CancellationToken.None);

            Assert.Equal("not-connected", result.FailureReason);
        }

        [Fact]
        public async Task Preview_stops_at_the_first_candidate_with_a_picture()
        {
            var socket = new FakeSocket();
            socket.Urls["b@lid"] = "https://pps/b";
            socket.Urls["c@s.whatsapp.net"] = "https://pps/c";
            _sockets.Socket = socket;

            ProfilePictureResult result = await Create().FetchPreviewAsync(
                new[] { "a@s.whatsapp.net", "b@lid", "c@s.whatsapp.net" },
                CancellationToken.None,
                revalidate: true);

            Assert.Equal("https://pps/b", result.Url);
            Assert.Equal(new[] { "a@s.whatsapp.net:preview:True", "b@lid:preview:True" }, socket.Asked);
        }

        [Fact]
        public async Task High_resolution_is_served_from_disk_without_asking_the_wire()
        {
            var socket = new FakeSocket();
            _sockets.Socket = socket;
            _cache.Stored["g@g.us:HighResolution"] = "ms-appdata:///local/g_full.jpg";

            string uri = await Create().FetchHighResolutionAsync("g@g.us", new[] { "g@g.us" }, CancellationToken.None);

            Assert.Equal("ms-appdata:///local/g_full.jpg", uri);
            Assert.Empty(socket.Asked);
        }

        [Fact]
        public async Task Fetch_and_cache_falls_back_to_the_remote_url_when_the_download_fails()
        {
            var socket = new FakeSocket();
            socket.Urls["a@s.whatsapp.net"] = "https://pps/a";
            _sockets.Socket = socket;
            _cache.FailSave = true;

            string uri = await Create().FetchAndCacheAsync("a@s.whatsapp.net", CancellationToken.None);

            Assert.Equal("https://pps/a", uri);
            Assert.Equal(new[] { "a@s.whatsapp.net:image:False" }, socket.Asked);
        }

        private sealed class FakeSocketProvider : IAvatarSocketProvider
        {
            public IAvatarSocket Socket { get; set; }
        }

        private sealed class FakeSocket : IAvatarSocket
        {
            public readonly Dictionary<string, string> Urls = new Dictionary<string, string>();
            public readonly List<string> Asked = new List<string>();

            public bool IsHandshakeComplete { get; set; } = true;

            public bool IsConnected => IsHandshakeComplete;

            public string GenerateMessageId() => throw new NotSupportedException();

            public Task<ProfilePictureResult> GetProfilePictureUrlResultAsync(string jid, string type = "preview", bool revalidate = false)
            {
                Asked.Add(jid + ":" + type + ":" + revalidate);
                Urls.TryGetValue(jid, out string url);
                return Task.FromResult(new ProfilePictureResult { TargetJid = jid, Url = url, IsNotFound = url == null });
            }

            public Task<BinaryNode> QueryGroupMetadataAsync(string groupJid, CancellationToken cancellationToken = default(CancellationToken))
            {
                throw new NotSupportedException();
            }

            public Task<NewsletterMetadataResult> GetNewsletterMetadataAsync(string jid)
            {
                throw new NotSupportedException();
            }
        }

        private sealed class OpenGate : IUsyncGate
        {
            public bool IsHeld => false;

            public Task<IDisposable> AcquireAsync(CancellationToken token = default(CancellationToken))
            {
                return Task.FromResult<IDisposable>(new Lease());
            }

            private sealed class Lease : IDisposable
            {
                public void Dispose()
                {
                }
            }
        }

        private sealed class FakeAvatarCache : IAvatarCache
        {
            public readonly Dictionary<string, string> Stored = new Dictionary<string, string>();
            public bool FailSave;

            public bool TryGet(string jid, AvatarVariant variant, out string localUri, out DateTime fetchedAtUtc)
            {
                fetchedAtUtc = DateTime.UtcNow;
                return Stored.TryGetValue(jid + ":" + variant, out localUri);
            }

            public Task<string> SaveAsync(string jid, string remoteUrl, AvatarVariant variant, CancellationToken token)
            {
                if (FailSave)
                {
                    throw new InvalidOperationException("disk");
                }

                string uri = "ms-appdata:///local/" + jid + "_" + variant;
                Stored[jid + ":" + variant] = uri;
                return Task.FromResult(uri);
            }

            public void DeleteIfCached(string localUri)
            {
            }
        }
    }
}
