using System;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class ActiveCallMediaPhaseTests
    {
        private const string Peer = "111@lid";
        private static readonly DateTime Now = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

        private static ActiveCallSnapshot Call(ActiveCallPhase phase, bool inbound = false) =>
            new ActiveCallSnapshot("c1", Peer, Peer, inbound, isVideo: false, phase);

        [Fact]
        public void Peer_accept_without_media_goes_connecting_without_clock()
        {
            ActiveCallSnapshot next = ActiveCallMediaPhase.OnPeerAccepted(Call(ActiveCallPhase.Dialing), mediaReady: false, Now);

            Assert.Equal(ActiveCallPhase.Connecting, next.Phase);
            Assert.Null(next.ConnectedAtUtc);
        }

        [Fact]
        public void Peer_accept_after_media_already_flowing_goes_active()
        {
            ActiveCallSnapshot next = ActiveCallMediaPhase.OnPeerAccepted(Call(ActiveCallPhase.Dialing), mediaReady: true, Now);

            Assert.Equal(ActiveCallPhase.Active, next.Phase);
            Assert.Equal(Now, next.ConnectedAtUtc);
        }

        [Fact]
        public void Local_answer_without_media_goes_connecting()
        {
            ActiveCallSnapshot next = ActiveCallMediaPhase.OnLocalAnswered(
                Call(ActiveCallPhase.Ringing, inbound: true),
                mediaReady: false,
                Now);

            Assert.Equal(ActiveCallPhase.Connecting, next.Phase);
            Assert.Null(next.ConnectedAtUtc);
        }

        [Fact]
        public void Local_answer_after_media_already_flowing_goes_active()
        {
            // Live dump: first RTP while still Ringing → Answer must not stick on Connecting.
            ActiveCallSnapshot next = ActiveCallMediaPhase.OnLocalAnswered(
                Call(ActiveCallPhase.Ringing, inbound: true),
                mediaReady: true,
                Now);

            Assert.Equal(ActiveCallPhase.Active, next.Phase);
            Assert.Equal(Now, next.ConnectedAtUtc);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Media_ready_while_connecting_goes_active_and_starts_clock(bool inbound)
        {
            ActiveCallSnapshot next = ActiveCallMediaPhase.OnMediaReady(Call(ActiveCallPhase.Connecting, inbound), "c1", Now);

            Assert.Equal(ActiveCallPhase.Active, next.Phase);
            Assert.Equal(Now, next.ConnectedAtUtc);
        }

        [Theory]
        [InlineData(ActiveCallPhase.Dialing)]
        [InlineData(ActiveCallPhase.Ringing)]
        [InlineData(ActiveCallPhase.Active)]
        [InlineData(ActiveCallPhase.Ended)]
        public void Media_ready_outside_connecting_keeps_snapshot(ActiveCallPhase phase)
        {
            ActiveCallSnapshot call = Call(phase);

            Assert.Same(call, ActiveCallMediaPhase.OnMediaReady(call, "c1", Now));
        }

        [Fact]
        public void Media_ready_for_another_call_keeps_snapshot()
        {
            ActiveCallSnapshot call = Call(ActiveCallPhase.Connecting);

            Assert.Same(call, ActiveCallMediaPhase.OnMediaReady(call, "other", Now));
        }

        [Fact]
        public void Media_ready_without_call_returns_null()
        {
            Assert.Null(ActiveCallMediaPhase.OnMediaReady(null, "c1", Now));
        }
    }
}
