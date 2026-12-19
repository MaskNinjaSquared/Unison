using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>
    /// A database written by an older build: the table exists without the columns a store adds
    /// on init. Opening the store must add them, keep the row and stay idempotent.
    /// </summary>
    [Collection(TempAppData.Collection)]
    public sealed class SchemaMigrationTests : IDisposable
    {
        private const string Chat = "5511999999999@s.whatsapp.net";

        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task History_message_gains_new_columns_drops_thumbnail_and_keeps_body()
        {
            string[] added =
            {
                "IsRead", "IsAnimated", "IsEdited", "flag_deleted",
                "LocalMediaBatchId", "LocalMediaBatchIndex", "LocalMediaBatchCount"
            };
            await CreateLegacyTableAsync(
                p => new HistoryMessageStore(p).InitializeAsync(),
                "history_message",
                added,
                "\"MediaThumbnailBase64\" varchar",
                "INSERT INTO history_message (Id, ChatJid, MessageId, Body, TimestampUtc, MediaThumbnailBase64) VALUES (?, ?, ?, ?, ?, ?)",
                Chat + "\u001f" + "m1", Chat, "m1", "olá", DateTime.UtcNow.Ticks, "AAAA");

            HistoryMessage message = await new HistoryMessageStore(_paths).GetAsync(Chat, "m1");
            await new HistoryMessageStore(_paths).InitializeAsync();

            Assert.NotNull(message);
            Assert.Equal("olá", message.Body);
            List<string> columns = ColumnNames("history_message");
            Assert.All(added, name => Assert.Contains(name, columns, StringComparer.OrdinalIgnoreCase));
            Assert.DoesNotContain("MediaThumbnailBase64", columns, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task History_status_gains_is_viewed_and_keeps_active_row()
        {
            await CreateLegacyTableAsync(
                p => new HistoryStatusStore(p).InitializeAsync(),
                "history_status",
                new[] { "IsViewed" },
                "\"MediaThumbnailBase64\" varchar",
                "INSERT INTO history_status (Id, AuthorJid, MessageId, Body, TimestampUtc, ExpiresAtUtc) VALUES (?, ?, ?, ?, ?, ?)",
                Chat + "|s1", Chat, "s1", "status", DateTime.UtcNow.Ticks, DateTime.UtcNow.AddDays(1).Ticks);

            IReadOnlyList<HistoryStatus> active = await new HistoryStatusStore(_paths).GetActiveAsync();

            HistoryStatus status = Assert.Single(active);
            Assert.Equal("status", status.Body);
            Assert.False(status.IsViewed);
            Assert.Contains("IsViewed", ColumnNames("history_status"), StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("MediaThumbnailBase64", ColumnNames("history_status"), StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task Chat_gains_optional_columns_and_keeps_local_state()
        {
            string[] added =
            {
                "PinnedTimestamp", "ChannelRole", "GroupDescription", "GroupDescriptionId",
                "BackgroundKind", "BackgroundPath", "BackgroundSolidColorHex"
            };
            await CreateLegacyTableAsync(
                p => new ChatStore(p).InitializeAsync(),
                "Chat",
                added,
                null,
                "INSERT INTO Chat (Jid, IsFavorite) VALUES (?, ?)",
                Chat, 1);

            ChatLocalState state = await new ChatStore(_paths).GetAsync(Chat);
            await new ChatStore(_paths).InitializeAsync();

            Assert.NotNull(state);
            Assert.True(state.IsFavorite);
            Assert.All(added, name => Assert.Contains(name, ColumnNames("Chat"), StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task Chat_preview_gains_new_columns_and_keeps_name()
        {
            string[] added =
            {
                "LastMessageId", "DeletedAtUtc", "Status", "IsCommunityAnnounce",
                "IsCommunityParent", "LinkedParentJid", "HasCitation"
            };
            await CreateLegacyTableAsync(
                p => new HistoryChatPreviewStore(p).InitializeAsync(),
                "history_chat_preview",
                added,
                null,
                "INSERT INTO history_chat_preview (Jid, Name, LastMessage) VALUES (?, ?, ?)",
                Chat, "Ana", "oi");

            HistoryChatPreview preview = await new HistoryChatPreviewStore(_paths).TryGetAsync(Chat);
            await new HistoryChatPreviewStore(_paths).InitializeAsync();

            Assert.NotNull(preview);
            Assert.Equal("Ana", preview.Name);
            Assert.All(added, name => Assert.Contains(name, ColumnNames("history_chat_preview"), StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task Call_log_gains_duration_and_keeps_entry()
        {
            await CreateLegacyTableAsync(
                p => new CallLogStore(p).LoadAllAsync(),
                "call_log",
                new[] { "DurationSeconds" },
                null,
                "INSERT INTO call_log (Id, CallId, CanonicalJid, ChromeKind, TimestampUtc) VALUES (?, ?, ?, ?, ?)",
                "C1|" + Chat, "C1", Chat, (int)CallEventChromeKind.Missed, DateTime.UtcNow.Ticks);

            IReadOnlyList<CallHistoryEntry> entries = await new CallLogStore(_paths).LoadAllAsync();

            CallHistoryEntry entry = Assert.Single(entries);
            Assert.Equal("C1", entry.CallId);
            Assert.Equal(0, entry.DurationSeconds);
            Assert.Contains("DurationSeconds", ColumnNames("call_log"), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Takes the current shape of <paramref name="table"/> from a scratch database, then
        /// writes it to this test's database without <paramref name="missing"/> (plus an optional
        /// legacy column) and inserts one row.
        /// </summary>
        private async Task CreateLegacyTableAsync(
            Func<IAppDataPaths, Task> open,
            string table,
            IReadOnlyCollection<string> missing,
            string legacyColumn,
            string insertSql,
            params object[] args)
        {
            List<TableColumn> current;
            using (var scratch = new TempAppData())
            {
                await open(scratch);
                current = Columns(scratch.DatabasePath, table);
            }

            Assert.All(missing, name => Assert.Contains(current, c => string.Equals(c.name, name, StringComparison.OrdinalIgnoreCase)));

            var definitions = current
                .Where(c => !missing.Contains(c.name, StringComparer.OrdinalIgnoreCase))
                .Select(Declare)
                .ToList();
            if (legacyColumn != null)
            {
                definitions.Add(legacyColumn);
            }

            SQLitePCL.Batteries.Init();
            using (var connection = new SQLiteConnection(_paths.DatabasePath))
            {
                connection.Execute("CREATE TABLE \"" + table + "\" (" + string.Join(", ", definitions) + ")");
                connection.Execute(insertSql, args);
            }
        }

        private List<string> ColumnNames(string table) =>
            Columns(_paths.DatabasePath, table).Select(c => c.name).ToList();

        private static List<TableColumn> Columns(string databasePath, string table)
        {
            using (var connection = new SQLiteConnection(databasePath))
            {
                return connection.Query<TableColumn>("PRAGMA table_info(\"" + table + "\")");
            }
        }

        private static string Declare(TableColumn column) =>
            "\"" + column.name + "\" " + column.type +
            (column.pk > 0 ? " PRIMARY KEY" : string.Empty) +
            (column.notnull != 0 ? " NOT NULL" : string.Empty) +
            (column.dflt_value != null ? " DEFAULT " + column.dflt_value : string.Empty);

        public sealed class TableColumn
        {
            public int cid { get; set; }
            public string name { get; set; }
            public string type { get; set; }
            public int notnull { get; set; }
            public string dflt_value { get; set; }
            public int pk { get; set; }
        }
    }
}
