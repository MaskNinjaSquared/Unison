using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class PlaceholderResendSocketOwnerTests
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _slot = new ConnectionSlot<IWhatsAppSocket>();

        [Fact]
        public void No_socket_means_no_handshake()
        {
            Assert.False(new PlaceholderResendSocketOwner(_slot).IsHandshakeComplete);
        }

        [Fact]
        public void Handshake_reads_the_current_socket()
        {
            _slot.Current = RecordingWhatsAppSocket.Create(out RecordingWhatsAppSocket recorder);
            recorder.Answers["IsHandshakeComplete"] = true;

            Assert.True(new PlaceholderResendSocketOwner(_slot).IsHandshakeComplete);
        }

        [Fact]
        public void Resend_request_carries_the_message_key()
        {
            _slot.Current = RecordingWhatsAppSocket.Create(out RecordingWhatsAppSocket recorder);

            _ = new PlaceholderResendSocketOwner(_slot).RequestPlaceholderResendAsync(
                new MissingMessageCandidate
                {
                    ChatJid = "123@g.us",
                    MessageId = "ABC",
                    IsFromMe = true,
                    Participant = null
                },
                "stanza-1");

            RecordingWhatsAppSocket.Call call = Assert.Single(recorder.Calls);
            var key = Assert.IsType<Proto.MessageKey>(call.Args[0]);
            Assert.Equal("123@g.us", key.RemoteJid);
            Assert.Equal("ABC", key.Id);
            Assert.True(key.FromMe);
            Assert.Equal(string.Empty, key.Participant);
            Assert.Equal("stanza-1", call.Args[1]);
        }
    }
}
