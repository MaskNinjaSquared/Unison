// =============================================================================
// An address-book name has to go once its number is on no card any more. It
// outranks every WhatsApp name, so a stale one held a chat title forever.
// =============================================================================
using System.Collections.Generic;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class AddressBookNameExpiryTests
    {
        private const string Jonathan = "16157967498@s.whatsapp.net";
        private const string JonathanLid = "181652168929523@lid";

        private static Person Row(string jid, PersonSource source, string phone = null) =>
            new Person { Jid = jid, Name = "Patrick Hefner", Phone = phone, Source = source };

        private static IReadOnlyList<string> Select(
            IEnumerable<Person> rows,
            ICollection<string> namedThisPass = null,
            ICollection<string> saved = null,
            ICollection<string> scope = null)
        {
            saved = saved ?? new HashSet<string>();
            return AddressBookNameExpiry.Select(rows, namedThisPass, saved.Contains, scope);
        }

        [Fact]
        public void A_number_on_no_card_expires_by_its_jid_phone()
        {
            Assert.Equal(new[] { Jonathan }, Select(new[] { Row(Jonathan, PersonSource.AddressBook) }));
        }

        [Fact]
        public void A_lid_row_is_checked_against_its_stored_phone()
        {
            IReadOnlyList<string> kept = Select(
                new[] { Row(JonathanLid, PersonSource.AddressBook, "16157967498") },
                saved: new HashSet<string> { "16157967498" });
            Assert.Empty(kept);

            Assert.Equal(
                new[] { JonathanLid },
                Select(new[] { Row(JonathanLid, PersonSource.AddressBook, "16157967498") }));
        }

        [Fact]
        public void A_name_this_pass_wrote_is_kept()
        {
            Assert.Empty(Select(
                new[] { Row(Jonathan, PersonSource.AddressBook) },
                namedThisPass: new HashSet<string> { Jonathan }));
        }

        [Fact]
        public void Names_that_did_not_come_from_the_address_book_are_left_alone()
        {
            Assert.Empty(Select(new[]
            {
                Row(Jonathan, PersonSource.Observed),
                Row("16150000001@s.whatsapp.net", PersonSource.DirectChat),
                Row("16150000002@s.whatsapp.net", PersonSource.Unknown)
            }));
        }

        [Fact]
        public void Rows_outside_the_scope_are_left_alone()
        {
            Assert.Empty(Select(
                new[] { Row(Jonathan, PersonSource.AddressBook) },
                scope: new HashSet<string> { "16150000001@s.whatsapp.net" }));
        }

        [Fact]
        public void A_lid_row_without_a_phone_cannot_be_checked_and_is_kept()
        {
            Assert.Empty(Select(new[] { Row(JonathanLid, PersonSource.AddressBook) }));
        }

        [Fact]
        public void Duplicate_rows_expire_once()
        {
            IReadOnlyList<string> expired = Select(new[]
            {
                Row(Jonathan, PersonSource.AddressBook),
                Row(Jonathan.ToUpperInvariant(), PersonSource.AddressBook)
            });
            Assert.Single(expired);
        }

        [Fact]
        public void Forgetting_drops_the_name_and_lowers_the_source()
        {
            Person forgotten = Person.ForgetAddressBookName(
                Row(JonathanLid, PersonSource.AddressBook, "16157967498"));

            Assert.Null(forgotten.Name);
            Assert.Equal(PersonSource.Observed, forgotten.Source);
            Assert.Equal("16157967498", forgotten.Phone);
            Assert.Null(Person.ForgetAddressBookName(Row(JonathanLid, PersonSource.DirectChat)));
        }
    }
}
