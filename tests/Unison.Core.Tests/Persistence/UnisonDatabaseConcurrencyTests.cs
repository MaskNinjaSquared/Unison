using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>
    /// Chat-open reads must not sit behind a catalogue write. DELETE-mode SQLite
    /// locks the file for the writer, so GetForChat / TryGet stall until persist ends.
    /// </summary>
    [Collection(TempAppData.Collection)]
    public sealed class UnisonDatabaseConcurrencyTests : IDisposable
    {
        private const string Chat = "5511999999999@s.whatsapp.net";
        private const int ReadBudgetMs = 800;

        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task Store_init_sets_wal_journal()
        {
            await new HistoryMessageStore(_paths).InitializeAsync();

            using (var raw = new SQLiteConnection(_paths.DatabasePath))
            {
                string mode = raw.ExecuteScalar<string>("PRAGMA journal_mode");
                Assert.Equal("wal", mode, StringComparer.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public async Task Timeline_and_preview_reads_finish_while_a_writer_transaction_is_open()
        {
            var messages = new HistoryMessageStore(_paths);
            await messages.UpsertManyAsync(new[]
            {
                new HistoryMessage
                {
                    ChatJid = Chat,
                    MessageId = "m1",
                    Body = "oi",
                    TimestampUtc = DateTime.UtcNow,
                },
            });

            var previews = new HistoryChatPreviewStore(_paths);
            await previews.UpsertManyAsync(
                new[]
                {
                    new HistoryChatPreview
                    {
                        Jid = Chat,
                        Name = "Ana",
                        LastMessageId = "m1",
                    },
                },
                notifyChunk: false);

            using (var locker = new SQLiteConnection(_paths.DatabasePath))
            {
                locker.Execute("BEGIN EXCLUSIVE");
                try
                {
                    var clock = Stopwatch.StartNew();
                    Task<IReadOnlyList<HistoryMessage>> pageTask = messages.GetForChatAsync(Chat, 50);
                    Task<HistoryChatPreview> previewTask = previews.TryGetAsync(Chat);
                    Task reads = Task.WhenAll(pageTask, previewTask);
                    Task winner = await Task.WhenAny(reads, Task.Delay(ReadBudgetMs)).ConfigureAwait(false);
                    clock.Stop();

                    Assert.Same(reads, winner);
                    Assert.True(
                        clock.ElapsedMilliseconds < ReadBudgetMs,
                        "reads waited " + clock.ElapsedMilliseconds + "ms behind the writer");

                    IReadOnlyList<HistoryMessage> page = await pageTask.ConfigureAwait(false);
                    HistoryChatPreview row = await previewTask.ConfigureAwait(false);
                    Assert.Equal("m1", Assert.Single(page).MessageId);
                    Assert.Equal("Ana", row.Name);
                }
                finally
                {
                    locker.Execute("COMMIT");
                }
            }
        }
    }
}
