using System.Collections.Generic;
using System.Linq;
using Unison.Baileys.Client;
using Unison.Core.Helpers;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class SelfIdentityAliasesTests
    {
        private const string Pn = "5511999990000@s.whatsapp.net";
        private const string Lid = "123456@lid";

        private readonly ConnectionSlot<AuthState> _auth = new ConnectionSlot<AuthState>();
        private readonly ConnectionSlot<IWhatsAppSocket> _socket = new ConnectionSlot<IWhatsAppSocket>();
        private readonly JidAliasTable _table = new JidAliasTable();
        private RecordingWhatsAppSocket _recorder;

        private SelfIdentityAliases Create() => new SelfIdentityAliases(_auth, _socket, _table);

        private void SignIn(string id, string lid)
        {
            AuthState auth = AuthState.Create();
            auth.Me = new UserInfo { Id = id, Lid = lid };
            _auth.Current = auth;
        }

        private void Connect() => _socket.Current = RecordingWhatsAppSocket.Create(out _recorder);

        private List<RecordingWhatsAppSocket.Call> AliasCalls() =>
            _recorder.Calls.Where(c => c.Name == nameof(IWhatsAppSocket.RegisterJidAlias)).ToList();

        [Fact]
        public void Without_a_lid_nothing_is_filed()
        {
            SignIn(Pn, null);
            Connect();

            Assert.False(Create().FileInTable());
            Create().File("test");

            Assert.Empty(_table);
            Assert.Empty(AliasCalls());
        }

        [Fact]
        public void File_writes_both_directions_and_tells_the_socket()
        {
            SignIn(Pn, Lid);
            Connect();

            Create().File("auth-update");

            Assert.Equal(JidHelper.Normalize(Lid), _table[JidHelper.Normalize(Pn)]);
            Assert.Equal(JidHelper.Normalize(Pn), _table[JidHelper.Normalize(Lid)]);
            RecordingWhatsAppSocket.Call call = Assert.Single(AliasCalls());
            Assert.Equal("auth-update", call.Args[2]);
        }

        [Fact]
        public void FileInTable_leaves_the_socket_alone()
        {
            SignIn(Pn, Lid);
            Connect();

            Assert.True(Create().FileInTable());

            Assert.Equal(2, _table.Count);
            Assert.Empty(AliasCalls());
        }

        [Fact]
        public void RegisterOnSocket_skips_the_table_and_tolerates_no_socket()
        {
            SignIn(Pn, Lid);
            Create().RegisterOnSocket("initialize-identity");

            Connect();
            Create().RegisterOnSocket("initialize-identity");

            Assert.Empty(_table);
            Assert.Single(AliasCalls());
        }
    }
}
