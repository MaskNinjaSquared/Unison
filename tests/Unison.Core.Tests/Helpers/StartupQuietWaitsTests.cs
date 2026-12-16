using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.State;
using Unison.Core.Tests.Persistence;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class StartupQuietWaitsTests
    {
        private readonly RecordingRuntimeDiagnostics _diagnostics = new RecordingRuntimeDiagnostics();
        private readonly FakeMemory _memory = new FakeMemory();

        private StartupQuietWaits CreateWaits()
        {
            var activeChat = new ActiveChat(jid => jid);
            return new StartupQuietWaits(
                activeChat,
                new SyncStatusChannel(activeChat, () => false),
                new InitialSyncProgressState(),
                new SyncWorkGate(new HistoryOnDemandRegistry(), () => false),
                new FirstSyncListHoldState(),
                new ZeroFloorTuning(),
                new FrugalMode(),
                _memory,
                _diagnostics,
                visibility: null);
        }

        [Fact]
        public async Task Quiet_wait_returns_once_sync_is_idle_and_journals_it()
        {
            bool quiet = await CreateWaits().WaitForQuietAsync(
                TimeSpan.FromSeconds(5),
                "test",
                CancellationToken.None);

            Assert.True(quiet);
            Assert.Contains("quiet-wait", _diagnostics.Events);
        }

        [Fact]
        public async Task Quiet_wait_reports_false_when_cancelled()
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                bool quiet = await CreateWaits().WaitForQuietAsync(TimeSpan.FromSeconds(5), "test", cts.Token);
                Assert.False(quiet);
            }
        }

        [Fact]
        public async Task Memory_headroom_is_immediate_when_memory_is_low()
        {
            _memory.IsLow = true;

            bool headroom = await CreateWaits().WaitForMemoryHeadroomAsync("test", CancellationToken.None);

            Assert.True(headroom);
            Assert.DoesNotContain("memory-retry", _diagnostics.Events);
        }

        [Fact]
        public void Trace_phase_journals_on_dispose()
        {
            int before = _diagnostics.Events.Count;
            using (CreateWaits().TracePhase("phase-x"))
            {
            }

            Assert.True(_diagnostics.Events.Count > before);
        }

        private sealed class ZeroFloorTuning : ISyncPhaseTuning
        {
            public TimeSpan StartupQuietFloor(bool firstSyncListHold) => TimeSpan.Zero;

            public TimeSpan DeferredStartupQuietWait(bool firstSyncListHold) => TimeSpan.Zero;

            public TimeSpan CatchUpIdleAbort => TimeSpan.Zero;
        }

        private sealed class FrugalMode : ISyncLoadMode
        {
            public bool PreferFrugal => true;
        }

        private sealed class FakeMemory : IAppMemoryInfo
        {
            public string UsageLevel => IsLow ? "Low" : "High";

            public ulong UsageBytes => 0;

            public ulong LimitBytes => 0;

            public bool IsLow { get; set; }
        }
    }
}
