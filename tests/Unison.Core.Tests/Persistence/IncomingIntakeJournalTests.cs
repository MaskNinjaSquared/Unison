using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    public sealed class IncomingIntakeJournalTests : IDisposable
    {
        private readonly string _root =
            Path.Combine(Path.GetTempPath(), "unison-intake-" + Guid.NewGuid().ToString("N"));

        public IncomingIntakeJournalTests()
        {
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch (IOException)
            {
            }
        }

        private IncomingIntakeJournal NewJournal() =>
            new IncomingIntakeJournal(() => Task.FromResult(_root), new RecordingRuntimeDiagnostics());

        private static IncomingIntakeRecord Record(string id) =>
            new IncomingIntakeRecord
            {
                MessageId = id,
                FromJid = "5511999999999@s.whatsapp.net",
                Timestamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
                MessageBytes = new byte[] { 1, 2, 3 }
            };

        [Fact]
        public async Task Records_survive_into_the_next_process()
        {
            var first = NewJournal();
            first.Append(Record("a"));
            first.Append(Record("b"));
            await first.FlushAsync();

            var previous = await NewJournal().LoadPreviousAsync();

            Assert.Equal(new[] { "a", "b" }, previous.Select(r => r.MessageId).OrderBy(id => id));
            Assert.Equal(new byte[] { 1, 2, 3 }, previous[0].MessageBytes);
        }

        [Fact]
        public async Task Own_records_are_not_previous()
        {
            var journal = NewJournal();
            journal.Append(Record("a"));
            await journal.FlushAsync();

            Assert.Empty(await journal.LoadPreviousAsync());
        }

        [Fact]
        public async Task Remove_handed_off_keeps_later_and_earlier_process_records()
        {
            var earlier = NewJournal();
            earlier.Append(Record("old"));
            await earlier.FlushAsync();

            var journal = NewJournal();
            long first = journal.Append(Record("a"));
            journal.Append(Record("b"));

            await journal.RemoveHandedOffAsync(first);

            var next = await NewJournal().LoadPreviousAsync();
            Assert.Equal(new[] { "b", "old" }, next.Select(r => r.MessageId).OrderBy(id => id));
        }

        [Fact]
        public async Task Remove_previous_keeps_own_records()
        {
            var earlier = NewJournal();
            earlier.Append(Record("old"));
            await earlier.FlushAsync();

            var journal = NewJournal();
            journal.Append(Record("a"));
            await journal.RemovePreviousAsync();

            var next = await NewJournal().LoadPreviousAsync();
            Assert.Equal(new[] { "a" }, next.Select(r => r.MessageId));
        }

        [Fact]
        public async Task Removing_everything_deletes_the_file()
        {
            var journal = NewJournal();
            long last = journal.Append(Record("a"));

            await journal.RemoveHandedOffAsync(last);

            Assert.Empty(Directory.GetFiles(_root));
        }
    }
}
