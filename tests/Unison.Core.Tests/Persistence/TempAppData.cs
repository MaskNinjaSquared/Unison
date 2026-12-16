using System;
using System.IO;
using SQLite;
using Unison.Core.Contracts;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>A throwaway local folder holding its own unison.db.</summary>
    internal sealed class TempAppData : IAppDataPaths, IDisposable
    {
        /// <summary>
        /// sqlite-net's connection pool is process-wide and <see cref="Dispose"/> resets it, so
        /// store tests must not run in parallel.
        /// </summary>
        public const string Collection = "unison.db";

        public TempAppData()
        {
            LocalFolderPath = Path.Combine(Path.GetTempPath(), "unison-db-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(LocalFolderPath);
        }

        public string LocalFolderPath { get; }

        public string DatabasePath => Path.Combine(LocalFolderPath, "unison.db");

        public void Dispose()
        {
            SQLiteAsyncConnection.ResetPool();
            try
            {
                Directory.Delete(LocalFolderPath, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
