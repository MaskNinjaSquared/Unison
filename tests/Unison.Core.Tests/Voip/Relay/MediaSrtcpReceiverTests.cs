using Unison.Voip.Engine.Relay;
using Unison.Voip.Engine.Rtp;
using Xunit;

namespace Unison.Core.Tests.Voip.Relay
{
    public sealed class MediaSrtcpReceiverTests
    {
        private const string PeerLid = "254416800211108:0@lid";
        private const uint PeerSsrc = 0x0BADF00D;

        [Fact]
        public void TryUnprotect_accepts_peer_sender_report()
        {
            byte[] callKey = Iota32();
            var sender = new MediaSrtcpSender(callKey, PeerLid, PeerSsrc);
            byte[] packet = sender.ProtectSenderReport(
                new RtcpSenderStats { PacketsSent = 1, OctetsSent = 20, RtpTimestamp = 960 },
                1_700_000_000_000);

            var receiver = new MediaSrtcpReceiver(callKey, PeerLid);
            byte[] plain;
            uint index;
            Assert.True(receiver.TryUnprotect(PeerSsrc, packet, out plain, out index));
            Assert.Equal(1u, index);
            Assert.Equal(200, plain[1]);
        }

        [Fact]
        public void TryUnprotect_rejects_wrong_peer_lid()
        {
            byte[] callKey = Iota32();
            var sender = new MediaSrtcpSender(callKey, PeerLid, PeerSsrc);
            byte[] packet = sender.ProtectSenderReport(new RtcpSenderStats(), 1000);

            var receiver = new MediaSrtcpReceiver(callKey, "99999:0@lid");
            byte[] plain;
            uint index;
            Assert.False(receiver.TryUnprotect(PeerSsrc, packet, out plain, out index));
        }

        private static byte[] Iota32()
        {
            var key = new byte[32];
            for (int i = 0; i < key.Length; i++)
            {
                key[i] = (byte)i;
            }

            return key;
        }
    }
}
