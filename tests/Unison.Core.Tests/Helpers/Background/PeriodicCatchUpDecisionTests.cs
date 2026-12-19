using System;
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
                    keepAliveProcessAlive: false,
                    brokerSocketStillRegistered: false,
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
                    keepAliveProcessAlive: false,
                    brokerSocketStillRegistered: true,
                    alreadyPending: false));
        }

        [Fact]
        public void Decide_early_returns_when_keep_alive_process_alive()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.SkipKeepAliveAlive,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: true,
                    brokerOwnsSocket: false,
                    keepAliveProcessAlive: true,
                    brokerSocketStillRegistered: false,
                    alreadyPending: false));
        }

        [Fact]
        public void Decide_drains_when_broker_socket_still_registered()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.DrainBrokerSocket,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: true,
                    brokerOwnsSocket: false,
                    keepAliveProcessAlive: false,
                    brokerSocketStillRegistered: true,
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
                    keepAliveProcessAlive: false,
                    brokerSocketStillRegistered: false,
                    alreadyPending: true));
        }

        [Fact]
        public void Decide_starts_silent_connect_when_closed_or_fully_suspended()
        {
            Assert.Equal(
                PeriodicCatchUpTickAction.StartSilentConnect,
                PeriodicCatchUpDecision.Decide(
                    hasRegisteredSession: true,
                    brokerOwnsSocket: false,
                    keepAliveProcessAlive: false,
                    brokerSocketStillRegistered: false,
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

        [Fact]
        public void IsAlive_true_within_grace()
        {
            DateTime now = DateTime.UtcNow;
            string stamp = now.AddSeconds(-30).ToString("O");
            Assert.True(ForegroundAliveHeartbeat.IsAlive(stamp, now, 90));
        }

        [Fact]
        public void IsAlive_false_when_stale_or_empty()
        {
            DateTime now = DateTime.UtcNow;
            Assert.False(ForegroundAliveHeartbeat.IsAlive(null, now, 90));
            Assert.False(ForegroundAliveHeartbeat.IsAlive("", now, 90));
            string stamp = now.AddSeconds(-120).ToString("O");
            Assert.False(ForegroundAliveHeartbeat.IsAlive(stamp, now, 90));
        }
    }
}
