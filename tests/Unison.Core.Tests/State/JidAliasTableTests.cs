// =============================================================================
// Characterization tests for JidAliasTable.
//
// Canonicalization decides which row a message lands on. Phase 3.9b moves the
// code that persists and reconciles those rows, and every key it uses comes
// from here, so this is the part of the net that matters most.
// =============================================================================
using System;
using Unison.Core.State;
using Xunit;

namespace Unison.Core.Tests.State
{
    public class JidAliasTableTests
    {
        private const string SelfPn = "5511999999999@s.whatsapp.net";
        private const string SelfLid = "100200300@lid";
        private const string ContactPn = "5511888888888@s.whatsapp.net";
        private const string ContactLid = "400500600@lid";

        private static JidAliasTable Bound(string? selfId = SelfPn, string? selfLid = SelfLid)
        {
            var table = new JidAliasTable();
            table.BindSelf(() => selfId!, () => selfLid!);
            return table;
        }

        /// <summary>Both directions, the way TryRecordAliasMapping writes them.</summary>
        private static void Pair(JidAliasTable table, string lid, string pn)
        {
            table[lid] = pn;
            table[pn] = lid;
        }

        // --- GetCanonicalJid -------------------------------------------------

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Empty_input_is_returned_as_is(string? jid)
        {
            Assert.Equal(jid, Bound().GetCanonicalJid(jid));
        }

        [Fact]
        public void An_unknown_address_is_returned_normalized()
        {
            Assert.Equal(ContactPn, Bound().GetCanonicalJid("  5511888888888@S.WhatsApp.Net  "));
        }

        [Fact]
        public void A_device_suffix_is_dropped()
        {
            Assert.Equal(ContactPn, Bound().GetCanonicalJid("5511888888888:12@s.whatsapp.net"));
        }

        [Fact]
        public void A_known_lid_canonicalizes_to_the_phone_address()
        {
            var table = Bound();
            Pair(table, ContactLid, ContactPn);

            Assert.Equal(ContactPn, table.GetCanonicalJid(ContactLid));
        }

        [Fact]
        public void A_known_phone_address_stays_itself()
        {
            var table = Bound();
            Pair(table, ContactLid, ContactPn);

            Assert.Equal(ContactPn, table.GetCanonicalJid(ContactPn));
        }

        [Fact]
        public void A_hosted_phone_folds_onto_the_plain_phone_chat()
        {
            // Live business stanzas arrive as @hosted; history chats are @s.whatsapp.net.
            Assert.Equal(
                ContactPn,
                Bound().GetCanonicalJid("5511888888888@hosted"));
        }

        [Fact]
        public void A_hosted_lid_folds_through_the_plain_lid_alias_to_the_phone_chat()
        {
            var table = Bound();
            Pair(table, ContactLid, ContactPn);

            Assert.Equal(ContactPn, table.GetCanonicalJid("400500600@hosted.lid"));
            Assert.Equal(ContactPn, table.GetCanonicalJid("400500600:99@hosted.lid"));
        }

        [Fact]
        public void Between_two_phone_addresses_the_non_instance_form_wins()
        {
            // Some devices surface LID-shaped ids on @s.whatsapp.net, dotted.
            const string lidLikePn = "931777777.11@s.whatsapp.net";
            var table = Bound();
            table[lidLikePn] = ContactPn;
            table[ContactPn] = lidLikePn;

            Assert.Equal(ContactPn, table.GetCanonicalJid(lidLikePn));
            Assert.Equal(ContactPn, table.GetCanonicalJid(ContactPn));
        }

        [Fact]
        public void A_dotted_phone_address_resolves_through_its_base_lid()
        {
            var table = Bound();
            Pair(table, "400500600@lid", ContactPn);

            Assert.Equal(ContactPn, table.GetCanonicalJid("400500600.7@s.whatsapp.net"));
        }

        [Fact]
        public void Our_own_address_canonicalizes_to_our_phone_address()
        {
            var table = Bound();

            Assert.Equal(SelfPn, table.GetCanonicalJid(SelfLid));
        }

        // --- self-poisoning --------------------------------------------------

        [Fact]
        public void An_alias_pointing_a_contact_at_self_is_ignored_when_self_is_only_self_linked()
        {
            // The guard fires when the target is self-linked but is not literally
            // our id or lid - here, a device-suffixed form of our own number.
            var table = Bound();
            table[ContactLid] = "5511999999999.3@s.whatsapp.net";

            Assert.Equal(ContactLid, table.GetCanonicalJid(ContactLid));
        }

        [Fact]
        public void A_contact_aliased_straight_to_our_id_is_NOT_caught_by_this_guard()
        {
            // Recorded, not endorsed. The comment on the guard reads "never canonicalize
            // a non-self contact to our own JID", but it cannot fire for this case:
            // IsSelfLinked(ContactLid) consults the very alias being validated and so
            // reports true, which switches the guard off.
            //
            // The protection is upstream, in the two paths that write this table:
            // WhatsAppService.TryRecordAliasMapping refuses such a pair on the live
            // path, and the startup restore in WhatsAppService.Connection.cs now drops
            // it via IsSelfPoisoningAliasPair. Both ask before inserting, which is what
            // makes the answer meaningful - asked afterwards, as here, the entry is its
            // own alibi.
            var table = Bound();
            table[ContactLid] = SelfPn;

            Assert.Equal(SelfPn, table.GetCanonicalJid(ContactLid));
        }

        [Fact]
        public void A_bidirectional_self_alias_is_allowed_through()
        {
            // Our own LID paired with our own phone address is a legitimate pair.
            var table = Bound();
            Pair(table, SelfLid, SelfPn);

            Assert.Equal(SelfPn, table.GetCanonicalJid(SelfLid));
        }

        // --- IsSelfLinked ----------------------------------------------------

        [Fact]
        public void Nothing_is_self_linked_before_the_account_is_known()
        {
            var table = new JidAliasTable();

            Assert.False(table.IsSelfLinked(SelfPn));
            Assert.False(table.IsSelfLinked(ContactPn));
        }

        [Fact]
        public void Our_id_and_our_lid_are_both_self_linked()
        {
            var table = Bound();

            Assert.True(table.IsSelfLinked(SelfPn));
            Assert.True(table.IsSelfLinked(SelfLid));
        }

        [Fact]
        public void A_contact_is_not_self_linked()
        {
            Assert.False(Bound().IsSelfLinked(ContactPn));
        }

        [Fact]
        public void A_device_suffixed_form_of_our_number_is_self_linked()
        {
            Assert.True(Bound().IsSelfLinked("5511999999999:9@s.whatsapp.net"));
        }

        [Fact]
        public void A_dotted_address_whose_base_lid_is_ours_is_self_linked()
        {
            var table = Bound();
            table["777888999@lid"] = SelfPn;

            Assert.True(table.IsSelfLinked("777888999.4@s.whatsapp.net"));
        }

        // --- IsLidLike -------------------------------------------------------

        [Theory]
        [InlineData("400500600@lid", true)]
        [InlineData("931777777.11@s.whatsapp.net", true)]
        [InlineData("5511888888888@s.whatsapp.net", false)]
        [InlineData("120363000000000000@g.us", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Lid_shaped_addresses_are_recognised(string? jid, bool expected)
        {
            Assert.Equal(expected, Bound().IsLidLike(jid));
        }

        // --- GetCanonicalSelfPnJid -------------------------------------------

        [Fact]
        public void Our_phone_address_is_preferred_when_we_have_one()
        {
            Assert.Equal(SelfPn, Bound().GetCanonicalSelfPnJid());
        }

        [Fact]
        public void Our_phone_address_is_looked_up_through_our_lid_when_the_id_is_a_lid()
        {
            var table = Bound(selfId: SelfLid, selfLid: SelfLid);
            table[SelfLid] = SelfPn;

            Assert.Equal(SelfPn, table.GetCanonicalSelfPnJid());
        }

        [Fact]
        public void Our_lid_is_the_answer_of_last_resort()
        {
            var table = Bound(selfId: null, selfLid: SelfLid);

            Assert.Equal(SelfLid, table.GetCanonicalSelfPnJid());
        }

        [Fact]
        public void There_is_no_self_address_before_pairing()
        {
            var table = Bound(selfId: null, selfLid: null);

            Assert.Null(table.GetCanonicalSelfPnJid());
        }

        // --- Changed ---------------------------------------------------------

        [Fact]
        public void Writing_a_new_pair_announces_the_change()
        {
            var table = Bound();
            int changes = 0;
            table.Changed += (s, e) => changes++;

            table[ContactLid] = ContactPn;

            Assert.Equal(1, changes);
        }

        [Fact]
        public void Restating_the_same_pair_is_silent()
        {
            // Live traffic repeats the same pair on every message; caches keyed by
            // canonical address must not be invalidated for it.
            var table = Bound();
            table[ContactLid] = ContactPn;

            int changes = 0;
            table.Changed += (s, e) => changes++;
            table[ContactLid] = ContactPn;

            Assert.Equal(0, changes);
        }

        [Fact]
        public void Removing_and_clearing_announce_the_change()
        {
            var table = Bound();
            table[ContactLid] = ContactPn;

            int changes = 0;
            table.Changed += (s, e) => changes++;

            Assert.True(table.Remove(ContactLid));
            Assert.Equal(1, changes);

            table[ContactLid] = ContactPn;
            table.Clear();
            Assert.Equal(3, changes);
        }

        [Fact]
        public void Removing_something_absent_is_silent()
        {
            var table = Bound();
            int changes = 0;
            table.Changed += (s, e) => changes++;

            Assert.False(table.Remove(ContactLid));
            table.Clear();

            Assert.Equal(0, changes);
        }

        // --- Snapshot --------------------------------------------------------

        [Fact]
        public void Snapshot_is_a_detached_copy()
        {
            var table = Bound();
            table[ContactLid] = ContactPn;

            var snapshot = table.Snapshot();
            table[ContactLid] = "someone.else@s.whatsapp.net";

            Assert.Equal(ContactPn, snapshot[ContactLid]);
        }

        // --- case-insensitivity ----------------------------------------------
        // The table is saved to and loaded from a file that uses OrdinalIgnoreCase
        // (see MessageStore.LoadJidAliasesAsync / SaveJidAliasesAsync). The memory
        // copy must agree: if it were case-sensitive, two addresses differing only
        // in case would be two entries in memory and one on disk, and Snapshot(),
        // which copies into a case-insensitive dictionary, would throw when both
        // were present. That throw runs inside the suspend write and would take
        // the chat catalogue down with it.

        private const string NeutralLid = "777666555@lid";
        private const string NeutralPn = "5511777666555@s.whatsapp.net";

        [Fact]
        public void The_suspend_write_does_not_crash_when_the_same_address_was_written_in_different_cases()
        {
            // This was the crashing scenario: two entries differing only in case
            // were both in _inner, and Snapshot() tried to copy them into an
            // OrdinalIgnoreCase dictionary, which throws ArgumentException on
            // duplicate keys. The fix is making _inner case-insensitive itself.
            var table = Bound();

            table["ABC123@lid"] = NeutralPn;
            table["abc123@lid"] = NeutralPn;

            var exception = Record.Exception(() => table.Snapshot());

            Assert.Null(exception);
            Assert.Single(table.Snapshot());
        }

        [Fact]
        public void A_lookup_finds_the_entry_regardless_of_the_case_used_when_writing()
        {
            var table = Bound();
            table[NeutralLid] = NeutralPn;

            Assert.True(table.TryGetValue(NeutralLid.ToUpperInvariant(), out var found));
            Assert.Equal(NeutralPn, found);

            Assert.Equal(NeutralPn, table[NeutralLid.ToUpperInvariant()]);
            Assert.Equal(NeutralPn, table["777666555@LID"]);
        }

        [Fact]
        public void Writing_the_same_address_in_different_case_replaces_rather_than_duplicates()
        {
            var table = Bound();

            table["999888777@lid"] = "first@s.whatsapp.net";
            table["999888777@LID"] = "second@s.whatsapp.net";

            Assert.Single(table);
            Assert.Equal("second@s.whatsapp.net", table["999888777@lid"]);
        }

        [Fact]
        public void Snapshot_is_itself_case_insensitive_so_the_round_trip_through_disk_preserves_lookups()
        {
            // The file format is OrdinalIgnoreCase. The snapshot that goes to disk
            // must allow lookups in any case, otherwise reloading and querying in a
            // different case than the one stored would fail.
            var table = Bound();
            table[NeutralLid] = NeutralPn;
            table[NeutralPn] = NeutralLid;

            var snapshot = table.Snapshot();

            Assert.True(snapshot.ContainsKey(NeutralLid.ToUpperInvariant()));
            Assert.True(snapshot.ContainsKey(NeutralPn.ToUpperInvariant()));
            Assert.Equal(NeutralPn, snapshot["777666555@LID"]);
        }

        [Fact]
        public void ContainsKey_ignores_case()
        {
            var table = Bound();
            table[NeutralLid] = NeutralPn;

            Assert.True(table.ContainsKey(NeutralLid));
            Assert.True(table.ContainsKey(NeutralLid.ToUpperInvariant()));
            Assert.True(table.ContainsKey("777666555@LiD"));
        }

        [Fact]
        public void Remove_ignores_case()
        {
            var table = Bound();
            table[NeutralLid] = NeutralPn;

            Assert.True(table.Remove(NeutralLid.ToUpperInvariant()));
            Assert.Empty(table);
        }

        [Fact]
        public void Genuinely_different_addresses_remain_distinct()
        {
            // The case-insensitivity must not collapse addresses that actually differ.
            var table = Bound();

            table["111222333@lid"] = "5511111222333@s.whatsapp.net";
            table["444555666@lid"] = "5511444555666@s.whatsapp.net";

            Assert.Equal(2, table.Count);
            Assert.Equal("5511111222333@s.whatsapp.net", table["111222333@lid"]);
            Assert.Equal("5511444555666@s.whatsapp.net", table["444555666@lid"]);

            var snapshot = table.Snapshot();
            Assert.Equal(2, snapshot.Count);
        }

        // --- The account itself -------------------------------------------------

        [Fact]
        public void Before_binding_there_is_no_account()
        {
            Assert.Null(new JidAliasTable().Self);
        }

        [Fact]
        public void A_bound_account_without_ids_is_still_no_account()
        {
            var table = new JidAliasTable();
            table.BindSelf(() => null!, () => null!);

            Assert.Null(table.Self);
        }

        [Fact]
        public void The_account_carries_its_id_lid_and_phone()
        {
            var table = new JidAliasTable();
            table.BindSelf(() => "5511911112222@s.whatsapp.net", () => "999@lid", () => "5511911112222");

            Assert.NotNull(table.Self);
            Assert.Equal("5511911112222@s.whatsapp.net", table.Self!.Id);
            Assert.Equal("999@lid", table.Self.Lid);
            Assert.Equal("5511911112222", table.Self.Phone);
        }

        [Fact]
        public void The_account_is_read_when_asked_not_when_bound()
        {
            // The LID arrives after pairing and is written in place on the same auth state.
            string? lid = null;
            var table = new JidAliasTable();
            table.BindSelf(() => "5511911112222@s.whatsapp.net", () => lid!);

            lid = "999@lid";

            Assert.Equal("999@lid", table.Self!.Lid);
        }
    }
}
