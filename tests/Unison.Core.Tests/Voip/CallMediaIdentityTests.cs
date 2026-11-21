using Unison.Core.Helpers;
using Unison.WhatsAppClient.Calls;
using Xunit;

namespace Unison.Core.Tests.Voip
{
    public sealed class CallMediaIdentityTests
    {
        private const string CompanionCreator = "274401232732233:4@lid";
        private const string NormalizedSelf = "274401232732233@lid";
        private const string PeerBare = "103264016146665@lid";
        private const string PeerDevice = "103264016146665:3@lid";

        [Fact]
        public void Outbound_media_self_lid_keeps_call_creator_device()
        {
            // IResolvedNameApplyHost.SelfLid is JidHelper.Normalize'd (strips :4).
            Assert.Equal(NormalizedSelf, JidHelper.Normalize(CompanionCreator));

            string self = CallMediaIdentity.ResolveSelfLid(
                inbound: false,
                callCreatorJid: CompanionCreator,
                rawSelfLid: NormalizedSelf);

            Assert.Equal(CompanionCreator, self);
        }

        [Fact]
        public void Inbound_media_self_lid_uses_raw_self_not_creator()
        {
            string self = CallMediaIdentity.ResolveSelfLid(
                inbound: true,
                callCreatorJid: PeerDevice,
                rawSelfLid: CompanionCreator);

            Assert.Equal(CompanionCreator, self);
        }

        [Fact]
        public void Prefer_qualified_keeps_device_when_signal_is_bare()
        {
            Assert.Equal(
                PeerDevice,
                CallMediaIdentity.PreferQualifiedPeer(PeerDevice, PeerBare));
        }

        [Fact]
        public void Prefer_qualified_upgrades_to_signaled_device()
        {
            Assert.Equal(
                PeerDevice,
                CallMediaIdentity.PreferQualifiedPeer(PeerBare, PeerDevice));
        }

        [Fact]
        public void Outbound_accept_rekey_ignores_caller_when_it_is_call_creator()
        {
            // Live bug: CallerJid fell back to call-creator → rekeyed recv to self.
            string peer = CallMediaIdentity.ResolveAnsweringPeerForRekey(
                currentPeerLid: PeerBare,
                answeringFrom: PeerBare,
                callerJid: CompanionCreator,
                callCreatorJid: CompanionCreator,
                relayPeerJid: null);

            Assert.Equal(PeerBare, peer);
            Assert.True(CallMediaIdentity.IsSameLidAccount(CompanionCreator, NormalizedSelf));
            Assert.False(CallMediaIdentity.IsSameLidAccount(PeerBare, CompanionCreator));
        }

        [Fact]
        public void Outbound_accept_rekey_keeps_peer_when_chat_jid_missing()
        {
            string peer = CallMediaIdentity.ResolveAnsweringPeerForRekey(
                currentPeerLid: PeerBare,
                answeringFrom: null,
                callerJid: CompanionCreator,
                callCreatorJid: CompanionCreator,
                relayPeerJid: null);

            Assert.Equal(PeerBare, peer);
        }

        [Fact]
        public void Same_e2e_participant_treats_bare_lid_as_device_zero()
        {
            Assert.True(CallMediaIdentity.SameE2EParticipant(PeerBare, PeerBare));
            Assert.True(CallMediaIdentity.SameE2EParticipant(PeerBare, "103264016146665:0@lid"));
            Assert.False(CallMediaIdentity.SameE2EParticipant(PeerBare, PeerDevice));
        }

        [Theory]
        [InlineData(false, false, false, false)]
        [InlineData(true, false, false, false)]
        [InlineData(false, true, false, false)]
        [InlineData(true, true, false, true)]
        [InlineData(true, true, true, false)]
        public void Outbound_mute_v2_waits_for_media_and_peer_preaccept(
            bool mediaStarted,
            bool peerPrepared,
            bool alreadySent,
            bool expected)
        {
            // Live dump: mute fired before preaccept; peer then looped transport.
            Assert.Equal(
                expected,
                OutboundMuteV2Timing.ShouldSend(mediaStarted, peerPrepared, alreadySent));
        }
    }
}
