using System;
using System.IO;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Contracts;

namespace Unison.Persistence
{
    /// <summary>
    /// The one SQLite file every store opens. Writers share sqlite-net's default pool
    /// slot; chat-open reads use a second slot so a catalogue persist cannot queue them.
    /// WAL lets those readers proceed while a write transaction is open.
    /// </summary>
    public static class UnisonDatabase
    {
        public const string FileName = "unison.db";

        /// <summary>Matches the reader busy wait on the companion phone client.</summary>
        public const int BusyTimeoutMs = 2000;

        public static string PathIn(IAppDataPaths paths)
        {
            if (paths == null)
            {
                throw new ArgumentNullException(nameof(paths));
            }

            return Path.Combine(paths.LocalFolderPath, FileName);
        }

        public static SQLiteAsyncConnection OpenWriter(string dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                throw new ArgumentNullException(nameof(dbPath));
            }

            SQLitePCL.Batteries.Init();
            return new SQLiteAsyncConnection(dbPath);
        }

        /// <summary>
        /// Distinct open flags so this handle is not the writer pool entry.
        /// Read-write (not read-only): WAL readers still need the -shm file.
        /// </summary>
        public static SQLiteAsyncConnection OpenReader(string dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                throw new ArgumentNullException(nameof(dbPath));
            }

            SQLitePCL.Batteries.Init();
            SQLiteOpenFlags flags = SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.NoMutex;
            return new SQLiteAsyncConnection(dbPath, flags, storeDateTimeAsTicks: true);
        }

        public static async Task PrepareWriterAsync(SQLiteAsyncConnection connection)
        {
            if (connection == null)
            {
                throw new ArgumentNullException(nameof(connection));
            }

            await ApplySharedPragmasAsync(connection).ConfigureAwait(false);
        }

        public static async Task PrepareReaderAsync(SQLiteAsyncConnection connection)
        {
            if (connection == null)
            {
                throw new ArgumentNullException(nameof(connection));
            }

            await ApplySharedPragmasAsync(connection).ConfigureAwait(false);
            // PRAGMA statements return a row; ExecuteAsync treats that as "not an error".
            await connection.ExecuteScalarAsync<int>("PRAGMA query_only=ON").ConfigureAwait(false);
        }

        private static async Task ApplySharedPragmasAsync(SQLiteAsyncConnection connection)
        {
            await connection.ExecuteScalarAsync<string>("PRAGMA journal_mode=WAL").ConfigureAwait(false);
            await connection.ExecuteScalarAsync<int>("PRAGMA busy_timeout=" + BusyTimeoutMs).ConfigureAwait(false);
            await connection.ExecuteScalarAsync<int>("PRAGMA synchronous=NORMAL").ConfigureAwait(false);
        }
    }
}
