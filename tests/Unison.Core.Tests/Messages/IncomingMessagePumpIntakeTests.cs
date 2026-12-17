using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Proto;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Unison.WhatsAppClient.Messages;
using Xunit;

namespace Unison.Core.Tests.Messages
{
    public class IncomingMessagePumpIntakeTests
    {
        private static IncomingDecryptedNotifyRequest Request(string id, bool offline = false) =>
            new IncomingDecryptedNotifyRequest
            {
                MessageId = id,
                FromJid = "5511999999999@s.whatsapp.net",
                Message = new Message { Conversation = "hi " + id },
                IsOffline = offline
            };

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++)
            {
                await Task.Delay(20);
            }

            Assert.True(condition());
        }

        [Fact]
        public void Enqueue_journals_the_message_before_it_is_handled()
        {
            var journal = new FakeIntakeJournal();
            var pump = new IncomingMessagePump(() => null, intakeJournal: journal);

            pump.Enqueue(Request("m1"));

            IncomingIntakeRecord record = Assert.Single(journal.Appended);
            Assert.Equal("m1", record.MessageId);
            Assert.Equal("hi m1", Message.Parser.ParseFrom(record.MessageBytes).Conversation);
        }

        [Fact]
        public async Task Idle_pump_flushes_downstream_then_hands_off_through_last_sequence()
        {
            var journal = new FakeIntakeJournal();
            var order = new List<string>();
            journal.OnRemoveHandedOff = through => order.Add("intake:" + through);
            var pump = new IncomingMessagePump(
                () => null,
                intakeJournal: journal,
                flushHandedOff: () =>
                {
                    order.Add("downstream");
                    return Task.CompletedTask;
                },
                handOffDelay: TimeSpan.FromMilliseconds(10));

            pump.Enqueue(Request("m1"));
            pump.Enqueue(Request("m2", offline: true));

            await WaitUntilAsync(() => order.Count >= 2);
            Assert.Equal(new[] { "downstream", "intake:2" }, order);
        }

        [Fact]
        public async Task Replay_enqueues_unknown_previous_records_as_offline_then_drops_them()
        {
            var journal = new FakeIntakeJournal();
            journal.Previous.Add(IncomingIntakeRecordMap.ToRecord(Request("stored")));
            journal.Previous.Add(IncomingIntakeRecordMap.ToRecord(Request("lost")));
            var pump = new IncomingMessagePump(() => null, intakeJournal: journal);

            await pump.ReplayIntakeJournalAsync(
                request => Task.FromResult(request.MessageId == "stored"));

            IncomingIntakeRecord replayed = Assert.Single(journal.Appended);
            Assert.Equal("lost", replayed.MessageId);
            Assert.True(replayed.IsOffline);
            Assert.Equal(new[] { "flush", "remove-previous" }, journal.Calls.Where(c => c != "append"));
        }

        private sealed class FakeIntakeJournal : IIncomingIntakeJournal
        {
            public readonly List<IncomingIntakeRecord> Appended = new List<IncomingIntakeRecord>();
            public readonly List<IncomingIntakeRecord> Previous = new List<IncomingIntakeRecord>();
            public readonly List<string> Calls = new List<string>();
            public Action<long> OnRemoveHandedOff;
            private long _sequence;

            public long LastSequence => _sequence;

            public long Append(IncomingIntakeRecord record)
            {
                lock (Appended)
                {
                    record.Sequence = ++_sequence;
                    Appended.Add(record);
                    Calls.Add("append");
                    return record.Sequence;
                }
            }

            public Task FlushAsync()
            {
                Calls.Add("flush");
                return Task.CompletedTask;
            }

            public Task<List<IncomingIntakeRecord>> LoadPreviousAsync() =>
                Task.FromResult(Previous.ToList());

            public Task RemoveHandedOffAsync(long sequence)
            {
                OnRemoveHandedOff?.Invoke(sequence);
                return Task.CompletedTask;
            }

            public Task RemovePreviousAsync()
            {
                Calls.Add("remove-previous");
                return Task.CompletedTask;
            }
        }
    }
}
