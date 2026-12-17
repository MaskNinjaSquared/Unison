using System.Threading.Tasks;
using Unison.Core.Helpers;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Picks (or builds) one sticker to send. The WinRT file picker, bitmap decoding and the
    /// native WebP encoder live in the UWP adapter.
    /// </summary>
    public interface IStickerPicker
    {
        /// <summary>
        /// Lets the user choose a WebP, or a JPG / PNG that is converted to WebP. Returns null
        /// when the user cancels.
        /// </summary>
        /// <exception cref="Unison.Core.Exceptions.StickerException">
        /// The file could not be turned into a sticker (unreadable, or a JPG / PNG on a device
        /// whose WebP encoder is missing).
        /// </exception>
        Task<StickerShare> PickOrCreateAsync();
    }
}
