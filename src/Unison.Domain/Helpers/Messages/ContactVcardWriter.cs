// =============================================================================
// ContactVcardWriter
//
// Builds a WhatsApp-style vCard 3.0 body for an outgoing ContactMessage.
// Pair of ContactVcardReader (inbound).
// =============================================================================
using System.Text;

namespace Unison.Core.Helpers
{
    /// <summary>One contact card ready to share (display name + vCard body).</summary>
    public sealed class ContactCardShare
    {
        public ContactCardShare(string displayName, string vcard)
        {
            DisplayName = displayName ?? string.Empty;
            Vcard = vcard ?? string.Empty;
        }

        public string DisplayName { get; }
        public string Vcard { get; }
    }

    /// <summary>Formats WhatsApp ContactMessage vCards from name + phone digits.</summary>
    public static class ContactVcardWriter
    {
        public static ContactCardShare Build(string displayName, string phoneDigits, string waid = null)
        {
            string name = string.IsNullOrWhiteSpace(displayName) ? "Unknown" : displayName.Trim();
            string digits = DigitsOnly(phoneDigits);
            string id = DigitsOnly(waid);
            if (string.IsNullOrEmpty(id))
            {
                id = digits;
            }

            var sb = new StringBuilder(160);
            sb.Append("BEGIN:VCARD\n");
            sb.Append("VERSION:3.0\n");
            sb.Append("N:;");
            sb.Append(Escape(name));
            sb.Append(";;;\n");
            sb.Append("FN:");
            sb.Append(Escape(name));
            sb.Append('\n');
            if (!string.IsNullOrEmpty(digits))
            {
                sb.Append("TEL;type=CELL");
                if (!string.IsNullOrEmpty(id))
                {
                    sb.Append(";waid=");
                    sb.Append(id);
                }

                sb.Append(':');
                sb.Append(digits);
                sb.Append('\n');
            }

            sb.Append("END:VCARD");
            return new ContactCardShare(name, sb.ToString());
        }

        private static string DigitsOnly(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c >= '0' && c <= '9')
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value
                .Replace("\\", "\\\\")
                .Replace("\n", "\\n")
                .Replace(",", "\\,")
                .Replace(";", "\\;");
        }
    }
}
