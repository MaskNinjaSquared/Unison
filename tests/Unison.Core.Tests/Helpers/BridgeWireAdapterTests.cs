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
            var socket = RecordingWireSocket.Create<IContactWireSocket>(out var recorder);
            var registrar = new BridgeSocketAliasRegistrar(() => socket, new NoHeal());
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
            var registrar = new BridgeSocketAliasRegistrar(() => null, new NoHeal());

            registrar.RegisterPair("a@s.whatsapp.net", "b@lid", "test");
        }

        [Fact]
        public async Task Status_publish_refuses_when_the_socket_is_not_connected()
        {
            var socket = RecordingWireSocket.Create<IMessageWireSocket>(out var recorder);
            recorder.Answers["IsConnected"] = false;
            var status = new BridgeStatusWireActions(() => socket);

            Assert.False(status.CanPublish);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => status.SendTextStatusAsync("hi", 0, 0, 0, new List<string>()));
        }

        [Fact]
        public async Task Video_status_forwards_to_the_socket_and_refuses_without_one()
        {
            var socket = RecordingWireSocket.Create<IMessageWireSocket>(out var recorder);
            recorder.Answers["IsConnected"] = true;
            var status = new BridgeStatusWireActions(() => socket);
            byte[] video = { 1, 2, 3 };
            byte[] thumb = { 7 };
            var recipients = new List<string> { "1@s.whatsapp.net" };

            // The recording proxy answers null for methods; only the forwarded arguments matter here.
            _ = status.SendVideoStatusAsync(video, "video/mp4", 14, 480, 848, thumb, "cap", recipients);

            var call = Assert.Single(recorder.Calls, c => c.Name == "SendVideoStatusAsync");
            Assert.Same(video, call.Args[0]);
            Assert.Equal("video/mp4", call.Args[1]);
            Assert.Equal(14, call.Args[2]);
            Assert.Equal(480, call.Args[3]);
            Assert.Equal(848, call.Args[4]);
            Assert.Same(thumb, call.Args[5]);
            Assert.Equal("cap", call.Args[6]);
            Assert.Same(recipients, call.Args[7]);

            var detached = new BridgeStatusWireActions(() => null);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => detached.SendVideoStatusAsync(video, "video/mp4", 1, 1, 1, null, null, recipients));
        }

        [Fact]
        public async Task Sticker_send_forwards_to_the_socket_and_refuses_without_one()
        {
            var socket = RecordingWireSocket.Create<IMessageWireSocket>(out var recorder);
            var wire = new Unison.WhatsAppClient.Messages.BridgeMessageWireActions(() => socket);

            Assert.True(wire.CanSendSticker);
            // The recording proxy answers null for methods; only the forwarded arguments matter here.
            wire.SendStickerMessageAsync("555@s.whatsapp.net", new byte[] { 1 }, 512, 256, true, "STK1");

            var call = Assert.Single(recorder.Calls, c => c.Name == "SendStickerMessageAsync");
            Assert.Equal(512, call.Args[2]);
            Assert.Equal(256, call.Args[3]);
            Assert.Equal(true, call.Args[4]);

            var detached = new Unison.WhatsAppClient.Messages.BridgeMessageWireActions(() => null);
            Assert.False(detached.CanSendSticker);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => detached.SendStickerMessageAsync("555@s.whatsapp.net", new byte[] { 1 }, 512, 256, false));
        }

        private sealed class NoHeal : ISelfIdentityHealHost
        {
            public void HealOwnIdentityAfterUsync(string normalizedPn, string normalizedLid)
            {
            }
        }
    }
}
