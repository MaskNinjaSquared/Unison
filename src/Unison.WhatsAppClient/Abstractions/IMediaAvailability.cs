using System.Threading.Tasks;
using Proto;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Abstractions
{
    /// <summary>
    /// On-demand download / hydrate of message media the user opened. WinRT file work and
    /// the download gate stay in the UWP adapter — MessageFacade only awaits this port.
    /// </summary>
    public interface IMediaAvailability
    {
        Task<string> EnsureAudioAsync(ChatMessage message);

        Task<string> EnsureImageAsync(ChatMessage message);

        Task<string> EnsureVideoAsync(ChatMessage message);

        Task<string> EnsureDocumentAsync(ChatMessage message);

        void PrepareLocalPlaybackInBackground(ChatMessage message);

        Task HydrateImageAsync(
            ChatMessage message,
            Message.Types.ImageMessage image,
            string messageId,
            string chatJid);

        Task HydrateStickerAsync(
            ChatMessage message,
            Message.Types.StickerMessage sticker,
            string messageId,
            string chatJid);

        /// <summary>
        /// Materialize the embedded video/GIF jpegThumbnail into <see cref="ChatMessage.VideoPosterUri"/>.
        /// Does not download the MP4 — that stays on <see cref="EnsureVideoAsync"/>.
        /// </summary>
        Task HydrateVideoAsync(
            ChatMessage message,
            Message.Types.VideoMessage video,
            string messageId,
            string chatJid);
    }
}
