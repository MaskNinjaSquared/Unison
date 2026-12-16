using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Contacts;
using Unison.WhatsAppClient.Status;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class BridgeWireAdapterTests
    {
        [Fact]
        public void RegisterPairs_copies_a_read_only_map_case_insensitively()
        {
            var socket = RecordingWhatsAppSocket.Create(out var recorder);
            var registrar = new BridgeSocketAliasRegistrar(new Provider(socket), new NoHeal());
            var aliases = new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string> { ["111@s.whatsapp.net"] = "222@lid" });

            registrar.RegisterPairs(aliases, "usync");

            var call = Assert.Single(recorder.Calls);
            Assert.Equal("RegisterJidAliases", call.Name);
            var sent = Assert.IsType<Dictionary<string, string>>(call.Args[0]);
            Assert.Equal("222@lid", sent["111@S.WHATSAPP.NET"]);
            Assert.Equal("usync", call.Args[1]);
        }

        [Fact]
        public void RegisterPair_without_a_socket_does_nothing()
        {
            var registrar = new BridgeSocketAliasRegistrar(new Provider(null), new NoHeal());

            registrar.RegisterPair("a@s.whatsapp.net", "b@lid", "test");
        }

        [Fact]
        public async Task Status_publish_refuses_when_the_socket_is_not_connected()
        {
            var socket = RecordingWhatsAppSocket.Create(out var recorder);
            recorder.Answers["IsConnected"] = false;
            var status = new BridgeStatusWireActions(new Provider(socket));

            Assert.False(status.CanPublish);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => status.SendTextStatusAsync("hi", 0, 0, 0, new List<string>()));
        }

        private sealed class Provider : IWhatsAppSocketProvider
        {
            public Provider(IWhatsAppSocket socket) => Socket = socket;

            public IWhatsAppSocket Socket { get; }
        }

        private sealed class NoHeal : ISelfIdentityHealHost
        {
            public void HealOwnIdentityAfterUsync(string normalizedPn, string normalizedLid)
            {
            }
        }
    }
}
