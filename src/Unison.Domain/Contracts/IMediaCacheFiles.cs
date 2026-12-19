namespace Unison.Core.Contracts
{
    /// <summary>
    /// File-system view of the <see cref="IMediaCache"/> folders, for batches that write many
    /// small files with <c>System.IO</c> on a worker thread (history thumbnails).
    /// </summary>
    public interface IMediaCacheFiles
    {
        /// <summary>Absolute path of the folder that holds <paramref name="kind"/>.</summary>
        string LocalFolderPath(MediaCacheKind kind);

        /// <summary>The URI a row stores for <paramref name="fileName"/> in that folder.</summary>
        string UriFor(MediaCacheKind kind, string fileName);
    }
}
