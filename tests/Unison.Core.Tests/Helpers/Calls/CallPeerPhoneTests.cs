using Unison.Core.Contracts;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Helpers.Calls
{
    public class CallPeerPhoneTests
    {
        private const string Lid = "123456789012345@lid";
        private const string Pn = "5511988887777@s.whatsapp.net";

        [Fact]
        public void PreferPhoneJid_maps_lid_alias_to_pn()
        {
            var jids = new FakeJids(Lid, Pn);

            Assert.Equal(Pn, CallPeerPhone.PreferPhoneJid(Lid, jids));
        }

        [Fact]
        public void TryResolveDigits_from_pn_jid()
        {
            string digits = CallPeerPhone.TryResolveDigits(Pn, jids: null, contacts: null);

            Assert.Equal("5511988887777", digits);
            Assert.Equal("+5511988887777", CallPeerPhone.FormatDisplayLine(digits));
        }

        [Fact]
        public void TryResolveDigits_lid_without_alias_is_null()
        {
            Assert.Null(CallPeerPhone.TryResolveDigits(Lid, jids: null, contacts: null));
        }

        [Fact]
        public void TryResolveDigits_lid_with_alias_returns_phone()
        {
            var jids = new FakeJids(Lid, Pn);

            Assert.Equal(
                "5511988887777",
                CallPeerPhone.TryResolveDigits(Lid, jids, contacts: null));
        }

        [Fact]
        public void IsDisplayablePhoneDigits_rejects_lid_local_part()
        {
            Assert.False(CallPeerPhone.IsDisplayablePhoneDigits("123456789012345", Lid));
            Assert.True(CallPeerPhone.IsDisplayablePhoneDigits("5511988887777", Lid));
            Assert.False(CallPeerPhone.IsDisplayablePhoneDigits("123@lid", Lid));
        }

        [Fact]
        public void IsUsableDisplayName_rejects_jid_and_lid_user_part()
        {
            Assert.False(CallPeerPhone.IsUsableDisplayName(Lid, Lid));
            Assert.False(CallPeerPhone.IsUsableDisplayName("123456789012345", Lid));
            Assert.True(CallPeerPhone.IsUsableDisplayName("Maria", Lid));
        }

        private sealed class FakeJids : IJidResolver
        {
            private readonly string _a;
            private readonly string _b;

            public FakeJids(string a, string b)
            {
                _a = a;
                _b = b;
            }

            public Profile Self => null;

            public string GetCanonicalJid(string jid) =>
                string.Equals(jid, _a, System.StringComparison.OrdinalIgnoreCase) ? _b : jid;

            public string PeekCanonicalJid(string jid) => GetCanonicalJid(jid);

            public bool TryGetAlias(string jid, out string alias)
            {
                if (string.Equals(jid, _a, System.StringComparison.OrdinalIgnoreCase))
                {
                    alias = _b;
                    return true;
                }

                if (string.Equals(jid, _b, System.StringComparison.OrdinalIgnoreCase))
                {
                    alias = _a;
                    return true;
                }

                alias = null;
                return false;
            }

            public bool IsSelfLinked(string jid) => false;
        }
    }
}
