using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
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
            var socket = SocketRecorder.Create(out var calls);
            var registrar = new BridgeSocketAliasRegistrar(new Provider(socket), new NoHeal());
            var aliases = new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string> { ["111@s.whatsapp.net"] = "222@lid" });

            registrar.RegisterPairs(aliases, "usync");

            var call = Assert.Single(calls);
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
            var socket = SocketRecorder.Create(out _, isConnected: false);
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

        public sealed class Call
        {
            public string Name { get; set; }
            public object[] Args { get; set; }
        }

        public class SocketRecorder : DispatchProxy
        {
            private List<Call> _calls;
            private bool _isConnected;

            public static IWhatsAppSocket Create(out List<Call> calls, bool isConnected = true)
            {
                var proxy = Create<IWhatsAppSocket, SocketRecorder>();
                var recorder = (SocketRecorder)(object)proxy;
                recorder._calls = calls = new List<Call>();
                recorder._isConnected = isConnected;
                return proxy;
            }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                if (targetMethod.Name == "get_IsConnected")
                {
                    return _isConnected;
                }

                _calls.Add(new Call { Name = targetMethod.Name, Args = args });
                return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null;
            }
        }
    }
}
