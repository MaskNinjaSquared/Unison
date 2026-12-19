using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Core.State;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class SelfIdentityHealOwnerTests
    {
        private const string MePn = "5511999990000@s.whatsapp.net";
        private const string MeLid = "123456789@lid";
        private const string OtherPn = "5511888880000@s.whatsapp.net";
        private const string ForeignLid = "987654321@lid";

        private readonly ConnectionSlot<AuthState> _auth = new ConnectionSlot<AuthState>();
        private readonly JidAliasTable _aliases = new JidAliasTable();
        private readonly List<string> _persisted = new List<string>();

        private SelfIdentityHealOwner CreateOwner() => new SelfIdentityHealOwner(
            _auth,
            _aliases,
            reason =>
            {
                _persisted.Add(reason);
                return Task.CompletedTask;
            });

        private UserInfo SignIn(string id, string lid)
        {
            AuthState auth = AuthState.Create();
            auth.Me = new UserInfo { Id = id, Lid = lid };
            _auth.Current = auth;
            return auth.Me;
        }

        [Fact]
        public void Heals_MeId_when_our_lid_pairs_with_another_pn()
        {
            UserInfo me = SignIn(OtherPn, MeLid);

            CreateOwner().HealOwnIdentityAfterUsync(MeLid, MePn);

            Assert.Equal(MePn, me.Id);
            Assert.Equal(new[] { "usync-identity-heal" }, _persisted);
        }

        [Fact]
        public void Purges_foreign_lid_mapped_to_our_pn()
        {
            UserInfo me = SignIn(MePn, MeLid);
            _aliases[MePn] = ForeignLid;

            CreateOwner().HealOwnIdentityAfterUsync(MePn, ForeignLid);

            Assert.Equal(MeLid, me.Id);
            Assert.False(_aliases.ContainsKey(MePn));
            Assert.Equal(new[] { "usync-identity-purge" }, _persisted);
        }

        [Fact]
        public void Does_nothing_when_pair_matches_identity()
        {
            UserInfo me = SignIn(MePn, MeLid);

            CreateOwner().HealOwnIdentityAfterUsync(MeLid, MePn);

            Assert.Equal(MePn, me.Id);
            Assert.Empty(_persisted);
        }

        [Fact]
        public void Does_nothing_without_signed_in_lid()
        {
            SignIn(MePn, null);

            CreateOwner().HealOwnIdentityAfterUsync(MePn, ForeignLid);
            _auth.Current = null;
            CreateOwner().HealOwnIdentityAfterUsync(MePn, ForeignLid);

            Assert.Empty(_persisted);
        }
    }
}
