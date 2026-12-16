using System;
using System.Linq;
using Unison.Core.Helpers.Diagnostics;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class LifecycleBaselineTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static string Text(LifecycleBaseline baseline)
        {
            return string.Join("\n", baseline.ToDisplayLines());
        }

        [Fact]
        public void Empty_baseline_says_nothing_was_seen()
        {
            var baseline = new LifecycleBaseline();

            Assert.Contains("chat-open: <none>", Text(baseline));
        }

        [Fact]
        public void Chat_open_render_time_runs_from_load_begin_to_rendered_for_the_same_chat()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("chat-open", "load-begin", "chat=*9966; t=0", T0);
            baseline.Observe("chat-open", "load-begin", "chat=*1111; t=0", T0.AddMilliseconds(5));
            baseline.Observe("chat-open", "load-sql", "chat=*9966; ms=44; sql=30; liveMs=0", T0.AddMilliseconds(44));
            baseline.Observe("chat-open", "load-seed", "chat=*9966; ms=48; merged=30; sqlMs=44", T0.AddMilliseconds(48));
            baseline.Observe("chat-open", "rendered", "chat=*9966; mobile=False; loaded=30", T0.AddMilliseconds(59));

            string text = Text(baseline);

            Assert.Contains("chat-open: n=1", text);
            Assert.Contains("sql med=44 max=44", text);
            Assert.Contains("seed med=48 max=48", text);
            Assert.Contains("rendered med=59 max=59", text);
        }

        [Fact]
        public void Rendered_without_a_load_begin_is_ignored()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("chat-open", "rendered", "chat=*9966; loaded=30", T0);

            Assert.Contains("chat-open: <none>", Text(baseline));
        }

        [Fact]
        public void Ui_hold_timeouts_are_counted_per_kind_and_gate()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("ui-hold", "ui-hold-timeout", "kind=TipSlice; reason=list-chunk; gate=offline-tip; budgetMs=8000", T0);
            baseline.Observe("ui-hold", "ui-hold-timeout", "kind=TipSlice; reason=chat-open; gate=offline-tip; budgetMs=8000", T0);
            baseline.Observe("ui-hold", "ui-hold-timeout", "kind=AvatarBatch; reason=avatar-batch; gate=timeline; budgetMs=12000", T0);

            string text = Text(baseline);

            Assert.Contains("TipSlice/offline-tip=2", text);
            Assert.Contains("AvatarBatch/timeline=1", text);
        }

        [Fact]
        public void Refresh_visible_reports_build_total_and_incomplete_count()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("chat-list-lifecycle", "refresh-visible-exit", "before=20; incomplete=True; buildMs=30; reconcileMs=5; totalMs=40; gcMb=60", T0);
            baseline.Observe("chat-list-lifecycle", "refresh-visible-exit", "before=20; incomplete=False; buildMs=10; reconcileMs=2; totalMs=14; gcMb=60", T0);

            string text = Text(baseline);

            Assert.Contains("refresh-visible: n=2 incomplete=1", text);
            Assert.Contains("build med=30 max=30", text);
            Assert.Contains("total med=40 max=40", text);
        }

        [Fact]
        public void Startup_phases_keep_the_last_elapsed_and_sum_quiet_waits()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("startup-phase", "background-groups:end", "elapsedMs=900", T0);
            baseline.Observe("startup-phase", "background-groups:end", "elapsedMs=1200", T0);
            baseline.Observe("startup-phase", "quiet-wait", "reason=names; waitedMs=300", T0);
            baseline.Observe("startup-phase", "quiet-wait", "reason=photos; waitedMs=200", T0);

            string text = Text(baseline);

            Assert.Contains("background-groups=1200", text);
            Assert.Contains("quiet-wait: n=2 totalMs=500", text);
        }

        [Fact]
        public void Watchdog_and_mark_read_keep_counts_and_maxima()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("ui-watchdog", "ui-stall", "waitedMs=700; work=x", T0);
            baseline.Observe("ui-watchdog", "ui-slow-work", "work=y; elapsedMs=1300", T0);
            baseline.Observe("chat-open", "mark-read-retry", "chat=*9966; receiptMs=1577; totalMs=1600", T0);

            string text = Text(baseline);

            Assert.Contains("ui-stall n=1 max=700", text);
            Assert.Contains("ui-slow-work n=1 max=1300", text);
            Assert.Contains("mark-read receipts: n=1 med=1577 max=1577", text);
        }

        [Fact]
        public void Sample_window_is_bounded()
        {
            var baseline = new LifecycleBaseline();
            for (int i = 0; i < 500; i++)
            {
                baseline.Observe("chat-list-lifecycle", "refresh-visible-exit", "incomplete=False; buildMs=" + i + "; totalMs=" + i, T0);
            }

            string line = baseline.ToDisplayLines().Single(l => l.Contains("refresh-visible:"));

            Assert.Contains("n=500", line);
            Assert.Contains("max=499", line);
        }

        [Fact]
        public void List_line_keeps_the_container_count_and_the_gc_peak()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("chat-list-ui", "container-changing", "n=1300; phase=0; visibleVm=272; gcMb=91", T0);
            baseline.Observe("chat-list-ui", "container-changing", "n=1325; phase=0; visibleVm=272; gcMb=228", T0);
            baseline.Observe("chat-list-lifecycle", "refresh-visible-exit", "incomplete=False; buildMs=1; totalMs=1; gcMb=60", T0);

            Assert.Contains("list: containers=1325 visible=272 gcMbMax=228", Text(baseline));
        }

        [Fact]
        public void During_call_counts_only_while_call_is_active()
        {
            var baseline = new LifecycleBaseline();
            baseline.Observe("ui-hold", "ui-hold-timeout", "kind=TipSlice; gate=offline-tip; budgetMs=8000", T0);
            baseline.Observe("ui-watchdog", "ui-stall", "waitedMs=400", T0);

            baseline.SetCallActive(true);
            baseline.Observe("ui-hold", "ui-hold-timeout", "kind=TipSlice; gate=offline-tip; budgetMs=8000", T0);
            baseline.Observe("ui-watchdog", "ui-stall", "waitedMs=500", T0);
            baseline.Observe("ui-watchdog", "ui-slow-work", "work=x; elapsedMs=900", T0);

            baseline.SetCallActive(false);
            baseline.Observe("ui-hold", "ui-hold-timeout", "kind=TipSlice; gate=offline-tip; budgetMs=8000", T0);

            string text = Text(baseline);

            Assert.Contains("during-call: holds=1 stalls=1 slow=1", text);
            Assert.Contains("TipSlice/offline-tip=3", text);
        }
    }
}
