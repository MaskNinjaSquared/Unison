using System;
using Proto;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>
    /// Copies media key / path / URL from a history envelope onto SQLite rows.
    /// Thumbnails stay as raw bytes (<see cref="IHistoryMediaFields.MediaThumbnailJpeg"/>);
    /// the host materializes them to disk before persist.
    /// </summary>
    public static class HistoryMediaFiller
    {
        public static void Apply(IHistoryMediaFields target, WebMessageInfo info)
        {
            if (target == null)
            {
                return;
            }

            Message msg = HistorySyncContentFilter.Unwrap(info?.Message);
            if (msg == null)
            {
                return;
            }

            if (msg.StickerMessage != null)
            {
                var sticker = msg.StickerMessage;
                target.MediaUrl = NullIfEmpty(sticker.Url);
                target.MediaDirectPath = NullIfEmpty(sticker.DirectPath);
                target.MediaKeyBase64 = ToBase64(sticker.MediaKey);
                target.MediaFileEncSha256Base64 = ToBase64(sticker.FileEncSha256);
                target.MediaMimeType = NullIfEmpty(sticker.Mimetype);
                target.MediaThumbnailJpeg = ToBytes(sticker.PngThumbnail);
                ApplyLength(target, sticker.HasFileLength, sticker.FileLength);
                return;
            }

            if (msg.ImageMessage != null)
            {
                var image = msg.ImageMessage;
                target.MediaUrl = NullIfEmpty(image.Url);
                target.MediaDirectPath = NullIfEmpty(image.DirectPath);
                target.MediaKeyBase64 = ToBase64(image.MediaKey);
                target.MediaFileEncSha256Base64 = ToBase64(image.FileEncSha256);
                target.MediaMimeType = NullIfEmpty(image.Mimetype);
                target.MediaThumbnailJpeg = ToBytes(image.JpegThumbnail);
                ApplyLength(target, image.HasFileLength, image.FileLength);
                return;
            }

            // Baileys treats ptvMessage as videoMessage (same VideoMessage proto).
            Proto.Message.Types.VideoMessage video = msg.VideoMessage ?? msg.PtvMessage;
            if (video != null)
            {
                target.MediaUrl = NullIfEmpty(video.Url);
                target.MediaDirectPath = NullIfEmpty(video.DirectPath);
                target.MediaKeyBase64 = ToBase64(video.MediaKey);
                target.MediaFileEncSha256Base64 = ToBase64(video.FileEncSha256);
                target.MediaMimeType = NullIfEmpty(video.Mimetype);
                target.MediaDurationSeconds = video.Seconds;
                target.MediaThumbnailJpeg = ToBytes(video.JpegThumbnail);
                target.IsAnimated = video.GifPlayback;
                ApplyLength(target, video.HasFileLength, video.FileLength);
                return;
            }

            if (msg.AudioMessage != null)
            {
                var audio = msg.AudioMessage;
                target.MediaUrl = NullIfEmpty(audio.Url);
                target.MediaDirectPath = NullIfEmpty(audio.DirectPath);
                target.MediaKeyBase64 = ToBase64(audio.MediaKey);
                target.MediaFileEncSha256Base64 = ToBase64(audio.FileEncSha256);
                target.MediaMimeType = NullIfEmpty(audio.Mimetype);
                target.MediaDurationSeconds = audio.Seconds;
                target.IsVoiceNote = audio.Ptt;
                ApplyLength(target, audio.HasFileLength, audio.FileLength);
                return;
            }

            Proto.Message.Types.DocumentMessage document = msg.DocumentMessage
                ?? msg.DocumentWithCaptionMessage?.Message?.DocumentMessage;
            if (document != null)
            {
                target.MediaUrl = NullIfEmpty(document.Url);
                target.MediaDirectPath = NullIfEmpty(document.DirectPath);
                target.MediaKeyBase64 = ToBase64(document.MediaKey);
                target.MediaFileEncSha256Base64 = ToBase64(document.FileEncSha256);
                target.MediaMimeType = NullIfEmpty(document.Mimetype);
                target.MediaFileName = NullIfEmpty(document.FileName);
                ApplyLength(target, document.HasFileLength, document.FileLength);

                target.MediaThumbnailJpeg = ToBytes(document.JpegThumbnail);
                return;
            }

            if (msg.LocationMessage != null)
            {
                var loc = msg.LocationMessage;
                if (loc.HasDegreesLatitude || loc.HasDegreesLongitude)
                {
                    target.MediaUrl = LocationGeoCodec.Encode(loc.DegreesLatitude, loc.DegreesLongitude);
                }

                target.MediaDirectPath = NullIfEmpty(loc.Address);
                target.MediaFileName = NullIfEmpty(loc.Name);
                target.MediaThumbnailJpeg = ToBytes(loc.JpegThumbnail);
                return;
            }

            if (msg.LiveLocationMessage != null)
            {
                var live = msg.LiveLocationMessage;
                if (live.HasDegreesLatitude || live.HasDegreesLongitude)
                {
                    target.MediaUrl = LocationGeoCodec.Encode(live.DegreesLatitude, live.DegreesLongitude);
                }

                target.MediaFileName = NullIfEmpty(live.Caption);
                target.MediaThumbnailJpeg = ToBytes(live.JpegThumbnail);
            }
        }

        private static void ApplyLength(IHistoryMediaFields target, bool hasLength, ulong length)
        {
            if (!hasLength || length == 0)
            {
                return;
            }

            target.MediaFileLengthBytes = length > (ulong)long.MaxValue
                ? long.MaxValue
                : (long)length;
        }

        private static byte[] ToBytes(Google.Protobuf.ByteString bytes)
        {
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            return bytes.ToByteArray();
        }

        private static string ToBase64(Google.Protobuf.ByteString bytes)
        {
            byte[] raw = ToBytes(bytes);
            return raw == null ? null : Convert.ToBase64String(raw);
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
