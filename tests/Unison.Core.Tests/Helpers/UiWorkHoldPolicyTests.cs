using Unison.Core.Helpers.Chats;
using Unison.Core.Helpers.Ui;

namespace Unison.Core.Tests.Helpers;

public class UiWorkHoldPolicyTests
{
    public static IEnumerable<object[]> AllSnapshots()
    {
        for (int mask = 0; mask < 32; mask++)
        {
            yield return new object[] { mask };
        }
    }

    private static UiHoldSnapshot FromMask(int mask) => new UiHoldSnapshot
    {
        DeepLinkHeld = (mask & 1) != 0,
        TimelineHeld = (mask & 2) != 0,
        WindowVisible = (mask & 4) == 0,
        ColdPopulate = (mask & 8) != 0,
        OfflineTipBusy = (mask & 16) != 0,
    };

    [Theory]
    [MemberData(nameof(AllSnapshots))]
    public void TipSlice_matches_the_former_tip_reconcile_pause_rule(int mask)
    {
        UiHoldSnapshot s = FromMask(mask);

        string expected = ChatTimelineOpenPriority.DescribeTipReconcilePause(
            s.DeepLinkHeld, s.TimelineHeld, s.WindowVisible, s.ColdPopulate, s.OfflineTipBusy);

        Assert.Equal(expected, UiWorkHoldPolicy.Describe(UiWorkKind.TipSlice, s));
    }

    [Theory]
    [MemberData(nameof(AllSnapshots))]
    public void Silent_names_and_listing_only_yield_to_offline_tips(int mask)
    {
        UiHoldSnapshot s = FromMask(mask);
        string expected = TipUiPipelineGate.AllowSilentUi(s.OfflineTipBusy) ? null : "offline-tip";

        Assert.Equal(expected, UiWorkHoldPolicy.Describe(UiWorkKind.SilentNames, s));
        Assert.Equal(expected, UiWorkHoldPolicy.Describe(UiWorkKind.GroupListing, s));
    }

    [Theory]
    [MemberData(nameof(AllSnapshots))]
    public void Metadata_and_alias_follow_up_wait_only_on_timeline(int mask)
    {
        UiHoldSnapshot s = FromMask(mask);
        string expected = s.TimelineHeld ? "timeline" : null;

        Assert.Equal(expected, UiWorkHoldPolicy.Describe(UiWorkKind.GroupMetadata, s));
        Assert.Equal(expected, UiWorkHoldPolicy.Describe(UiWorkKind.AliasFollowUp, s));
    }

    [Theory]
    [MemberData(nameof(AllSnapshots))]
    public void Avatar_batch_waits_only_on_a_chat_opening(int mask)
    {
        UiHoldSnapshot s = FromMask(mask);
        string expected = s.TimelineHeld ? "timeline" : null;

        Assert.Equal(expected, UiWorkHoldPolicy.Describe(UiWorkKind.AvatarBatch, s));
    }

    [Theory]
    [MemberData(nameof(AllSnapshots))]
    public void Tip_heal_keeps_every_tip_slice_gate_except_offline_tips(int mask)
    {
        UiHoldSnapshot s = FromMask(mask);
        UiHoldSnapshot withoutOfflineTip = s;
        withoutOfflineTip.OfflineTipBusy = false;

        Assert.Equal(
            UiWorkHoldPolicy.Describe(UiWorkKind.TipSlice, withoutOfflineTip),
            UiWorkHoldPolicy.Describe(UiWorkKind.TipHeal, s));
    }

    [Fact]
    public void Tip_heal_runs_while_offline_tips_are_busy()
    {
        var s = new UiHoldSnapshot { WindowVisible = true, OfflineTipBusy = true };

        Assert.Null(UiWorkHoldPolicy.Describe(UiWorkKind.TipHeal, s));
        Assert.Equal("offline-tip", UiWorkHoldPolicy.Describe(UiWorkKind.TipSlice, s));
    }

    [Fact]
    public void Tip_heal_shares_the_tip_slice_ceiling()
    {
        Assert.Equal(UiWorkHoldPolicy.BudgetFor(UiWorkKind.TipSlice).MaxWait, UiWorkHoldPolicy.BudgetFor(UiWorkKind.TipHeal).MaxWait);
    }

    [Fact]
    public void Avatar_batch_gives_up_waiting_at_the_timeline_ceiling()
    {
        Assert.Equal(ChatTimelineOpenPriority.TimelineHoldWaitMax, UiWorkHoldPolicy.BudgetFor(UiWorkKind.AvatarBatch).MaxWait);
    }

    [Fact]
    public void Budgets_keep_former_ceilings_and_cap_silent_work()
    {
        Assert.Equal(ChatTimelineOpenPriority.UiSlicePauseMaxWait, UiWorkHoldPolicy.BudgetFor(UiWorkKind.TipSlice).MaxWait);
        Assert.Equal(ChatTimelineOpenPriority.TimelineHoldWaitMax, UiWorkHoldPolicy.BudgetFor(UiWorkKind.GroupMetadata).MaxWait);
        Assert.Equal(ChatTimelineOpenPriority.TimelineHoldWaitMax, UiWorkHoldPolicy.BudgetFor(UiWorkKind.GroupListing).MaxWait);
        foreach (UiWorkKind kind in Enum.GetValues(typeof(UiWorkKind)))
        {
            UiWaitBudget budget = UiWorkHoldPolicy.BudgetFor(kind);
            Assert.Equal(TimeSpan.FromMilliseconds(40), budget.Poll);
            Assert.True(budget.MaxWait > TimeSpan.Zero && budget.MaxWait <= TimeSpan.FromSeconds(20));
        }
    }
}
