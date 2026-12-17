using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Second renditions of an attachment already in <see cref="IMediaCache"/>: a PNG when the
    /// OS has no WebP codec, a playable audio file when it will not play Opus, a first-frame
    /// video poster. The original always stays on disk; these are additions.
    /// </summary>
    public interface IMediaDerivation
    {
        /// <summary>True when the platform decodes WebP itself, so no PNG sibling is needed.</summary>
        bool CanDecodeWebP { get; }

        /// <summary>A PNG sibling of a WebP payload, named <c>{fileBase}_display</c>; null when it cannot be built.</summary>
        Task<string> EnsurePngDisplayCopyAsync(byte[] imageBytes, string fileBase);

        /// <summary>The URI a row should show: the original, or its PNG sibling when WebP cannot be decoded.</summary>
        Task<string> RepairWebPForDisplayAsync(string uri);

        /// <summary>A rendition the platform can play; the original when it already plays or none could be built.</summary>
        Task<PlayableAudioFile> EnsurePlayableAsync(string mimeType, string sourceUri, string messageId);

        /// <summary>First-frame JPEG for the bubble; null when it cannot be built.</summary>
        Task<string> TryCreateVideoPosterAsync(string videoUri, string fileBase);
    }
}
