using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class SlotConnectionSocketControlTests
    {
        [Fact]
        public void Connected_needs_an_open_transport_and_a_finished_handshake()
        {
            var socket = RecordingWireSocket.Create<IWireConnection>(out var recorder);
            recorder.Answers["IsConnected"] = true;
            recorder.Answers["IsHandshakeComplete"] = false;
            var control = new SlotConnectionSocketControl(new ConnectionSlot<IWireConnection> { Current = socket });

            Assert.True(control.IsTransportOpen);
            Assert.False(control.IsConnected);

            recorder.Answers["IsHandshakeComplete"] = true;

            Assert.True(control.IsConnected);
        }

        [Fact]
        public void Detach_empties_the_slot_and_hands_back_the_old_socket()
        {
            var socket = RecordingWireSocket.Create<IWireConnection>(out _);
            var slot = new ConnectionSlot<IWireConnection> { Current = socket };
            var control = new SlotConnectionSocketControl(slot);

            object stale = control.DetachCurrent();

            Assert.Same(socket, stale);
            Assert.Null(slot.Current);
            Assert.False(control.IsTransportOpen);
        }

        [Fact]
        public void Disconnect_and_dispose_closes_then_disposes()
        {
            var socket = RecordingWireSocket.Create<IWireConnection>(out var recorder);
            var control = new SlotConnectionSocketControl(new ConnectionSlot<IWireConnection>());

            control.DisconnectAndDispose(socket);

            Assert.Collection(
                recorder.Calls,
                c => Assert.Equal("Disconnect", c.Name),
                c => Assert.Equal("Dispose", c.Name));
        }
    }
}
