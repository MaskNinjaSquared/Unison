using System;
using Unison.Persistence;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Core.Tests.Helpers;

/// <summary>
/// What the stored local state does to a chat row when it is read back. Pin and mute live here and
/// nowhere else — the preview table has no columns for them — so this is the only thing standing
/// between a restart and a list with every icon missing.
/// </summary>
public class ChatLocalStateApplyTests
{
    [Fact]
    public void With_nothing_stored_the_flags_already_on_the_row_are_left_alone()
    {
        // App-state can apply a pin before a row has ever been written. Reading "no row" as
        // "not pinned" would undo the mutation that just arrived.
        var chat = new ChatItem { JID = "a@s.whatsapp.net", IsChatPinned = true, MutedUntil = 99 };

        ChatLocalStateApply.Apply(chat, null);

        Assert.True(chat.IsChatPinned);
        Assert.Equal(99, chat.MutedUntil);
    }

    [Fact]
    public void A_tile_pin_is_the_one_thing_absence_does_answer()
    {
        // Unlike pin and mute, the tile either exists on the Start screen or it does not.
        var chat = new ChatItem { JID = "a@s.whatsapp.net", IsWidgetPinned = true };

        ChatLocalStateApply.Apply(chat, null);

        Assert.False(chat.IsWidgetPinned);
    }

    [Fact]
    public void A_stored_pin_comes_back_onto_the_row()
    {
        var chat = new ChatItem { JID = "a@s.whatsapp.net" };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "a@s.whatsapp.net", IsChatPinned = true });

        Assert.True(chat.IsChatPinned);
    }

    [Fact]
    public void A_stored_pin_timestamp_restores_the_pinned_chat_order()
    {
        var chat = new ChatItem
        {
            JID = "a@s.whatsapp.net",
            IsChatPinned = true,
            PinnedTimestamp = 1
        };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState
            {
                Jid = "a@s.whatsapp.net",
                IsChatPinned = true,
                PinnedTimestamp = 1_700_000_000
            });

        Assert.Equal(1_700_000_000, chat.PinnedTimestamp);
    }

    [Fact]
    public void A_stored_mute_comes_back_onto_the_row()
    {
        long stillMuted = DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds();
        var chat = new ChatItem { JID = "a@s.whatsapp.net" };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "a@s.whatsapp.net", MutedUntil = stillMuted });

        Assert.Equal(stillMuted, chat.MutedUntil);
        Assert.True(chat.IsMutedLocally);
    }

    [Fact]
    public void An_unpinned_chat_gets_an_explicit_zero_rather_than_no_timestamp()
    {
        // Zero is a tombstone. A conversation listed under both its phone and LID address shares
        // one pin, and absence would let the address that missed the mutation put it back.
        var chat = new ChatItem { JID = "a@s.whatsapp.net", IsChatPinned = true, PinnedTimestamp = 1700 };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "a@s.whatsapp.net", IsChatPinned = false });

        Assert.False(chat.IsChatPinned);
        Assert.Equal(0, chat.PinnedTimestamp);
    }

    [Fact]
    public void A_pin_with_no_timestamp_yet_still_sorts_above_the_unpinned()
    {
        // The real timestamp arrives with app-state. Until then the row only has to beat zero.
        var chat = new ChatItem { JID = "a@s.whatsapp.net" };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "a@s.whatsapp.net", IsChatPinned = true });

        Assert.True(chat.PinnedTimestamp > 0);
    }

    [Fact]
    public void A_real_pin_timestamp_is_not_replaced_by_the_placeholder()
    {
        var chat = new ChatItem { JID = "a@s.whatsapp.net", PinnedTimestamp = 1700000000 };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "a@s.whatsapp.net", IsChatPinned = true });

        Assert.Equal(1700000000, chat.PinnedTimestamp);
    }

    [Fact]
    public void Archived_is_promoted_from_the_store_when_the_catalogue_has_not_caught_up()
    {
        var chat = new ChatItem { JID = "a@s.whatsapp.net", Status = ChatStatus.Active };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState { Jid = "a@s.whatsapp.net", Status = ChatStatus.Archived });

        Assert.Equal(ChatStatus.Archived, chat.Status);
    }

    [Fact]
    public void A_status_the_catalogue_already_decided_is_not_overwritten()
    {
        // history_chat_preview is authoritative for status; this table is only a fallback for
        // app-state that arrived before a catalogue row existed.
        var chat = new ChatItem { JID = "a@s.whatsapp.net", Status = ChatStatus.Archived };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState { Jid = "a@s.whatsapp.net", Status = ChatStatus.Active });

        Assert.Equal(ChatStatus.Archived, chat.Status);
    }

    [Fact]
    public void A_mute_only_stub_does_not_wipe_a_pin_already_on_the_row()
    {
        // RememberMutedUntil used to create a cache row whose pin defaulted to false. ApplyTo
        // then treated that default as authoritative and cleared chat-list pins mid-sync.
        var chat = new ChatItem
        {
            JID = "a@s.whatsapp.net",
            IsChatPinned = true,
            PinnedTimestamp = 1700,
            MutedUntil = null
        };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState { Jid = "a@s.whatsapp.net", MutedUntil = 99 });

        Assert.True(chat.IsChatPinned);
        Assert.Equal(1700, chat.PinnedTimestamp);
        Assert.Equal(99, chat.MutedUntil);
    }

    [Fact]
    public void A_pin_only_stub_does_not_clear_a_mute_already_on_the_row()
    {
        var chat = new ChatItem
        {
            JID = "a@s.whatsapp.net",
            IsChatPinned = false,
            MutedUntil = 99
        };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState { Jid = "a@s.whatsapp.net", IsChatPinned = true });

        Assert.True(chat.IsChatPinned);
        Assert.Equal(99, chat.MutedUntil);
    }

    [Fact]
    public void A_stored_channel_role_comes_back_onto_the_row()
    {
        // Restored before paint so an owner does not see the read-only strip flash first.
        var chat = new ChatItem { JID = "1@newsletter" };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState { Jid = "1@newsletter", ChannelRole = ChannelViewerRole.Owner });

        Assert.Equal(ChannelViewerRole.Owner, chat.ChannelRole);
    }

    [Fact]
    public void A_row_without_a_stored_channel_role_keeps_the_one_it_holds()
    {
        var chat = new ChatItem { JID = "1@newsletter", ChannelRole = ChannelViewerRole.Admin };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "1@newsletter", IsChatPinned = true });

        Assert.Equal(ChannelViewerRole.Admin, chat.ChannelRole);
    }

    [Fact]
    public void A_stored_group_description_comes_back_onto_the_row()
    {
        // Restart survival: the info panel reads GroupDescription off the row, and the metadata
        // IQ that would refill it only fires once the panel is already open.
        var chat = new ChatItem { JID = "120363@g.us" };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState
            {
                Jid = "120363@g.us",
                GroupDescription = "Trip planning",
                GroupDescriptionId = "abc123"
            });

        Assert.Equal("Trip planning", chat.GroupDescription);
        Assert.Equal("abc123", chat.GroupDescriptionId);
    }

    [Fact]
    public void A_row_without_a_stored_group_description_keeps_the_one_it_holds()
    {
        // Every row read from SQLite claims to know the base fields. If the description were one
        // of them, a pre-migration NULL would wipe a description fetched earlier this session.
        var chat = new ChatItem { JID = "120363@g.us", GroupDescription = "Fetched this session" };

        ChatLocalStateApply.Apply(chat, new ChatLocalState { Jid = "120363@g.us", IsChatPinned = true });

        Assert.Equal("Fetched this session", chat.GroupDescription);
    }

    [Fact]
    public void A_cleared_group_description_is_restored_as_cleared()
    {
        // Empty is a real value — an admin removed the description — and must beat the old text.
        var chat = new ChatItem { JID = "120363@g.us", GroupDescription = "Old text" };

        ChatLocalStateApply.Apply(
            chat,
            new ChatLocalState { Jid = "120363@g.us", GroupDescription = string.Empty });

        Assert.Equal(string.Empty, chat.GroupDescription);
    }

    [Fact]
    public void A_null_chat_is_ignored_rather_than_thrown_at()
    {
        ChatLocalStateApply.Apply(null, new ChatLocalState { Jid = "a@s.whatsapp.net" });
    }
}
