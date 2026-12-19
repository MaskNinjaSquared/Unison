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
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class MediaCacheService : IMediaCache, IMediaCacheFiles
    {
        private const string RootFolderName = "MediaCache";
        private const string UriPrefix = "ms-appdata:///local/" + RootFolderName + "/";
        private const string LocalUriRoot = "ms-appdata:///local/";

        /// <summary>
        /// StorageFile names reject the path and base64url characters that message ids are full
        /// of. The cap is for the filesystem, not for uniqueness: ids are far shorter than this,
        /// and anything longer is not an id.
        /// </summary>
        private const int MaxFileBaseLength = 80;

        private readonly string _localFolderPath;
        private readonly string _rootPath;

        public MediaCacheService(IAppDataPaths paths)
        {
            if (paths == null)
            {
                throw new ArgumentNullException(nameof(paths));
            }

            _localFolderPath = paths.LocalFolderPath;
            _rootPath = Path.Combine(_localFolderPath, RootFolderName);
        }

        public Task<string> SaveAsync(
            MediaCacheKind kind,
            string fileBase,
            string extension,
            byte[] bytes,
            bool reuseExisting = true,
            CancellationToken token = default(CancellationToken))
        {
            if (bytes == null || bytes.Length == 0)
            {
                return Task.FromResult<string>(null);
            }

            try
            {
                string fileName = BuildFileName(fileBase, extension);
                string folder = EnsureFolder(kind);
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, fileName);

                if (!reuseExisting || !File.Exists(path))
                {
                    File.WriteAllBytes(path, bytes);
                }

                return Task.FromResult(BuildUri(kind, fileName));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MediaCacheService] Save failed ({kind}): {ex.Message}");
                return Task.FromResult<string>(null);
            }
        }

        public Task<string> TryGetUriAsync(MediaCacheKind kind, string fileBase, string extension)
        {
            try
            {
                string fileName = BuildFileName(fileBase, extension);
                string path = Path.Combine(FolderPath(kind), fileName);
                // Existing is not the same as usable. A write interrupted by the app being
                // suspended - which on Mobile is routine - leaves an empty file behind, and
                // answering with it would serve that emptiness forever.
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    return Task.FromResult(BuildUri(kind, fileName));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MediaCacheService] Lookup failed ({kind}): {ex.Message}");
            }

            return Task.FromResult<string>(null);
        }

        public Task<byte[]> TryReadAsync(string cacheUri)
        {
            if (string.IsNullOrWhiteSpace(cacheUri))
            {
                return Task.FromResult<byte[]>(null);
            }

            try
            {
                string path = TryResolvePath(cacheUri);
                if (path == null || !File.Exists(path))
                {
                    return Task.FromResult<byte[]>(null);
                }

                return Task.FromResult(File.ReadAllBytes(path));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MediaCacheService] Read failed: " + ex.Message);
                return Task.FromResult<byte[]>(null);
            }
        }

        /// <inheritdoc />
        public Task<long?> TryGetLengthBytesAsync(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri))
            {
                return Task.FromResult<long?>(null);
            }

            try
            {
                string path = TryResolvePath(uri);
                if (path == null || !File.Exists(path))
                {
                    return Task.FromResult<long?>(null);
                }

                long size = new FileInfo(path).Length;
                if (size == 0)
                {
                    return Task.FromResult<long?>(null);
                }

                return Task.FromResult<long?>(size);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MediaCacheService] Length failed: " + ex.Message);
                return Task.FromResult<long?>(null);
            }
        }

        public string SanitizeFileBase(string fileBase) =>
            string.IsNullOrWhiteSpace(fileBase) ? Guid.NewGuid().ToString("N") : Sanitize(fileBase);

        public string BuildUri(MediaCacheKind kind, string fileName) => UriFor(kind, fileName);

        public string UriFor(MediaCacheKind kind, string fileName) =>
            UriPrefix + SubfolderName(kind) + "/" + fileName;

        /// <summary>
        /// The folder as a file-system path, for the history thumbnail batch and the UWP
        /// audio transcoder (which still opens a StorageFolder from this path).
        /// </summary>
        public string LocalFolderPath(MediaCacheKind kind) => EnsureFolder(kind);

        public string BuildFileName(string fileBase, string extension) =>
            SanitizeFileBase(fileBase) + (extension ?? string.Empty);

        private string EnsureFolder(MediaCacheKind kind)
        {
            string folder = FolderPath(kind);
            Directory.CreateDirectory(folder);
            return folder;
        }

        private string FolderPath(MediaCacheKind kind) =>
            Path.Combine(_rootPath, SubfolderName(kind));

        private string TryResolvePath(string uri)
        {
            string trimmed = uri.Trim();
            if (trimmed.StartsWith(LocalUriRoot, StringComparison.OrdinalIgnoreCase))
            {
                string relative = trimmed.Substring(LocalUriRoot.Length)
                    .Replace('/', Path.DirectorySeparatorChar);
                return Path.Combine(_localFolderPath, relative);
            }

            if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return new Uri(trimmed).LocalPath;
            }

            if (Path.IsPathRooted(trimmed))
            {
                return trimmed;
            }

            return null;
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
