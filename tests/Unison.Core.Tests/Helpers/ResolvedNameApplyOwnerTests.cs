using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Core.State;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class ResolvedNameApplyOwnerTests
    {
        private const string MePn = "5511999990000:3@s.whatsapp.net";
        private const string MeLid = "123456789:3@lid";

        private readonly ConnectionSlot<AuthState> _auth = new ConnectionSlot<AuthState>();
        private readonly SelfProfileState _selfProfile = new SelfProfileState();
        private readonly List<string> _persisted = new List<string>();

        private ResolvedNameApplyOwner CreateOwner() => new ResolvedNameApplyOwner(
            _auth,
            _selfProfile,
            new NoMarkers(),
            reason =>
            {
                _persisted.Add(reason);
                return Task.CompletedTask;
            });

        private UserInfo SignIn(string name = null)
        {
            AuthState auth = AuthState.Create();
            auth.Me = new UserInfo { Id = MePn, Lid = MeLid, Name = name };
            _auth.Current = auth;
            return auth.Me;
        }

        [Fact]
        public void Reads_normalized_identity_from_auth()
        {
            SignIn("Ana");
            _selfProfile.Name = "Ana Sidebar";
            ResolvedNameApplyOwner owner = CreateOwner();

            Assert.True(owner.HasSelfCredentials);
            Assert.Equal("5511999990000@s.whatsapp.net", owner.SelfId);
            Assert.Equal("123456789@lid", owner.SelfLid);
            Assert.Equal("Ana", owner.AuthSelfName);
            Assert.Equal("Ana Sidebar", owner.SidebarSelfName);
        }

        [Fact]
        public void Without_auth_reports_no_credentials()
        {
            ResolvedNameApplyOwner owner = CreateOwner();

            Assert.False(owner.HasSelfCredentials);
            Assert.Null(owner.SelfId);
            Assert.Null(owner.AuthSelfName);
            Assert.False(owner.IsOwnPhoneEchoLabel("5511999990000"));
        }

        [Fact]
        public void Own_phone_digits_are_an_echo()
        {
            SignIn();
            ResolvedNameApplyOwner owner = CreateOwner();

            Assert.True(owner.IsOwnPhoneEchoLabel("5511999990000"));
            Assert.False(owner.IsOwnPhoneEchoLabel("Ana"));
        }

        [Fact]
        public void Write_sets_auth_and_sidebar_and_persists_when_asked()
        {
            UserInfo me = SignIn();
            ResolvedNameApplyOwner owner = CreateOwner();

            owner.WriteSelfDisplayName("Ana", persistAuth: false);
            Assert.Equal("Ana", me.Name);
            Assert.Equal("Ana", _selfProfile.Name);
            Assert.Empty(_persisted);

            owner.WriteSelfDisplayName("Ana B", persistAuth: true);
            Assert.Equal("Ana B", me.Name);
            Assert.Equal(new[] { "self-push-name" }, _persisted);
        }

        [Fact]
        public void Write_ignores_blank_name_and_missing_auth()
        {
            ResolvedNameApplyOwner owner = CreateOwner();
            owner.WriteSelfDisplayName("Ana", persistAuth: true);

            UserInfo me = SignIn("Ana");
            owner.WriteSelfDisplayName("  ", persistAuth: true);

            Assert.Equal("Ana", me.Name);
            Assert.Null(_selfProfile.Name);
            Assert.Empty(_persisted);
        }

        private sealed class NoMarkers : ISelfMarkerNaming
        {
            public bool IsMarkerLabel(string label) => false;

            public string StripMarker(string label) => label;
        }
    }
}
