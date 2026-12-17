using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Windows.ApplicationModel.Contacts;

namespace Unison.Uwp.Services
{
    /// <summary>WinRT <see cref="ContactPicker"/> → <see cref="ContactCardShare"/>.</summary>
    public sealed class ContactCardPickerService : IContactCardPicker
    {
        public async Task<ContactCardShare> PickAsync()
        {
            try
            {
                var picker = new ContactPicker
                {
                    SelectionMode = ContactSelectionMode.Contacts
                };
                picker.DesiredFieldsWithContactFieldType.Add(ContactFieldType.PhoneNumber);

                Contact contact = await picker.PickContactAsync();
                if (contact == null)
                {
                    return null;
                }

                string name = FirstNonEmpty(
                    contact.DisplayName,
                    contact.FirstName,
                    contact.LastName);
                string phone = null;
                string waid = null;
                if (contact.Phones != null && contact.Phones.Count > 0)
                {
                    ContactPhone preferred = contact.Phones[0];
                    phone = preferred.Number;
                    waid = DigitsOnly(preferred.Number);
                }

                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(phone))
                {
                    return null;
                }

                return ContactVcardWriter.Build(name, phone, waid);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ContactCardPicker] Pick failed: " + ex.Message);
                return null;
            }
        }

        private static string FirstNonEmpty(params string[] values)
        {
            if (values == null)
            {
                return string.Empty;
            }

            for (int i = 0; i < values.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(values[i]))
                {
                    return values[i].Trim();
                }
            }

            return string.Empty;
        }

        private static string DigitsOnly(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var chars = new char[value.Length];
            int n = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c >= '0' && c <= '9')
                {
                    chars[n++] = c;
                }
            }

            return n == 0 ? string.Empty : new string(chars, 0, n);
        }
    }
}
