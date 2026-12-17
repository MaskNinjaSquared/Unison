using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class PlaceholderResendSocketOwnerTests
    {
        private IHistoryWireSocket _socket;

        [Fact]
        public void No_socket_means_no_handshake()
        {
            Assert.False(new PlaceholderResendSocketOwner(() => _socket).IsHandshakeComplete);
        }

        [Fact]
        public void Handshake_reads_the_current_socket()
        {
            _socket = RecordingWireSocket.Create<IHistoryWireSocket>(out RecordingWireSocket recorder);
            recorder.Answers["IsHandshakeComplete"] = true;

            Assert.True(new PlaceholderResendSocketOwner(() => _socket).IsHandshakeComplete);
        }

        [Fact]
        public void Resend_request_carries_the_message_key()
        {
            _socket = RecordingWireSocket.Create<IHistoryWireSocket>(out RecordingWireSocket recorder);

            _ = new PlaceholderResendSocketOwner(() => _socket).RequestPlaceholderResendAsync(
                new MissingMessageCandidate
                {
                    ChatJid = "123@g.us",
                    MessageId = "ABC",
                    IsFromMe = true,
                    Participant = null
                },
                "stanza-1");

            RecordingWireSocket.Call call = Assert.Single(recorder.Calls);
            var key = Assert.IsType<Proto.MessageKey>(call.Args[0]);
            Assert.Equal("123@g.us", key.RemoteJid);
            Assert.Equal("ABC", key.Id);
            Assert.True(key.FromMe);
            Assert.Equal(string.Empty, key.Participant);
            Assert.Equal("stanza-1", call.Args[1]);
        }
    }
}
