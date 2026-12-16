using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    public sealed class CallLogStoreTests : IDisposable
    {
        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task Entry_survives_a_new_store_over_the_same_folder()
        {
            var when = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            await new CallLogStore(_paths).UpsertAsync(Entry("C1", "a@s.whatsapp.net", CallEventChromeKind.Missed, when));

            IReadOnlyList<CallHistoryEntry> loaded = await new CallLogStore(_paths).LoadAllAsync();

            CallHistoryEntry entry = Assert.Single(loaded);
            Assert.Equal("C1", entry.CallId);
            Assert.Equal(CallEventChromeKind.Missed, entry.ChromeKind);
            Assert.Equal(when, entry.TimestampUtc);
            Assert.Equal(DateTimeKind.Utc, entry.TimestampUtc.Kind);
            Assert.True(File.Exists(Path.Combine(_paths.LocalFolderPath, "unison.db")));
        }

        [Fact]
        public async Task Chrome_update_replaces_the_row_and_drops_the_legacy_one()
        {
            string dbPath = Path.Combine(_paths.LocalFolderPath, "unison.db");
            var store = new CallLogStore(_paths);
            await store.InitializeAsync();
            using (var raw = new SQLiteConnection(dbPath))
            {
                raw.Execute(
                    "INSERT INTO call_log (Id, CallId, CanonicalJid, Direction, ChromeKind, IsVideo, DurationSeconds, TimestampUtc) VALUES (?, ?, ?, 1, 2, 0, 0, ?)",
                    "C2|2|b@s.whatsapp.net", "C2", "b@s.whatsapp.net", DateTime.UtcNow.Ticks);
            }

            DateTime when = DateTime.UtcNow;
            await store.UpsertAsync(Entry("C2", "b@s.whatsapp.net", CallEventChromeKind.Incoming, when));
            await store.UpsertAsync(Entry("C2", "b@s.whatsapp.net", CallEventChromeKind.Completed, when));

            CallHistoryEntry entry = Assert.Single(await store.LoadAllAsync());
            Assert.Equal(CallEventChromeKind.Completed, entry.ChromeKind);
        }

        [Fact]
        public async Task Entry_without_a_contact_is_ignored()
        {
            var store = new CallLogStore(_paths);

            await store.UpsertAsync(Entry("C3", " ", CallEventChromeKind.Missed, DateTime.UtcNow));

            Assert.Empty(await store.LoadAllAsync());
        }

        private static CallHistoryEntry Entry(string callId, string jid, CallEventChromeKind kind, DateTime when)
        {
            return new CallHistoryEntry
            {
                CallId = callId,
                CanonicalJid = jid,
                Direction = CallDirection.Incoming,
                ChromeKind = kind,
                TimestampUtc = when
            };
        }

        private sealed class TempAppData : IAppDataPaths, IDisposable
        {
            public TempAppData()
            {
                LocalFolderPath = Path.Combine(Path.GetTempPath(), "unison-db-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(LocalFolderPath);
            }

            public string LocalFolderPath { get; }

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
}
