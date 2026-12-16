using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Core.State;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class SelfAccountReaderTests
    {
        private readonly ConnectionSlot<AuthState> _auth = new ConnectionSlot<AuthState>();

        private SelfAccountReader CreateReader() => new SelfAccountReader(_auth, new NoMarkers());

        private void SignIn(UserInfo me)
        {
            AuthState auth = AuthState.Create();
            auth.Me = me;
            _auth.Current = auth;
        }

        [Fact]
        public void Before_login_everything_is_empty()
        {
            SelfAccountReader reader = CreateReader();

            Assert.Null(reader.ReadProfileAccount());
            Assert.Null(reader.Phone);
            Assert.False(reader.IsOwnPhoneEchoLabel("5511999990000"));
        }

        [Fact]
        public void Phone_prefers_the_stored_digits_then_the_jid()
        {
            SignIn(new UserInfo { Id = "5511999990000:2@s.whatsapp.net", Phone = "5511888880000" });
            Assert.Equal("5511888880000", CreateReader().Phone);

            SignIn(new UserInfo { Id = "5511999990000:2@s.whatsapp.net" });
            Assert.Equal("5511999990000", CreateReader().Phone);
        }

        [Fact]
        public void Profile_account_drops_a_name_that_is_our_own_number()
        {
            SignIn(new UserInfo
            {
                Id = "5511999990000@s.whatsapp.net",
                Lid = "123@lid",
                Name = "5511999990000",
                AvatarUrl = "ms-appdata:///local/me.jpg"
            });

            SelfProfileAccount account = CreateReader().ReadProfileAccount();

            Assert.Equal("5511999990000@s.whatsapp.net", account.Id);
            Assert.Equal("123@lid", account.Lid);
            Assert.Null(account.CredentialsName);
            Assert.Equal("5511999990000", account.Phone);
            Assert.Equal("ms-appdata:///local/me.jpg", account.AvatarUrl);
        }

        [Fact]
        public void Profile_account_keeps_a_real_name()
        {
            SignIn(new UserInfo { Id = "5511999990000@s.whatsapp.net", Name = "Ana" });

            Assert.Equal("Ana", CreateReader().ReadProfileAccount().CredentialsName);
            Assert.False(CreateReader().IsOwnPhoneEchoLabel("Ana"));
            Assert.True(CreateReader().IsOwnPhoneEchoLabel("5511999990000"));
        }

        private sealed class NoMarkers : ISelfMarkerNaming
        {
            public bool IsMarkerLabel(string label) => false;

            public string StripMarker(string label) => label;
        }
    }
}
