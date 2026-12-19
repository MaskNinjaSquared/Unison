using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Unison.WhatsAppClient.Io.Messages;
using Xunit;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Core.Tests.Helpers
{
    public sealed class OutgoingMediaSendTests
    {
        private static readonly DateTime At = new DateTime(2026, 10, 12, 9, 30, 0, DateTimeKind.Utc);
        private static readonly byte[] Bytes = { 1, 2, 3 };

        private readonly FakeHost _host = new FakeHost();
        private readonly FakeJids _jids = new FakeJids();
        private readonly FakeCache _cache = new FakeCache();

        private OutgoingMediaSend Create(string id = "IMG1") =>
            new OutgoingMediaSend(
                _host,
                _jids,
                _cache,
                jid => _host.Log.Add("changed:" + jid),
                (chatJid, message) =>
                {
                    _host.RememberAccepted(message);
                    _host.Log.Add("accept:" + chatJid + ":" + message.Status);
                },
                (chatJid, message, kind) =>
                {
                    _host.Log.Add("preview:" + chatJid + ":" + kind);
                    return Task.CompletedTask;
                },
                () => At,
                () => id);

        [Fact]
        public async Task Empty_image_is_rejected_without_reconnecting()
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Create().SendImageAsync(new SendImageRequest { ChatJid = "555@s.whatsapp.net", ImageBytes = new byte[0] }));

            Assert.Empty(_host.Log);
        }

        [Fact]
        public async Task Image_bubble_shows_as_pending_before_the_upload_then_settles_as_sent()
        {
            ChatMessageDto m = await Create().SendImageAsync(new SendImageRequest { ChatJid = "555@s.whatsapp.net", ImageBytes = Bytes, Caption = "look" });

            Assert.Equal(
                new[]
                {
                    "accept:555@s.whatsapp.net:pending",
                    "preview:555@s.whatsapp.net:Image",
                    "changed:555@s.whatsapp.net",
                    "persist:555@s.whatsapp.net:pending",
                    "connect",
                    "send-image:555@s.whatsapp.net:IMG1",
                    "persist:555@s.whatsapp.net:sent",
                    "queue-persist:555@s.whatsapp.net",
                    "changed:555@s.whatsapp.net"
                },
                _host.Log);
            Assert.Equal("IMG1", m.Id);
            Assert.Equal(ChatMessage.StatusSent, m.Status);
            Assert.Equal(ChatMessageKind.Image, (ChatMessageKind)Enum.Parse(typeof(ChatMessageKind), m.Kind));
            Assert.Equal("look", m.Caption);
            Assert.Equal("cache://Image/IMG1_out" + MediaFileExtensions.ForImage("image/jpeg"), m.ImageUri);
            Assert.True(_cache.Saves[0].ReuseExisting);
            Assert.Same(Bytes, _cache.Saves[0].Bytes);
            Assert.Equal(At, m.TimestampUtc);
            Assert.Equal("111@s.whatsapp.net", m.ParticipantJid);
        }

        [Fact]
        public async Task A_refused_image_stays_on_screen_as_failed_instead_of_throwing()
        {
            var error = new InvalidOperationException("upload failed");
            _host.SendError = error;

            ChatMessageDto m = await Create().SendImageAsync(new SendImageRequest { ChatJid = "555@s.whatsapp.net", ImageBytes = Bytes });

            Assert.Equal(ChatMessage.StatusFailed, m.Status);
            Assert.Contains("persist:555@s.whatsapp.net:failed", _host.Log);
            Assert.Contains("queue-persist:555@s.whatsapp.net", _host.Log);
            Assert.Same(error, _host.ReportedError);
            Assert.Single(_cache.Saves);
        }

        [Fact]
        public async Task An_image_that_cannot_reconnect_also_fails_in_place()
        {
            _host.ConnectError = new TimeoutException("offline");

            ChatMessageDto m = await Create().SendImageAsync(new SendImageRequest { ChatJid = "555@s.whatsapp.net", ImageBytes = Bytes });

            Assert.Equal(ChatMessage.StatusFailed, m.Status);
            Assert.DoesNotContain(_host.Log, e => e.StartsWith("send-image:", StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_status_the_server_already_reported_is_not_overwritten_by_sent()
        {
            _host.OnSend = message => message.Status = ChatMessage.StatusDelivered;

            ChatMessageDto m = await Create().SendImageAsync(new SendImageRequest { ChatJid = "555@s.whatsapp.net", ImageBytes = Bytes });

            Assert.Equal(ChatMessage.StatusDelivered, m.Status);
        }

        [Fact]
        public async Task Image_is_filed_under_the_normalized_jid_not_the_canonical_one()
        {
            _jids.Canonical["999@lid"] = "555@s.whatsapp.net";

            ChatMessageDto m = await Create().SendImageAsync(new SendImageRequest { ChatJid = "999@lid", ImageBytes = Bytes });

            Assert.Equal("999@lid", m.RemoteJid);
        }

        [Fact]
        public async Task Image_in_a_self_chat_is_read()
        {
            _jids.SelfLinked.Add("111@s.whatsapp.net");

            ChatMessageDto m = await Create().SendImageAsync(new SendImageRequest { ChatJid = "111@s.whatsapp.net", ImageBytes = Bytes });

            Assert.Equal(ChatMessage.StatusRead, m.Status);
        }

        [Fact]
        public async Task Image_batch_sends_in_order_and_captions_only_the_first_image()
        {
            int sequence = 0;
            var sender = new OutgoingMediaSend(
                _host,
                _jids,
                _cache,
                jid => _host.Log.Add("changed:" + jid),
                (chatJid, message) =>
                {
                    _host.RememberAccepted(message);
                    _host.Log.Add("accept:" + chatJid + ":" + message.Status);
                },
                (chatJid, message, kind) =>
                {
                    _host.Log.Add("preview:" + chatJid + ":" + kind);
                    return Task.CompletedTask;
                },
                () => At,
                () => "IMG" + ++sequence);

            IReadOnlyList<ChatMessageDto> messages = await sender.SendImagesAsync(new SendImagesRequest
            {
                ChatJid = "555@s.whatsapp.net",
                ImageBytes = new[] { Bytes, new byte[] { 4, 5, 6 } },
                Caption = "look"
            });

            Assert.Equal(new[] { "IMG1", "IMG2" }, messages.Select(message => message.Id));
            Assert.Equal(new[] { "look", string.Empty }, messages.Select(message => message.Caption));
            Assert.Equal(new string?[] { "look", null }, _host.ImageCaptions);
            Assert.Equal(
                new[]
                {
                    "send-image:555@s.whatsapp.net:IMG1",
                    "send-image:555@s.whatsapp.net:IMG2"
                },
                _host.Log.Where(entry => entry.StartsWith("send-image:", StringComparison.Ordinal)));
            Assert.Equal(2, _cache.Saves.Count);
        }

        [Fact]
        public async Task Image_batch_marks_each_message_with_one_local_gallery_identity()
        {
            int sequence = 0;
            var sender = new OutgoingMediaSend(
                _host,
                _jids,
                _cache,
                _ => { },
                (chatJid, message) => _host.RememberAccepted(message),
                (chatJid, message, kind) => Task.CompletedTask,
                () => At,
                () => "IMG" + ++sequence);

            IReadOnlyList<ChatMessageDto> messages = await sender.SendImagesAsync(new SendImagesRequest
            {
                ChatJid = "555@s.whatsapp.net",
                ImageBytes = new[] { Bytes, new byte[] { 4, 5, 6 }, new byte[] { 7, 8, 9 } }
            });

            Assert.All(messages, message => Assert.False(string.IsNullOrWhiteSpace(message.LocalMediaBatchId)));
            Assert.Single(messages.Select(message => message.LocalMediaBatchId).Distinct());
            Assert.Equal(new[] { 0, 1, 2 }, messages.Select(message => message.LocalMediaBatchIndex));
            Assert.All(messages, message => Assert.Equal(3, message.LocalMediaBatchCount));
        }

        [Fact]
        public async Task Image_batch_rejects_an_empty_item_before_sending_any_image()
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => Create().SendImagesAsync(new SendImagesRequest
                {
                    ChatJid = "555@s.whatsapp.net",
                    ImageBytes = new[] { Bytes, new byte[0] },
                    Caption = "look"
                }));

            Assert.Empty(_host.Log);
            Assert.Empty(_cache.Saves);
        }

        [Fact]
        public async Task Empty_audio_is_rejected_without_reconnecting()
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Create().SendAudioAsync(AudioReq("555@s.whatsapp.net", new byte[0], true)));

            Assert.Empty(_host.Log);
        }

        [Fact]
        public async Task Voice_note_lands_in_the_canonical_chat_cached_fresh_and_prepared_for_playback()
        {
            _jids.Canonical["999@lid"] = "555@s.whatsapp.net";

            ChatMessageDto m = await Create("AUD1").SendAudioAsync(AudioReq("999@lid", Bytes, true));

            Assert.Equal(
                new[]
                {
                    "accept:555@s.whatsapp.net:pending",
                    "preview:555@s.whatsapp.net:Voice",
                    "changed:555@s.whatsapp.net",
                    "persist:555@s.whatsapp.net:pending",
                    "connect",
                    "send-audio:999@lid:AUD1",
                    "persist:555@s.whatsapp.net:sent",
                    "queue-persist:555@s.whatsapp.net",
                    "changed:555@s.whatsapp.net"
                },
                _host.Log);
            Assert.Equal("555@s.whatsapp.net", m.RemoteJid);
            Assert.Equal(ChatMessageKind.Voice, (ChatMessageKind)Enum.Parse(typeof(ChatMessageKind), m.Kind));
            Assert.Equal(9u, m.AudioDurationSeconds);
            Assert.Equal("cache://Audio/AUD1_out" + MediaFileExtensions.ForAudio("audio/ogg; codecs=opus"), m.AudioUri);
            Assert.False(_cache.Saves[0].ReuseExisting);
        }

        [Fact]
        public async Task Playback_is_prepared_on_the_bubble_the_timeline_holds_not_on_a_copy()
        {
            ChatMessage accepted = null;
            ChatMessage prepared = null;
            var sender = new OutgoingMediaSend(
                _host,
                _jids,
                _cache,
                _ => { },
                (chatJid, message) => accepted = message,
                (chatJid, message, kind) => Task.CompletedTask,
                () => At,
                () => "AUD1",
                message => prepared = message);

            await sender.SendAudioAsync(AudioReq("555@s.whatsapp.net", Bytes, true));

            Assert.NotNull(accepted);
            Assert.Same(accepted, prepared);
        }

        [Fact]
        public async Task Plain_audio_still_previews_as_voice()
        {
            ChatMessageDto m = await Create("AUD1").SendAudioAsync(AudioReq("555@s.whatsapp.net", Bytes, false));

            Assert.Equal(ChatMessageKind.Audio, (ChatMessageKind)Enum.Parse(typeof(ChatMessageKind), m.Kind));
            Assert.Contains("preview:555@s.whatsapp.net:Voice", _host.Log);
        }

        [Fact]
        public async Task A_refused_voice_note_stays_on_screen_as_failed()
        {
            _host.SendError = new InvalidOperationException("upload failed");

            ChatMessageDto m = await Create("AUD1").SendAudioAsync(AudioReq("555@s.whatsapp.net", Bytes, true));

            Assert.Equal(ChatMessage.StatusFailed, m.Status);
            Assert.Equal("cache://Audio/AUD1_out" + MediaFileExtensions.ForAudio("audio/ogg; codecs=opus"), m.AudioUri);
        }

        [Fact]
        public async Task Empty_document_is_rejected_without_reconnecting()
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => Create().SendDocumentAsync(DocReq("555@s.whatsapp.net", new byte[0])));

            Assert.Empty(_host.Log);
        }

        [Fact]
        public async Task Image_mime_as_document_is_rejected_without_reconnecting()
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => Create().SendDocumentAsync(
                    DocReq("555@s.whatsapp.net", Bytes, "photo.jpg", "image/jpeg")));

            Assert.Empty(_host.Log);
        }

        [Fact]
        public async Task Document_lands_in_the_canonical_chat_cached_fresh_then_settles_as_sent()
        {
            _jids.Canonical["999@lid"] = "555@s.whatsapp.net";

            ChatMessageDto m = await Create("DOC1").SendDocumentAsync(DocReq("999@lid", Bytes));

            Assert.Equal(
                new[]
                {
                    "accept:555@s.whatsapp.net:pending",
                    "preview:555@s.whatsapp.net:Document",
                    "changed:555@s.whatsapp.net",
                    "persist:555@s.whatsapp.net:pending",
                    "connect",
                    "send-document:999@lid:DOC1",
                    "persist:555@s.whatsapp.net:sent",
                    "queue-persist:555@s.whatsapp.net",
                    "changed:555@s.whatsapp.net"
                },
                _host.Log);
            Assert.Equal("555@s.whatsapp.net", m.RemoteJid);
            Assert.Equal(ChatMessageKind.Document, (ChatMessageKind)Enum.Parse(typeof(ChatMessageKind), m.Kind));
            Assert.Equal("contract.pdf", m.DocumentFileName);
            Assert.Equal("application/pdf", m.DocumentMimeType);
            Assert.Equal(3L, m.DocumentFileLengthBytes);
            Assert.Equal(
                "cache://Document/DOC1_out" + MediaFileExtensions.ForDocument("contract.pdf", "application/pdf"),
                m.DocumentUri);
            Assert.False(_cache.Saves[0].ReuseExisting);
        }

        [Fact]
        public async Task A_refused_document_stays_on_screen_as_failed()
        {
            _host.SendError = new InvalidOperationException("upload failed");

            ChatMessageDto m = await Create("DOC1").SendDocumentAsync(DocReq("555@s.whatsapp.net", Bytes));

            Assert.Equal(ChatMessage.StatusFailed, m.Status);
            Assert.Contains("persist:555@s.whatsapp.net:failed", _host.Log);
            Assert.Same(_host.SendError, _host.ReportedError);
        }

        [Fact]
        public async Task Empty_sticker_is_rejected_without_reconnecting()
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => Create().SendStickerAsync("555@s.whatsapp.net", new byte[0], (chat, id) => Task.CompletedTask));

            Assert.Empty(_host.Log);
            Assert.Empty(_cache.Saves);
        }

        [Fact]
        public async Task Sticker_lands_in_the_canonical_chat_cached_as_webp_then_uploads_under_the_chosen_id()
        {
            _jids.Canonical["999@lid"] = "555@s.whatsapp.net";
            string uploaded = null;

            ChatMessageDto m = await Create("STK1").SendStickerAsync(
                "999@lid",
                Bytes,
                (chatJid, messageId) =>
                {
                    uploaded = chatJid + ":" + messageId;
                    _host.Log.Add("send-sticker");
                    return Task.CompletedTask;
                });

            Assert.Equal(
                new[]
                {
                    "accept:555@s.whatsapp.net:pending",
                    "preview:555@s.whatsapp.net:Sticker",
                    "changed:555@s.whatsapp.net",
                    "persist:555@s.whatsapp.net:pending",
                    "connect",
                    "send-sticker",
                    "persist:555@s.whatsapp.net:sent",
                    "queue-persist:555@s.whatsapp.net",
                    "changed:555@s.whatsapp.net"
                },
                _host.Log);
            Assert.Equal("555@s.whatsapp.net:STK1", uploaded);
            Assert.Equal("555@s.whatsapp.net", m.RemoteJid);
            Assert.Equal(ChatMessageKind.Sticker, (ChatMessageKind)Enum.Parse(typeof(ChatMessageKind), m.Kind));
            Assert.Equal("cache://Image/STK1_out.webp", m.ImageUri);
            Assert.Same(Bytes, _cache.Saves[0].Bytes);
            Assert.Equal(ChatMessage.StatusSent, m.Status);
        }

        [Fact]
        public async Task A_refused_sticker_stays_on_screen_as_failed_instead_of_throwing()
        {
            var error = new InvalidOperationException("Not connected: the sticker was not sent.");

            ChatMessageDto m = await Create("STK1").SendStickerAsync(
                "555@s.whatsapp.net",
                Bytes,
                (chatJid, messageId) => throw error);

            Assert.Equal(ChatMessage.StatusFailed, m.Status);
            Assert.Contains("persist:555@s.whatsapp.net:failed", _host.Log);
            Assert.Same(error, _host.ReportedError);
        }

        private static SendAudioRequest AudioReq(string jid, byte[] bytes, bool isVoice) => new SendAudioRequest
        {
            ChatJid = jid,
            AudioBytes = bytes,
            MimeType = "audio/ogg; codecs=opus",
            DurationSeconds = 9,
            IsVoiceMessage = isVoice
        };

        private static SendDocumentRequest DocReq(
            string jid,
            byte[] bytes,
            string fileName = "contract.pdf",
            string mime = "application/pdf") => new SendDocumentRequest
        {
            ChatJid = jid,
            DocumentBytes = bytes,
            FileName = fileName,
            MimeType = mime
        };

        private sealed class FakeHost : IOutgoingMessageHost
        {
            public List<string> Log { get; } = new List<string>();
            public List<string?> ImageCaptions { get; } = new List<string?>();
            public Exception SendError { get; set; }
            public Exception ConnectError { get; set; }
            public Exception ReportedError { get; private set; }

            /// <summary>Stands in for a receipt landing on the bubble while the upload is out.</summary>
            public Action<ChatMessage> OnSend { get; set; }

            private ChatMessage _accepted;

            public Task EnsureConnectedAsync()
            {
                Log.Add("connect");
                if (ConnectError != null)
                {
                    throw ConnectError;
                }

                return Task.CompletedTask;
            }

            public Task SendImageAsync(string jid, byte[] imageBytes, string caption, string messageId)
            {
                ImageCaptions.Add(caption);
                Log.Add("send-image:" + jid + ":" + messageId);
                return Sent();
            }

            public Task SendAudioAsync(string jid, OutgoingAudio audio, string messageId)
            {
                Log.Add("send-audio:" + jid + ":" + messageId);
                return Sent();
            }

            public Task SendDocumentAsync(string jid, OutgoingDocument document, string messageId)
            {
                Log.Add("send-document:" + jid + ":" + messageId);
                return Sent();
            }

            private Task Sent()
            {
                if (SendError != null)
                {
                    throw SendError;
                }

                OnSend?.Invoke(_accepted);
                return Task.CompletedTask;
            }

            public void RememberAccepted(ChatMessage message) => _accepted = message;

            public void QueueForPersist(string chatJid, ChatMessage message) => Log.Add("queue-persist:" + chatJid);

            public Task PersistLiveAsync(string chatJid, ChatMessage message)
            {
                Log.Add("persist:" + chatJid + ":" + message.Status);
                return Task.CompletedTask;
            }

            public Task<OutgoingSendAttempt> TrySendTextOnceAsync(OutgoingTextAttempt request) => throw new NotSupportedException();

            public void InvalidateTransport(OutgoingSendAttempt attempt, string reason) => throw new NotSupportedException();

            public void RecordSendAttempt(string messageId) => throw new NotSupportedException();

            public void RecordSendSuccess(string messageId) => throw new NotSupportedException();

            public void RecordSendFailure(string messageId, Exception error) => throw new NotSupportedException();

            public void RecordSendParked(string messageId, Exception error) => throw new NotSupportedException();

            public void ReportError(Exception error) => ReportedError = error;
        }

        private sealed class FakeCache : IMediaCache
        {
            public List<(MediaCacheKind Kind, string FileBase, byte[] Bytes, bool ReuseExisting)> Saves { get; } =
                new List<(MediaCacheKind, string, byte[], bool)>();

            public Task<string> SaveAsync(
                MediaCacheKind kind,
                string fileBase,
                string extension,
                byte[] bytes,
                bool reuseExisting = true,
                CancellationToken token = default(CancellationToken))
            {
                Saves.Add((kind, fileBase, bytes, reuseExisting));
                return Task.FromResult("cache://" + kind + "/" + fileBase + extension);
            }

            public Task<string> TryGetUriAsync(MediaCacheKind kind, string fileBase, string extension) => Task.FromResult<string>(null);

            public Task<byte[]> TryReadAsync(string cacheUri) => Task.FromResult<byte[]>(null);
            public Task<long?> TryGetLengthBytesAsync(string uri) => Task.FromResult<long?>(null);

            public string SanitizeFileBase(string fileBase) => fileBase;
        }

        private sealed class FakeJids : IJidResolver
        {
            public Dictionary<string, string> Canonical { get; } =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public HashSet<string> SelfLinked { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public Profile Self { get; } = new Profile { Id = "111@s.whatsapp.net" };

            public string GetCanonicalJid(string jid)
            {
                string value;
                return jid != null && Canonical.TryGetValue(jid, out value) ? value : jid;
            }

            public string PeekCanonicalJid(string jid) => GetCanonicalJid(jid);

            public bool TryGetAlias(string jid, out string alias)
            {
                alias = null;
                return false;
            }

            public bool IsSelfLinked(string jid) => jid != null && SelfLinked.Contains(jid);
        }
    }
}
