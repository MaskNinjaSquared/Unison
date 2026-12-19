using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Core.ViewModels;
using Xunit;

namespace Unison.Core.Tests.ViewModels
{
    /// <summary>
    /// 1:1 chat info must expose the same per-contact call history as the Calls details pane.
    /// </summary>
    public sealed class ChatDetailInfoCallHistoryTests
    {
        private const string PeerJid = "5511999990001@s.whatsapp.net";

        [Fact]
        public void A_one_to_one_pane_splits_latest_call_from_the_rest()
        {
            var log = new FakeCallLog();
            log.History.Add(Entry("newest", CallDirection.Missed, DateTime.UtcNow));
            log.History.Add(Entry("older", CallDirection.Incoming, DateTime.UtcNow.AddHours(-2)));

            var vm = UserViewModel(log);

            Assert.True(vm.HasCallHistory);
            Assert.Equal("newest", vm.CallHistoryLatest.CallId);
            Assert.Equal("Missed", vm.CallHistoryLatest.CategoryLabel);
            Assert.Single(vm.CallHistoryRest);
            Assert.Equal("older", vm.CallHistoryRest[0].CallId);
            Assert.Equal("Incoming", vm.CallHistoryRest[0].CategoryLabel);
        }

        [Fact]
        public void A_one_to_one_pane_with_no_calls_stays_empty()
        {
            var vm = UserViewModel(new FakeCallLog());

            Assert.False(vm.HasCallHistory);
            Assert.Null(vm.CallHistoryLatest);
            Assert.Empty(vm.CallHistoryRest);
        }

        [Fact]
        public void A_group_pane_does_not_load_call_history()
        {
            var log = new FakeCallLog();
            log.History.Add(Entry("g1", CallDirection.Outgoing, DateTime.UtcNow, "120363@g.us"));

            var vm = new ChatDetailInfoViewModel(
                new ChatItem { JID = "120363@g.us", Kind = ChatKind.Group },
                isGroup: true,
                shortcutService: null,
                chatStore: null,
                dispatcher: null,
                strings: null,
                callLog: log);

            Assert.False(vm.HasCallHistory);
            Assert.Null(vm.CallHistoryLatest);
            Assert.Empty(vm.CallHistoryRest);
            Assert.Equal(0, log.GetHistoryCalls);
        }

        [Fact]
        public void Call_log_changes_refresh_the_one_to_one_pane()
        {
            var log = new FakeCallLog();
            var vm = UserViewModel(log);

            Assert.False(vm.HasCallHistory);

            log.History.Add(Entry("live", CallDirection.Outgoing, DateTime.UtcNow));
            log.RaiseChanged();

            Assert.True(vm.HasCallHistory);
            Assert.Equal("live", vm.CallHistoryLatest.CallId);
        }

        private static ChatDetailInfoViewModel UserViewModel(ICallLogService log)
        {
            return new ChatDetailInfoViewModel(
                new ChatItem { JID = PeerJid, Kind = ChatKind.Direct },
                isGroup: false,
                shortcutService: null,
                chatStore: null,
                dispatcher: null,
                strings: null,
                callLog: log);
        }

        private static CallHistoryEntry Entry(
            string callId,
            CallDirection direction,
            DateTime utc,
            string jid = PeerJid)
        {
            return new CallHistoryEntry
            {
                CallId = callId,
                CanonicalJid = jid,
                Direction = direction,
                ChromeKind = CallEventChromeKind.Completed,
                TimestampUtc = utc,
                TimestampLabel = "12:00"
            };
        }

        private sealed class FakeCallLog : ICallLogService
        {
            public List<CallHistoryEntry> History { get; } = new List<CallHistoryEntry>();

            public int GetHistoryCalls { get; private set; }

            public event EventHandler? Changed;

            public Task InitializeAsync() => Task.CompletedTask;

            public void Upsert(CallHistoryEntry entry)
            {
            }

            public IReadOnlyList<CallRecentItem> GetRecents() => Array.Empty<CallRecentItem>();

            public IReadOnlyList<CallHistoryEntry> GetHistory(string jid)
            {
                GetHistoryCalls++;
                return History;
            }

            public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
