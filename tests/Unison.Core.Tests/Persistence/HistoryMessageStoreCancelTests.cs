using System;
using System.Diagnostics;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>
    /// Leaving a chat must stop the timeline read. Otherwise the next open waits
    /// on the abandoned query (sqlite-net has no CancellationToken on QueryAsync).
    /// </summary>
    [Collection(TempAppData.Collection)]
    public sealed class HistoryMessageStoreCancelTests : IDisposable
    {
        private const string Chat = "5511999999999@s.whatsapp.net";
        private const int InterruptBudgetMs = 800;

        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task Interrupt_aborts_a_long_reader_query_so_the_next_open_can_read()
        {
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                new HistoryMessage
                {
                    ChatJid = Chat,
                    MessageId = "m1",
                    Body = "oi",
                    TimestampUtc = DateTime.UtcNow,
                },
            });

            var reader = UnisonDatabase.OpenReader(_paths.DatabasePath);
            await UnisonDatabase.PrepareReaderAsync(reader);
            Task<long> slow = reader.ExecuteScalarAsync<long>(
                "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM c WHERE x < 80000000) SELECT max(x) FROM c");

            await Task.Delay(40);
            Assert.False(slow.IsCompleted);

            var clock = Stopwatch.StartNew();
            store.InterruptOpenReads();
            Task finished = await Task.WhenAny(slow, Task.Delay(InterruptBudgetMs));
            clock.Stop();

            Assert.Same(slow, finished);
            Assert.True(
                clock.ElapsedMilliseconds < InterruptBudgetMs,
                "interrupt waited " + clock.ElapsedMilliseconds + "ms");
            await Assert.ThrowsAnyAsync<Exception>(async () => await slow);

            var page = await store.GetForChatAsync(Chat, 50);
            Assert.Equal("m1", Assert.Single(page).MessageId);
        }

        [Fact]
        public async Task Interrupt_aborts_an_in_flight_search()
        {
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                new HistoryMessage
                {
                    ChatJid = Chat,
                    MessageId = "m1",
                    Body = "oi",
                    TimestampUtc = DateTime.UtcNow,
                },
            });

            var reader = UnisonDatabase.OpenReader(_paths.DatabasePath);
            await UnisonDatabase.PrepareReaderAsync(reader);
            Task<long> slow = reader.ExecuteScalarAsync<long>(
                "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM c WHERE x < 80000000) SELECT max(x) FROM c");

            await Task.Delay(40);
            Assert.False(slow.IsCompleted);

            var clock = Stopwatch.StartNew();
            store.InterruptOpenReads();
            Task finished = await Task.WhenAny(slow, Task.Delay(InterruptBudgetMs));
            clock.Stop();

            Assert.Same(slow, finished);
            await Assert.ThrowsAnyAsync<Exception>(async () => await slow);

            var hits = await store.SearchMessagesInChatAsync(Chat, "oi");
            Assert.Equal("m1", Assert.Single(hits).MessageId);
        }
    }
}
