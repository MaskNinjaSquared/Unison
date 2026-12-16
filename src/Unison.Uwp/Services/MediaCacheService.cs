// =============================================================================
// MediaCacheService
//
// LocalFolder/MediaCache/{Images,Audio,Documents,Video,VideoPosters}. Extracted
// from WhatsAppService.Media, where the two-line "open MediaCache, then open the
// subfolder" dance and the matching ms-appdata URI were written out by hand at
// every save and every lookup.
//
// File names are derived from the message id, which is why saving is idempotent
// and why a redownload of the same attachment can be skipped rather than paid
// for twice.
// =============================================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Windows.Storage;

namespace Unison.Uwp.Services
{
    public sealed class MediaCacheService : IMediaCache, IMediaCacheFiles
    {
        private const string RootFolderName = "MediaCache";
        private const string UriPrefix = "ms-appdata:///local/" + RootFolderName + "/";

        /// <summary>
        /// StorageFile names reject the path and base64url characters that message ids are full
        /// of. The cap is for the filesystem, not for uniqueness: ids are far shorter than this,
        /// and anything longer is not an id.
        /// </summary>
        private const int MaxFileBaseLength = 80;

        public async Task<string> SaveAsync(
            MediaCacheKind kind,
            string fileBase,
            string extension,
            byte[] bytes,
            bool reuseExisting = true,
            CancellationToken token = default(CancellationToken))
        {
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            try
            {
                string fileName = BuildFileName(fileBase, extension);
                StorageFolder folder = await OpenFolderAsync(kind).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                if (!reuseExisting || await folder.TryGetItemAsync(fileName) == null)
                {
                    StorageFile file = await folder.CreateFileAsync(
                        fileName,
                        CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteBytesAsync(file, bytes);
                }

                return BuildUri(kind, fileName);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MediaCacheService] Save failed ({kind}): {ex.Message}");
                return null;
            }
        }

        public async Task<string> TryGetUriAsync(MediaCacheKind kind, string fileBase, string extension)
        {
            try
            {
                string fileName = BuildFileName(fileBase, extension);
                StorageFolder folder = await OpenFolderAsync(kind).ConfigureAwait(false);
                if (await folder.TryGetItemAsync(fileName) is StorageFile existing)
                {
                    // Existing is not the same as usable. A write interrupted by the app being
                    // suspended - which on Mobile is routine - leaves an empty file behind, and
                    // answering with it would serve that emptiness forever.
                    var properties = await existing.GetBasicPropertiesAsync();
                    if (properties.Size > 0)
                    {
                        return BuildUri(kind, fileName);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MediaCacheService] Lookup failed ({kind}): {ex.Message}");
            }

            return null;
        }

        public async Task<byte[]> TryReadAsync(string cacheUri)
        {
            if (string.IsNullOrWhiteSpace(cacheUri))
            {
                return null;
            }

            try
            {
                StorageFile file = await StorageFile.GetFileFromApplicationUriAsync(new Uri(cacheUri));
                var buffer = await FileIO.ReadBufferAsync(file);
                return buffer.ToArray();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MediaCacheService] Read failed: " + ex.Message);
                return null;
            }
        }

        /// <inheritdoc />
        public async Task<long?> TryGetLengthBytesAsync(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri))
            {
                return null;
            }

            try
            {
                StorageFile file = null;
                string trimmed = uri.Trim();
                if (trimmed.StartsWith("ms-appdata:", StringComparison.OrdinalIgnoreCase))
                {
                    file = await StorageFile.GetFileFromApplicationUriAsync(new Uri(trimmed));
                }
                else if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    file = await StorageFile.GetFileFromPathAsync(new Uri(trimmed).LocalPath);
                }
                else if (Path.IsPathRooted(trimmed))
                {
                    file = await StorageFile.GetFileFromPathAsync(trimmed);
                }

                if (file == null)
                {
                    return null;
                }

                var props = await file.GetBasicPropertiesAsync();
                if (props == null || props.Size == 0)
                {
                    return null;
                }

                return props.Size > long.MaxValue ? long.MaxValue : (long)props.Size;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MediaCacheService] Length failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// The folder for the one caller that cannot hand over bytes: the audio transcoder encodes
        /// into a <see cref="StorageFile"/> it is given, so it creates its own destination here.
        /// </summary>
        internal Task<StorageFolder> GetFolderAsync(MediaCacheKind kind) => OpenFolderAsync(kind);

        public string SanitizeFileBase(string fileBase) =>
            string.IsNullOrWhiteSpace(fileBase) ? Guid.NewGuid().ToString("N") : Sanitize(fileBase);

        internal string BuildUri(MediaCacheKind kind, string fileName) => UriFor(kind, fileName);

        internal static string UriFor(MediaCacheKind kind, string fileName) =>
            UriPrefix + SubfolderName(kind) + "/" + fileName;

        /// <summary>
        /// The folder as a file-system path, for the history thumbnail batch: it writes hundreds of
        /// small files per lot with <c>System.IO</c> on a worker thread, and a StorageFile round trip
        /// per thumb would stall the history sync that awaits it on Mobile.
        /// </summary>
        internal static string LocalFolderPath(MediaCacheKind kind) =>
            Path.Combine(ApplicationData.Current.LocalFolder.Path, RootFolderName, SubfolderName(kind));

        string IMediaCacheFiles.LocalFolderPath(MediaCacheKind kind) => LocalFolderPath(kind);

        string IMediaCacheFiles.UriFor(MediaCacheKind kind, string fileName) => UriFor(kind, fileName);

        internal string BuildFileName(string fileBase, string extension) =>
            SanitizeFileBase(fileBase) + (extension ?? string.Empty);

        private static async Task<StorageFolder> OpenFolderAsync(MediaCacheKind kind)
        {
            StorageFolder root = await ApplicationData.Current.LocalFolder
                .CreateFolderAsync(RootFolderName, CreationCollisionOption.OpenIfExists);
            return await root.CreateFolderAsync(
                SubfolderName(kind),
                CreationCollisionOption.OpenIfExists);
        }

        private static string SubfolderName(MediaCacheKind kind)
        {
            switch (kind)
            {
                case MediaCacheKind.Image: return "Images";
                case MediaCacheKind.Audio: return "Audio";
                case MediaCacheKind.Document: return "Documents";
                case MediaCacheKind.Video: return "Video";
                case MediaCacheKind.VideoPoster: return "VideoPosters";
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static string Sanitize(string fileBase)
        {
            var chars = fileBase.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                {
                    chars[i] = '_';
                }
            }

            string sanitized = new string(chars);
            return sanitized.Length > MaxFileBaseLength
                ? sanitized.Substring(0, MaxFileBaseLength)
                : sanitized;
        }
    }
}
