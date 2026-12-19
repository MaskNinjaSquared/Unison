using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Platform file pickers without WinRT types leaking into Core.
    /// </summary>
    public interface IFilePicker
    {
        /// <summary>Returns local file path, or null if cancelled.</summary>
        Task<string> PickOpenImagePathAsync();

        /// <summary>Returns local file path where text was saved, or null if cancelled.</summary>
        Task<string> PickSaveTextFileAsync(string suggestedFileName, string content);

        /// <summary>
        /// Chat composer attach: image (optimized JPEG/PNG bytes) or audio file.
        /// Returns null if the user cancels.
        /// </summary>
        Task<PickedChatMedia> PickChatAttachmentAsync();

        /// <summary>
        /// Chat composer attach, pictures only (optimized JPEG/PNG bytes).
        /// Returns null if the user cancels.
        /// </summary>
        Task<PickedChatMedia> PickChatImageAsync();

        /// <summary>
        /// Chat composer attach, multiple pictures only (optimized JPEG/PNG bytes).
        /// Returns null if the user cancels.
        /// </summary>
        Task<IReadOnlyList<PickedChatMedia>> PickChatImagesAsync();

        /// <summary>
        /// Chat composer attach, audio only. Returns null if the user cancels.
        /// </summary>
        Task<PickedChatMedia> PickChatAudioAsync();

        /// <summary>
        /// Chat composer attach, document types only (PDF / office / archive / text).
        /// Returns null if the user cancels.
        /// </summary>
        Task<PickedChatMedia> PickChatDocumentAsync();

        /// <summary>
        /// Status video (.mp4 / .mov / .3gp) with duration, display size and a JPEG thumbnail.
        /// A clip over <see cref="Helpers.StatusVideoLimits"/> comes back with metadata only
        /// (<see cref="PickedChatMedia.Bytes"/> null) so the caller can explain the refusal.
        /// Returns null if the user cancels.
        /// </summary>
        Task<PickedChatMedia> PickStatusVideoAsync();

        /// <summary>
        /// Saves a local cached image (<c>ms-appdata</c> / path) via FileSavePicker.
        /// Returns the destination path, or null if cancelled.
        /// </summary>
        Task<string> PickSaveLocalImageAsync(string sourceUriOrPath, string suggestedFileName);

        /// <summary>
        /// Saves any local cached file (document/audio/…) via FileSavePicker.
        /// Returns the destination path, or null if cancelled.
        /// </summary>
        Task<string> PickSaveLocalFileAsync(
            string sourceUriOrPath,
            string suggestedFileName,
            string mimeType = null);
    }
}
