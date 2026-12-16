using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Proto;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Socket.Abstractions;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.WhatsAppClient.Messages
{
    /// <summary>
    /// On-demand download of a message the user opened. Image, sticker, audio, video and
    /// document share one gate with the live hydrate path, so two taps cannot fetch at once
    /// on a phone.
    /// </summary>
    public sealed class MediaAvailability : IMediaAvailability
    {
        private readonly IConnectionService _connection;
        private readonly IMediaDownloadHost _host;
        private readonly IWhatsAppSessionProvider _sessions;
        private readonly Func<IMessageService> _messages;
        private readonly IEncryptedMediaDownloader _downloader;
        private readonly IJidResolver _jids;
        private readonly IMediaCache _cache;
        private readonly IMediaDerivation _derivation;
        private readonly MediaDownloadGate _gate;
        private readonly IChatCatalogPersistence _catalog;
        private readonly IMediaSocketDownload _baileysMedia;
        private readonly ISessionLogger _journal;

        public MediaAvailability(
            IConnectionService connection,
            IMediaDownloadHost host,
            IWhatsAppSessionProvider sessions,
            Func<IMessageService> messages,
            IEncryptedMediaDownloader downloader,
            IJidResolver jids,
            IMediaCache cache,
            IMediaDerivation derivation,
            MediaDownloadGate gate,
            IChatCatalogPersistence catalog,
            ISessionLogger journal,
            IMediaSocketDownload baileysMedia = null)
        {
            _journal = journal ?? throw new ArgumentNullException(nameof(journal));
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _messages = messages ?? throw new ArgumentNullException(nameof(messages));
            _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
            _jids = jids ?? throw new ArgumentNullException(nameof(jids));
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _derivation = derivation ?? throw new ArgumentNullException(nameof(derivation));
            _gate = gate ?? throw new ArgumentNullException(nameof(gate));
            _baileysMedia = baileysMedia;
        }

        public async Task<string> EnsureAudioAsync(ChatMessage message)
        {
            if (message == null || !message.IsAudio) return null;
            if (!string.IsNullOrWhiteSpace(message.AudioUri))
            {
                try
                {
                    _journal.WriteAlways(
                        "[Audio/ensure] cache-hit id=" + (message.Id ?? "?") + " uri=" + message.AudioUri);
                }
                catch
                {
                }

                return await EnsurePlayableAudioUriAsync(message, message.AudioUri);
            }

            await _connection.EnsureConnectedAsync();

            MediaDownloadPlan plan = MediaDownloadPlan.For(message, MediaDownloadKind.Audio);
            if (!plan.HasKey) throw new InvalidOperationException("A chave do áudio não está disponível.");

            try
            {
                _journal.WriteAlways(string.Format(
                    "[Audio/ensure] download-start id={0} mime={1} hasUrl={2} hasPath={3} keyLen={4}",
                    message.Id ?? "?",
                    plan.MimeType ?? "?",
                    !string.IsNullOrWhiteSpace(plan.Url),
                    !string.IsNullOrWhiteSpace(plan.DirectPath),
                    plan.MediaKey.Length));
            }
            catch
            {
            }

            await _gate.WaitAsync();
            try
            {
                if (!string.IsNullOrWhiteSpace(message.AudioUri))
                {
                    return await EnsurePlayableAudioUriAsync(message, message.AudioUri);
                }

                string cached = await TryReuseDownloadedFileAsync(
                    MediaCacheKind.Audio,
                    plan,
                    MediaFileExtensions.ForAudio(plan.MimeType));
                if (!string.IsNullOrWhiteSpace(cached))
                {
                    message.AudioUri = cached;
                    _journal.WriteAlways(
                        "[Audio/ensure] disk-hit id=" + (message.Id ?? "?") + " uri=" + cached);
                    await RememberAsync(message);
                    return await EnsurePlayableAudioUriAsync(message, cached);
                }

                var bytes = await DownloadAsync(
                    plan.Url,
                    plan.DirectPath,
                    plan.MediaKey,
                    plan.MediaType,
                    plan.ExpectedSha256);

                string uri = await _cache.SaveAsync(
                    MediaCacheKind.Audio,
                    plan.FileBase,
                    MediaFileExtensions.ForAudio(plan.MimeType),
                    bytes,
                    reuseExisting: false);
                message.AudioUri = uri;
                try
                {
                    _journal.WriteAlways(string.Format(
                        "[Audio/ensure] download-ok id={0} bytes={1} uri={2}",
                        message.Id ?? "?",
                        bytes != null ? bytes.Length : 0,
                        uri ?? "?"));
                }
                catch
                {
                }

                uri = await EnsurePlayableAudioUriAsync(message, uri);
                await RememberAsync(message);
                return uri;
            }
            catch (Exception ex)
            {
                try
                {
                    _journal.WriteErrorAlways(
                        "[Audio/ensure] download-fail id=" + (message.Id ?? "?"),
                        ex);
                }
                catch
                {
                }

                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<string> EnsureImageAsync(ChatMessage message)
        {
            if (message == null) return null;
            bool isSticker = message.Kind == ChatMessageKind.Sticker;
            if (!message.IsImage && !isSticker) return null;
            if (!string.IsNullOrWhiteSpace(message.ImageUri))
            {
                return await EnsureWebPDisplayUriAsync(message);
            }

            await _connection.EnsureConnectedAsync();

            MediaDownloadPlan plan = MediaDownloadPlan.For(
                message,
                isSticker ? MediaDownloadKind.Sticker : MediaDownloadKind.Image);
            if (!plan.HasKey)
            {
                if (isSticker)
                {
                    message.IsStickerFailed = true;
                    return null;
                }

                throw new InvalidOperationException("A chave da imagem não está disponível.");
            }

            await _gate.WaitAsync();
            try
            {
                if (!string.IsNullOrWhiteSpace(message.ImageUri))
                {
                    return await EnsureWebPDisplayUriAsync(message);
                }

                string cachedImage = await TryReuseDownloadedFileAsync(
                    MediaCacheKind.Image,
                    plan,
                    MediaFileExtensions.ForImage(plan.MimeType));
                if (!string.IsNullOrWhiteSpace(cachedImage))
                {
                    message.ImageUri = cachedImage;
                    if (isSticker)
                    {
                        message.IsStickerFailed = false;
                    }

                    await RememberAsync(message);
                    return await EnsureWebPDisplayUriAsync(message);
                }

                byte[] bytes = await DownloadImageBytesAsync(message, plan, isSticker);
                string uri = await SaveImageBytesForDisplayAsync(bytes, plan.FileBase, plan.MimeType);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    if (isSticker)
                    {
                        message.IsStickerFailed = true;
                        return null;
                    }

                    throw new InvalidOperationException("Falha ao guardar a imagem.");
                }

                message.ImageUri = uri;
                if (isSticker)
                {
                    message.IsStickerFailed = false;
                }

                await RememberAsync(message);
                return uri;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format(
                    "[Media/ensure-image] failed id={0} hasKey={1} hasPath={2} hasUrl={3} jid={4}: {5}",
                    message.Id ?? "?",
                    plan.HasKey,
                    !string.IsNullOrWhiteSpace(plan.DirectPath),
                    !string.IsNullOrWhiteSpace(plan.Url),
                    message.RemoteJid ?? "?",
                    ex.Message));

                if (isSticker)
                {
                    message.IsStickerFailed = true;
                    return null;
                }

                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Prefers Baileys <c>DownloadMediaUseCase</c> (CDN + phone retry for DM/group).
        /// Channels skip phone retry. Falls back to plain HTTP when the media module is down.
        /// </summary>
        private async Task<byte[]> DownloadImageBytesAsync(
            ChatMessage message,
            MediaDownloadPlan plan,
            bool isSticker)
        {
            bool newsletter = JidHelper.IsNewsletterJid(message.RemoteJid);
            if (_baileysMedia != null)
            {
                try
                {
                    byte[] viaBaileys = await _baileysMedia.TryDownloadImageOrStickerAsync(
                        message,
                        isSticker,
                        allowPhoneRetry: !newsletter);
                    if (viaBaileys != null && viaBaileys.Length > 0)
                    {
                        return viaBaileys;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        "[Media/ensure-image] Baileys download failed: " + ex.Message +
                        (newsletter ? " (channel; no phone retry)" : " — falling back to plain HTTP"));
                    if (newsletter)
                    {
                        throw;
                    }
                }
            }

            return await DownloadAsync(
                plan.Url,
                plan.DirectPath,
                plan.MediaKey,
                plan.MediaType,
                plan.ExpectedSha256);
        }

        public async Task<string> EnsureVideoAsync(ChatMessage message)
        {
            if (message == null || !message.IsVideoMedia) return null;
            if (!string.IsNullOrWhiteSpace(message.VideoUri))
            {
                return await EnsureVideoPosterAsync(message);
            }

            await _connection.EnsureConnectedAsync();

            MediaDownloadPlan plan = MediaDownloadPlan.For(message, MediaDownloadKind.Video);
            if (!plan.HasKey)
            {
                throw new InvalidOperationException("A chave do vídeo não está disponível.");
            }

            await _gate.WaitAsync();
            try
            {
                if (!string.IsNullOrWhiteSpace(message.VideoUri))
                {
                    return await EnsureVideoPosterAsync(message);
                }

                string cachedVideo = await TryReuseDownloadedFileAsync(
                    MediaCacheKind.Video,
                    plan,
                    MediaFileExtensions.ForVideo(plan.MimeType));
                if (!string.IsNullOrWhiteSpace(cachedVideo))
                {
                    message.VideoUri = cachedVideo;
                    return await EnsureVideoPosterAsync(message);
                }

                var bytes = await DownloadAsync(
                    plan.Url,
                    plan.DirectPath,
                    plan.MediaKey,
                    plan.MediaType,
                    plan.ExpectedSha256);
                string uri = await _cache.SaveAsync(
                    MediaCacheKind.Video,
                    plan.FileBase,
                    MediaFileExtensions.ForVideo(plan.MimeType),
                    bytes);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    throw new InvalidOperationException("Falha ao guardar o vídeo.");
                }

                message.VideoUri = uri;
                try
                {
                    message.VideoPosterUri = await _derivation.TryCreateVideoPosterAsync(uri, message.Id ?? plan.FileBase);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[WhatsAppService] Video poster failed: " + ex.Message);
                }

                await RememberAsync(message);
                return uri;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<string> EnsureDocumentAsync(ChatMessage message)
        {
            if (message == null || !message.IsDocument)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(message.DocumentUri))
            {
                await TryFillDocumentFileLengthFromLocalAsync(message);
                return message.DocumentUri;
            }

            await _connection.EnsureConnectedAsync();

            MediaDownloadPlan plan = MediaDownloadPlan.For(message, MediaDownloadKind.Document);
            if (!plan.HasKey)
            {
                throw new InvalidOperationException("A chave do documento não está disponível.");
            }

            await _gate.WaitAsync();
            try
            {
                if (!string.IsNullOrWhiteSpace(message.DocumentUri))
                {
                    return message.DocumentUri;
                }

                string cachedDocument = await TryReuseDownloadedFileAsync(
                    MediaCacheKind.Document,
                    plan,
                    MediaFileExtensions.ForDocument(plan.FileName, plan.MimeType));
                if (!string.IsNullOrWhiteSpace(cachedDocument))
                {
                    message.DocumentUri = cachedDocument;
                    await TryFillDocumentFileLengthFromLocalAsync(message);
                    await RememberAsync(message);
                    return cachedDocument;
                }

                var bytes = await DownloadAsync(
                    plan.Url,
                    plan.DirectPath,
                    plan.MediaKey,
                    plan.MediaType,
                    plan.ExpectedSha256);
                string uri = await _cache.SaveAsync(
                    MediaCacheKind.Document,
                    plan.FileBase,
                    MediaFileExtensions.ForDocument(plan.FileName, plan.MimeType),
                    bytes,
                    reuseExisting: false);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    throw new InvalidOperationException("Falha ao guardar o documento.");
                }

                message.DocumentUri = uri;
                if (message.DocumentFileLengthBytes <= 0 && bytes != null && bytes.Length > 0)
                {
                    message.DocumentFileLengthBytes = bytes.Length;
                }

                await RememberAsync(message);
                return uri;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Decodes a voice note the user just sent into something the platform can play,
        /// without making the sender wait for it.
        /// </summary>
        /// <remarks>
        /// What we send is Ogg/Opus, which this platform does not play. Left until the first
        /// press, the decode stalls the one bubble the user is most likely to press. Failure is
        /// silent because the play path performs the same conversion on demand.
        /// </remarks>
        public void PrepareLocalPlaybackInBackground(ChatMessage message)
        {
            if (message == null || string.IsNullOrWhiteSpace(message.AudioUri))
            {
                return;
            }

            var ignored = Task.Run(async () =>
            {
                try
                {
                    await EnsurePlayableAudioUriAsync(message, message.AudioUri).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[WhatsAppService] Outgoing audio playback prep failed: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// The expected ciphertext hash is not passed on: the downloader checks the MAC that
        /// travels with the blob, which is the stronger of the two and fails the same way.
        /// </summary>
        private Task<byte[]> DownloadAsync(
            string url,
            string directPath,
            byte[] mediaKey,
            string mediaType,
            byte[] expectedFileEncSha256)
        {
            return _downloader.DownloadAsync(new EncryptedMediaRequest
            {
                Url = url,
                DirectPath = directPath,
                MediaKey = mediaKey,
                MediaType = mediaType
            });
        }

        private async Task RememberAsync(ChatMessage message)
        {
            string chatJid = _jids.GetCanonicalJid(message.RemoteJid);
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                return;
            }

            await _host.SaveMessageQuietAsync(chatJid, message);
            _messages()?.NotifyChatMessagesChanged(chatJid);
        }

        private async Task<string> EnsureWebPDisplayUriAsync(ChatMessage message)
        {
            if (message == null)
            {
                return null;
            }

            string repaired = await _derivation.RepairWebPForDisplayAsync(message.ImageUri);
            if (!string.IsNullOrWhiteSpace(repaired) &&
                !string.Equals(message.ImageUri, repaired, StringComparison.OrdinalIgnoreCase))
            {
                message.ImageUri = repaired;
                try
                {
                    await RememberAsync(message);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[WhatsAppService] Persist ImageUri failed: " + ex.Message);
                }
            }

            return repaired;
        }

        private async Task<string> EnsurePlayableAudioUriAsync(ChatMessage message, string sourceUri)
        {
            if (message == null || string.IsNullOrWhiteSpace(sourceUri))
            {
                return sourceUri;
            }

            PlayableAudioFile playable = await _derivation.EnsurePlayableAsync(
                message.AudioMimeType,
                sourceUri,
                message.Id);
            if (playable == null ||
                string.IsNullOrWhiteSpace(playable.Uri) ||
                string.Equals(playable.Uri, sourceUri, StringComparison.Ordinal))
            {
                return sourceUri;
            }

            message.AudioUri = playable.Uri;
            message.AudioMimeType = playable.MimeType;
            try
            {
                await RememberAsync(message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WhatsAppService] Persist playable uri failed: " + ex.Message);
            }

            return playable.Uri;
        }

        private async Task<string> EnsureVideoPosterAsync(ChatMessage message)
        {
            if (!string.IsNullOrWhiteSpace(message.VideoPosterUri))
            {
                return message.VideoUri;
            }

            try
            {
                message.VideoPosterUri = await _derivation.TryCreateVideoPosterAsync(message.VideoUri, message.Id);
                if (!string.IsNullOrWhiteSpace(message.VideoPosterUri))
                {
                    await RememberAsync(message);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WhatsAppService] Video poster failed: " + ex.Message);
            }

            return message.VideoUri;
        }

        private async Task<string> SaveImageBytesForDisplayAsync(byte[] imageBytes, string fileBase, string mimeType)
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                return null;
            }

            string effectiveMime = mimeType;
            bool isWebP = WebPSignature.IsWebPMime(effectiveMime) || WebPSignature.IsWebPPayload(imageBytes);
            if (isWebP && !WebPSignature.IsWebPMime(effectiveMime))
            {
                effectiveMime = "image/webp";
            }

            string originalUri = await _cache.SaveAsync(
                MediaCacheKind.Image,
                fileBase,
                MediaFileExtensions.ForImage(effectiveMime ?? "image/jpeg"),
                imageBytes);
            if (string.IsNullOrWhiteSpace(originalUri) || !isWebP || _derivation.CanDecodeWebP)
            {
                return originalUri;
            }

            return await _derivation.EnsurePngDisplayCopyAsync(imageBytes, fileBase) ?? originalUri;
        }

        private async Task<string> TryReuseDownloadedFileAsync(
            MediaCacheKind kind,
            MediaDownloadPlan plan,
            string extension)
        {
            if (plan.ExpectedSha256 == null || plan.ExpectedSha256.Length == 0)
            {
                return null;
            }

            try
            {
                return await _cache.TryGetUriAsync(kind, plan.FileBase, extension);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WhatsAppService] Cache lookup failed (" + kind + "): " + ex.Message);
                return null;
            }
        }

        private async Task TryFillDocumentFileLengthFromLocalAsync(ChatMessage message)
        {
            if (message == null ||
                message.DocumentFileLengthBytes > 0 ||
                string.IsNullOrWhiteSpace(message.DocumentUri))
            {
                return;
            }

            try
            {
                long? length = await _cache.TryGetLengthBytesAsync(message.DocumentUri.Trim());
                if (length == null || length.Value <= 0)
                {
                    return;
                }

                message.DocumentFileLengthBytes = length.Value;

                string chatJid = _jids.GetCanonicalJid(message.RemoteJid);
                if (!string.IsNullOrWhiteSpace(chatJid))
                {
                    await _host.SaveMessageQuietAsync(chatJid, message);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WhatsAppService] Document size fill failed: " + ex.Message);
            }
        }

        public async Task HydrateImageAsync(
            ChatMessage chatMessage,
            Message.Types.ImageMessage imageMessage,
            string messageId,
            string chatJid)
        {
            if (chatMessage == null || imageMessage == null)
            {
                return;
            }

            IncomingMediaMetadata.ApplyImage(chatMessage, imageMessage);

            string mediaKeyId = MediaCacheNaming.ResolveFileBase(
                imageMessage.FileEncSha256 != null ? imageMessage.FileEncSha256.ToByteArray() : null,
                messageId);

            bool wroteThumb = await TrySaveImageJpegThumbnailAsync(
                chatMessage,
                imageMessage,
                mediaKeyId,
                messageId);

            if (!string.IsNullOrWhiteSpace(chatMessage.ImageUri))
            {
                if (_sessions.IsTransportReady)
                {
                    await EnsureWebPDisplayUriAsync(chatMessage);
                }

                return;
            }

            // Embedded thumb is enough for the bubble until the socket can download.
            if (!_sessions.IsTransportReady)
            {
                if (wroteThumb)
                {
                    await RememberLiveAsync(chatJid, chatMessage);
                }

                return;
            }

            await _gate.WaitAsync();
            try
            {
                byte[] mediaKey = imageMessage.MediaKey?.ToByteArray();
                byte[] expectedEncSha = imageMessage.FileEncSha256?.ToByteArray();

                if (mediaKey != null && mediaKey.Length > 0)
                {
                    try
                    {
                        byte[] decryptedBytes = await DownloadAsync(
                            imageMessage.Url,
                            imageMessage.DirectPath,
                            mediaKey,
                            "image",
                            expectedEncSha);

                        string uri = await SaveImageBytesForDisplayAsync(
                            decryptedBytes,
                            mediaKeyId,
                            imageMessage.Mimetype);
                        if (!string.IsNullOrWhiteSpace(uri))
                        {
                            chatMessage.ImageUri = uri;
                            await RememberLiveAsync(chatJid, chatMessage);
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[WhatsAppService] Image decrypt/download failed for {messageId}: {ex.Message}");
                    }
                }

                await TrySaveImageJpegThumbnailAsync(chatMessage, imageMessage, mediaKeyId, messageId);
                await RememberLiveAsync(chatJid, chatMessage);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task HydrateStickerAsync(
            ChatMessage chatMessage,
            Message.Types.StickerMessage stickerMessage,
            string messageId,
            string chatJid)
        {
            if (chatMessage == null || stickerMessage == null)
            {
                return;
            }

            IncomingMediaMetadata.ApplySticker(chatMessage, stickerMessage);
            if (!string.IsNullOrWhiteSpace(chatMessage.ImageUri))
            {
                if (_sessions.IsTransportReady)
                {
                    await EnsureWebPDisplayUriAsync(chatMessage);
                }

                return;
            }

            string mediaKeyId = MediaCacheNaming.ResolveFileBase(
                stickerMessage.FileEncSha256 != null ? stickerMessage.FileEncSha256.ToByteArray() : null,
                messageId);

            bool wroteThumb = await TrySaveStickerPngThumbnailAsync(
                chatMessage,
                stickerMessage,
                mediaKeyId,
                messageId);

            // Lottie payloads are not rendered; keep a static PNG thumb when the envelope has one.
            if (stickerMessage.IsLottie)
            {
                if (string.IsNullOrWhiteSpace(chatMessage.ImageUri))
                {
                    chatMessage.IsStickerFailed = true;
                }
                else
                {
                    chatMessage.IsStickerFailed = false;
                }

                await RememberLiveAsync(chatJid, chatMessage);
                return;
            }

            if (!_sessions.IsTransportReady)
            {
                if (wroteThumb)
                {
                    await RememberLiveAsync(chatJid, chatMessage);
                }

                return;
            }

            await _gate.WaitAsync();
            try
            {
                byte[] mediaKey = stickerMessage.MediaKey?.ToByteArray();
                byte[] expectedEncSha = stickerMessage.FileEncSha256?.ToByteArray();

                if (mediaKey != null && mediaKey.Length > 0)
                {
                    try
                    {
                        byte[] decryptedBytes = await DownloadAsync(
                            stickerMessage.Url,
                            stickerMessage.DirectPath,
                            mediaKey,
                            "image",
                            expectedEncSha);

                        string uri = await SaveImageBytesForDisplayAsync(
                            decryptedBytes,
                            mediaKeyId,
                            stickerMessage.Mimetype ?? "image/webp");
                        if (!string.IsNullOrWhiteSpace(uri))
                        {
                            chatMessage.ImageUri = uri;
                            chatMessage.IsStickerFailed = false;
                            await RememberLiveAsync(chatJid, chatMessage);
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[WhatsAppService] Sticker decrypt/download failed for {messageId}: {ex.Message}");
                    }
                }

                if (!string.IsNullOrWhiteSpace(chatMessage.ImageUri))
                {
                    return;
                }

                chatMessage.IsStickerFailed = true;
                await RememberLiveAsync(chatJid, chatMessage);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task HydrateVideoAsync(
            ChatMessage chatMessage,
            Message.Types.VideoMessage videoMessage,
            string messageId,
            string chatJid)
        {
            if (chatMessage == null || videoMessage == null)
            {
                return;
            }

            IncomingMediaMetadata.ApplyVideo(chatMessage, videoMessage);

            if (!string.IsNullOrWhiteSpace(chatMessage.VideoPosterUri) ||
                !string.IsNullOrWhiteSpace(chatMessage.VideoUri))
            {
                return;
            }

            if (videoMessage.JpegThumbnail == null || videoMessage.JpegThumbnail.Length == 0)
            {
                return;
            }

            string mediaKeyId = MediaCacheNaming.ResolveFileBase(
                videoMessage.FileEncSha256 != null ? videoMessage.FileEncSha256.ToByteArray() : null,
                messageId);

            try
            {
                string thumbUri = await SaveCachedImageAsync(
                    videoMessage.JpegThumbnail.ToByteArray(),
                    mediaKeyId + "_thumb",
                    "image/jpeg");
                if (string.IsNullOrWhiteSpace(thumbUri))
                {
                    return;
                }

                chatMessage.VideoPosterUri = thumbUri;
                await RememberLiveAsync(chatJid, chatMessage);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WhatsAppService] Video jpegThumbnail save failed for {messageId}: {ex.Message}");
            }
        }

        private async Task<bool> TrySaveImageJpegThumbnailAsync(
            ChatMessage chatMessage,
            Message.Types.ImageMessage imageMessage,
            string mediaKeyId,
            string messageId)
        {
            if (chatMessage == null ||
                imageMessage == null ||
                imageMessage.JpegThumbnail == null ||
                imageMessage.JpegThumbnail.Length == 0 ||
                !string.IsNullOrWhiteSpace(chatMessage.ThumbnailUri))
            {
                return false;
            }

            try
            {
                string thumbUri = await SaveCachedImageAsync(
                    imageMessage.JpegThumbnail.ToByteArray(),
                    mediaKeyId + "_thumb",
                    "image/jpeg");
                if (string.IsNullOrWhiteSpace(thumbUri))
                {
                    return false;
                }

                chatMessage.ThumbnailUri = thumbUri;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WhatsAppService] Image jpegThumbnail save failed for {messageId}: {ex.Message}");
                return false;
            }
        }

        private async Task<bool> TrySaveStickerPngThumbnailAsync(
            ChatMessage chatMessage,
            Message.Types.StickerMessage stickerMessage,
            string mediaKeyId,
            string messageId)
        {
            if (chatMessage == null ||
                stickerMessage == null ||
                stickerMessage.PngThumbnail == null ||
                stickerMessage.PngThumbnail.Length == 0 ||
                !string.IsNullOrWhiteSpace(chatMessage.ImageUri))
            {
                return false;
            }

            try
            {
                string thumbUri = await SaveCachedImageAsync(
                    stickerMessage.PngThumbnail.ToByteArray(),
                    mediaKeyId + "_thumb",
                    "image/png");
                if (string.IsNullOrWhiteSpace(thumbUri))
                {
                    return false;
                }

                chatMessage.ImageUri = thumbUri;
                chatMessage.IsStickerFailed = false;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WhatsAppService] Sticker thumbnail save failed for {messageId}: {ex.Message}");
                return false;
            }
        }

        private async Task RememberLiveAsync(string chatJid, ChatMessage message)
        {
            await _host.SaveMessageQuietAsync(chatJid, message);
            _catalog.Schedule();
            _messages()?.NotifyChatMessagesChanged(chatJid);
        }

        private Task<string> SaveCachedImageAsync(byte[] imageBytes, string fileBase, string mimeType)
        {
            return _cache.SaveAsync(
                MediaCacheKind.Image,
                fileBase,
                MediaFileExtensions.ForImage(mimeType),
                imageBytes);
        }
    }
}
