// =============================================================================
// AddressBookNameExpiry
//
// Which saved names the address book no longer backs.
//
// An address-book name outranks every WhatsApp name and the person store never
// lowers a source, so once a number was saved under a name, that name stayed
// even after the number was moved to another card or deleted. A chat could keep
// a name the People app had not shown for months. Each pass now checks every
// address-book row against what the agenda says today and lets go of the ones
// whose number is no longer on any card.
// =============================================================================
using System;
using System.Collections.Generic;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Helpers
{
    public static class AddressBookNameExpiry
    {
        /// <param name="stored">Person rows to check.</param>
        /// <param name="namedThisPass">JIDs this pass gave an address-book name; never expired.</param>
        /// <param name="isSaved">Whether these phone digits are still on a card in the agenda.</param>
        /// <param name="scope">When not null, only these JIDs are considered.</param>
        /// <returns>Normalized JIDs whose address-book name should be dropped.</returns>
        public static IReadOnlyList<string> Select(
            IEnumerable<Person> stored,
            ICollection<string> namedThisPass,
            Func<string, bool> isSaved,
            ICollection<string> scope)
        {
            var expired = new List<string>();
            if (stored == null || isSaved == null)
            {
                return expired;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Person person in stored)
            {
                if (person == null || person.Source != PersonSource.AddressBook)
                {
                    continue;
                }

                string jid = JidHelper.Normalize(person.Jid);
                if (string.IsNullOrEmpty(jid) ||
                    !seen.Add(jid) ||
                    (scope != null && !scope.Contains(jid)) ||
                    (namedThisPass != null && namedThisPass.Contains(jid)))
                {
                    continue;
                }

                string digits = PhoneNumberHelper.NormalizePhoneDigits(person.Phone);
                if (string.IsNullOrEmpty(digits))
                {
                    digits = JidHelper.TryPhoneFromJid(jid);
                }

                // Without a number there is nothing to check the agenda against.
                if (string.IsNullOrEmpty(digits) || isSaved(digits))
                {
                    continue;
                }

                expired.Add(jid);
            }

            return expired;
        }
    }
}
