// =============================================================================
// CallPeerPhone
//
// Phone line under the call-screen name. Peers often arrive as @lid — never show
// the LID address or its numeric local-part as if it were a telephone number.
// =============================================================================
using System;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;

namespace Unison.Core.Helpers.Calls
{
    /// <summary>Resolves a displayable phone for the call chrome / system VoIP UI.</summary>
    public static class CallPeerPhone
    {
        /// <summary>
        /// Digits for the phone line, or null when only a LID (or nothing) is known.
        /// </summary>
        public static string TryResolveDigits(
            string peerJid,
            IJidResolver jids,
            IContactService contacts)
        {
            if (string.IsNullOrWhiteSpace(peerJid))
            {
                return null;
            }

            string phoneLookup = PreferPhoneJid(peerJid, jids);
            string digits = contacts?.TryResolvePhone(phoneLookup);
            if (string.IsNullOrWhiteSpace(digits) &&
                !string.Equals(phoneLookup, peerJid, StringComparison.OrdinalIgnoreCase))
            {
                digits = contacts?.TryResolvePhone(peerJid);
            }

            if (string.IsNullOrWhiteSpace(digits))
            {
                digits = JidHelper.TryPhoneFromJid(phoneLookup);
            }

            if (string.IsNullOrWhiteSpace(digits))
            {
                digits = JidHelper.TryPhoneFromJid(peerJid);
            }

            return IsDisplayablePhoneDigits(digits, peerJid) ? digits : null;
        }

        /// <summary>Formatted <c>+digits</c> for the UI, or empty when unknown / LID-only.</summary>
        public static string FormatDisplayLine(string digits)
        {
            return string.IsNullOrWhiteSpace(digits) ? string.Empty : "+" + digits;
        }

        /// <summary>
        /// True when <paramref name="digits"/> are a real phone, not a LID local-part
        /// or a raw JID string.
        /// </summary>
        public static bool IsDisplayablePhoneDigits(string digits, string peerJid)
        {
            if (string.IsNullOrWhiteSpace(digits) || digits.IndexOf('@') >= 0)
            {
                return false;
            }

            if (JidHelper.IsLidJid(digits))
            {
                return false;
            }

            // LID user parts are long digit strings — never present them as the phone line.
            if (JidHelper.IsLidJid(peerJid))
            {
                string lidUser = UserPart(peerJid);
                if (!string.IsNullOrEmpty(lidUser) &&
                    string.Equals(digits, lidUser, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Prefer the PN side of a LID↔PN alias pair for phone lookup.</summary>
        public static string PreferPhoneJid(string peerJid, IJidResolver jids)
        {
            if (jids == null || string.IsNullOrWhiteSpace(peerJid))
            {
                return peerJid;
            }

            string canonical = jids.GetCanonicalJid(peerJid);
            string lookup = !string.IsNullOrWhiteSpace(canonical) ? canonical : peerJid;
            if (JidHelper.IsPhoneJid(lookup))
            {
                return lookup;
            }

            string alias;
            if (jids.TryGetAlias(lookup, out alias) &&
                !string.IsNullOrWhiteSpace(alias) &&
                JidHelper.IsPhoneJid(alias))
            {
                return alias;
            }

            if (jids.TryGetAlias(peerJid, out alias) &&
                !string.IsNullOrWhiteSpace(alias) &&
                JidHelper.IsPhoneJid(alias))
            {
                return alias;
            }

            return lookup;
        }

        /// <summary>
        /// Reject chat labels that are raw JIDs (e.g. <c>123@lid</c>) or just the LID
        /// local-part shown as a fake name.
        /// </summary>
        public static bool IsUsableDisplayName(string name, string peerJid = null)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            if (trimmed.IndexOf('@') >= 0)
            {
                return false;
            }

            if (JidHelper.IsLidJid(peerJid))
            {
                string lidUser = UserPart(peerJid);
                if (!string.IsNullOrEmpty(lidUser) &&
                    string.Equals(trimmed, lidUser, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static string UserPart(string jid)
        {
            if (string.IsNullOrEmpty(jid))
            {
                return null;
            }

            int at = jid.IndexOf('@');
            string user = at > 0 ? jid.Substring(0, at) : jid;
            int colon = user.IndexOf(':');
            return colon > 0 ? user.Substring(0, colon) : user;
        }
    }
}
