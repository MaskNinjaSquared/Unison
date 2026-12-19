using System;

namespace Unison.Core.Exceptions
{
    /// <summary>
    /// Domain / UX failures that the ViewModel can map to a simple dialog
    /// without crashing the app.
    /// </summary>
    public abstract class UnisonUserException : Exception
    {
        protected UnisonUserException(
            string resourceKey,
            string fallbackMessage,
            string technicalMessage = null,
            Exception innerException = null)
            : base(technicalMessage ?? fallbackMessage, innerException)
        {
            ResourceKey = resourceKey ?? string.Empty;
            FallbackMessage = fallbackMessage ?? string.Empty;
        }

        /// <summary>LocalizedStrings key (e.g. ChatDetail_TextSendFailed).</summary>
        public string ResourceKey { get; }

        /// <summary>English fallback when the resource is missing.</summary>
        public string FallbackMessage { get; }
    }

    /// <summary>Failed to send a text chat message.</summary>
    public sealed class TextSendException : UnisonUserException
    {
        public TextSendException(string technicalMessage = null, Exception innerException = null)
            : base(
                "ChatDetail_TextSendFailed",
                "Could not send the message.",
                technicalMessage,
                innerException)
        {
        }
    }

    /// <summary>Failed to send an image attachment.</summary>
    public sealed class ImageSendException : UnisonUserException
    {
        public ImageSendException(string technicalMessage = null, Exception innerException = null)
            : base(
                "ChatDetail_ImageSendFailed",
                "Could not send the image.",
                technicalMessage,
                innerException)
        {
        }
    }

    /// <summary>Failed to send audio / voice note.</summary>
    public sealed class AudioSendException : UnisonUserException
    {
        public AudioSendException(string technicalMessage = null, Exception innerException = null)
            : base(
                "ChatDetail_AudioSendFailed",
                "Could not send the audio.",
                technicalMessage,
                innerException)
        {
        }
    }

    /// <summary>Failed to send a generic chat attachment.</summary>
    public sealed class AttachmentSendException : UnisonUserException
    {
        public AttachmentSendException(string technicalMessage = null, Exception innerException = null)
            : base(
                "ChatDetail_AttachSendFailed",
                "Could not send the file.",
                technicalMessage,
                innerException)
        {
        }
    }

    /// <summary>Failed to edit a sent message, or its edit window has closed.</summary>
    public sealed class MessageEditException : UnisonUserException
    {
        private MessageEditException(string resourceKey, string fallback, string technicalMessage, Exception innerException)
            : base(resourceKey, fallback, technicalMessage, innerException)
        {
        }

        public static MessageEditException SendFailed(string technicalMessage = null, Exception innerException = null) =>
            new MessageEditException(
                "ChatDetail_EditSendFailed",
                "Could not edit the message.",
                technicalMessage,
                innerException);

        public static MessageEditException WindowExpired() =>
            new MessageEditException(
                "ChatDetail_EditWindowExpired",
                "This message can no longer be edited.",
                null,
                null);
    }

    /// <summary>A sticker could not be created from the picked file, or could not be sent.</summary>
    public sealed class StickerException : UnisonUserException
    {
        private StickerException(string resourceKey, string fallback, string technicalMessage, Exception innerException)
            : base(resourceKey, fallback, technicalMessage, innerException)
        {
        }

        /// <summary>A JPG / PNG was picked but the device has no WebP encoder.</summary>
        public static StickerException EncoderUnavailable(string technicalMessage = null, Exception innerException = null) =>
            new StickerException(
                "ChatDetail_StickerEncoderUnavailable",
                "This device cannot convert JPG or PNG images into stickers. Pick a WebP image instead.",
                technicalMessage,
                innerException);

        public static StickerException CreateFailed(string technicalMessage = null, Exception innerException = null) =>
            new StickerException(
                "ChatDetail_StickerCreateFailed",
                "Could not create the sticker from this file.",
                technicalMessage,
                innerException);

        public static StickerException SendFailed(string technicalMessage = null, Exception innerException = null) =>
            new StickerException(
                "ChatDetail_StickerSendFailed",
                "Could not send the sticker.",
                technicalMessage,
                innerException);
    }
}
