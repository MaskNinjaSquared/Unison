// =============================================================================
// IncomingMediaHydration
//
// Which media arms of an incoming MessageRenderInfo should start downloading
// beside the pump. Offline and live used to spell the same two ifs twice in
// different order; one plan keeps them aligned. Video/GIF arms only materialize
// the embedded jpegThumbnail poster — full MP4 stays on EnsureVideoAsync.
// =============================================================================
using Proto;
using Unison.Core.Helpers;

namespace Unison.WhatsAppClient.Helpers
{
    public readonly struct IncomingMediaHydrationPlan
    {
        public IncomingMediaHydrationPlan(
            Message.Types.StickerMessage sticker,
            Message.Types.ImageMessage image,
            Message.Types.VideoMessage video)
        {
            Sticker = sticker;
            Image = image;
            Video = video;
        }

        public Message.Types.StickerMessage Sticker { get; }
        public Message.Types.ImageMessage Image { get; }
        public Message.Types.VideoMessage Video { get; }

        public bool HasSticker => Sticker != null;
        public bool HasImage => Image != null;
        public bool HasVideo => Video != null;
        public bool HasAny => HasSticker || HasImage || HasVideo;

        public static IncomingMediaHydrationPlan From(MessageRenderInfo renderInfo)
        {
            if (renderInfo == null)
            {
                return default(IncomingMediaHydrationPlan);
            }

            Message.Types.StickerMessage sticker = renderInfo.IsSticker
                ? renderInfo.StickerMessage
                : null;
            Message.Types.ImageMessage image = renderInfo.IsImage
                ? renderInfo.ImageMessage
                : null;
            Message.Types.VideoMessage video = (renderInfo.IsVideo || renderInfo.IsGif)
                ? renderInfo.VideoMessage
                : null;

            return new IncomingMediaHydrationPlan(sticker, image, video);
        }
    }
}
