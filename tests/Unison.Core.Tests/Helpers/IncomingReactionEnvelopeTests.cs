using Proto;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class IncomingReactionEnvelopeTests
    {
        [Theory]
        [InlineData("reaction", true)]
        [InlineData("Reaction", true)]
        [InlineData("REACTION", true)]
        [InlineData("text", false)]
        [InlineData("media", false)]
        [InlineData("", false)]
        [InlineData("   ", false)]
        public void Wire_type_matches_broker_stage1_filter(string type, bool expected)
        {
            Assert.Equal(expected, IncomingReactionEnvelope.IsWireType(type));
        }

        [Fact]
        public void Null_wire_type_is_not_a_reaction()
        {
            Assert.False(IncomingReactionEnvelope.IsWireType(null));
        }

        [Fact]
        public void Plain_text_is_not_a_reaction_payload()
        {
            Assert.False(IncomingReactionEnvelope.IsPayload(new Message { Conversation = "hi" }));
        }

        [Fact]
        public void Plain_and_encrypted_reaction_payloads_are_detected()
        {
            Assert.True(IncomingReactionEnvelope.IsPayload(new Message
            {
                ReactionMessage = new Message.Types.ReactionMessage
                {
                    Text = "👍",
                    Key = new MessageKey { Id = "t1" }
                }
            }));

            Assert.True(IncomingReactionEnvelope.IsPayload(new Message
            {
                EncReactionMessage = new Message.Types.EncReactionMessage
                {
                    TargetMessageKey = new MessageKey { Id = "t2" }
                }
            }));
        }
    }
}
