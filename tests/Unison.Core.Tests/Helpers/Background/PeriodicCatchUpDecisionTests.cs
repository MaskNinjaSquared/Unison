using Unison.Core.Helpers.Background;
using Xunit;

namespace Unison.Core.Tests.Helpers.Background
{
    public class PeriodicCatchUpDecisionTests
    {
        [Fact]
        public void Decide_skips_when_not_registered()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.SkipNoSession,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: false,
                    brokerOwnsSocket: false,
                    alreadyPending: false));
        }

        [Fact]
        public void Decide_skips_when_broker_owns_socket()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.SkipBrokerOwnsSocket,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: true,
                    brokerOwnsSocket: true,
                    alreadyPending: false));
        }

        [Fact]
        public void Decide_skips_when_already_pending()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.SkipAlreadyPending,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: true,
                    brokerOwnsSocket: false,
                    alreadyPending: true));
        }

        [Fact]
        public void Decide_marks_pending_when_session_and_no_broker()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.MarkPending,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: true,
                    brokerOwnsSocket: false,
                    alreadyPending: false));
        }

        [Theory]
        [InlineData("background", true)]
        [InlineData("broker", true)]
        [InlineData("Background", true)]
        [InlineData("foreground", false)]
        [InlineData("closed", false)]
        [InlineData(null, false)]
        [InlineData("", false)]
        public void IsBrokerOwner_matches_handoff_owners(string owner, bool expected)
        {
            Assert.Equal(expected, PeriodicCatchUpDecision.IsBrokerOwner(owner));
        }
    }
}
