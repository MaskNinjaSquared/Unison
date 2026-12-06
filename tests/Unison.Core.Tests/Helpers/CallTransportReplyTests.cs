using Unison.Core.Helpers.Calls;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class CallTransportReplyTests
    {
        [Theory]
        [InlineData("3", true)]
        [InlineData("1", false)]
        [InlineData("9", false)]
        [InlineData("", false)]
        public void ShouldReplyType9_only_for_peer_ice_candidate(string type, bool expected)
        {
            Assert.Equal(expected, CallTransportReply.ShouldReplyType9(type));
        }

        [Fact]
        public void ShouldReplyType9_false_when_type_missing()
        {
            Assert.False(CallTransportReply.ShouldReplyType9(null));
        }
    }
}
