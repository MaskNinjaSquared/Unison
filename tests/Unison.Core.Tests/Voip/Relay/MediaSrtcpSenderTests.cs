using Unison.Voip.Engine.Crypto;
using Unison.Voip.Engine.Relay;
using Unison.Voip.Engine.Rtp;
using Xunit;

namespace Unison.Core.Tests.Voip.Relay
{
    public sealed class MediaSrtcpSenderTests
    {
        private const string SelfLid = "274401232732233:4@lid";
        private const uint Ssrc = 0xAABBCCDD;

        [Fact]
        public void ProtectSenderReport_is_authentic_under_e2e_srtcp_keys()
        {
            byte[] callKey = Iota32();
            var sender = new MediaSrtcpSender(callKey, SelfLid, Ssrc);
            var stats = new RtcpSenderStats
            {
                PacketsSent = 3,
                OctetsSent = 120,
                RtpTimestamp = 2880
            };

            byte[] packet = sender.ProtectSenderReport(stats, 1_700_000_000_123);
            Assert.NotNull(packet);
            Assert.True(packet.Length > RtcpPacket.SenderReportLen);

            E2eSrtpKeys keys = E2eSrtp.DeriveE2eSrtcpKeys(
                callKey,
                SsrcDerivation.FormatE2ESrtpParticipantID(SelfLid));
            byte[] plain;
            uint index;
            Assert.True(E2eSrtp.TryUnprotectSrtcp(keys, Ssrc, packet, out plain, out index));
            Assert.Equal(1u, index);
            Assert.Equal(200, plain[1]); // PT Sender Report
        }

        [Fact]
        public void ProtectSenderReport_advances_srtcp_index()
        {
            byte[] callKey = Iota32();
            var sender = new MediaSrtcpSender(callKey, SelfLid, Ssrc);
            var stats = new RtcpSenderStats();

            byte[] first = sender.ProtectSenderReport(stats, 1000);
            byte[] second = sender.ProtectSenderReport(stats, 2000);

            E2eSrtpKeys keys = E2eSrtp.DeriveE2eSrtcpKeys(
                callKey,
                SsrcDerivation.FormatE2ESrtpParticipantID(SelfLid));
            byte[] plain;
            uint index1;
            uint index2;
            Assert.True(E2eSrtp.TryUnprotectSrtcp(keys, Ssrc, first, out plain, out index1));
            Assert.True(E2eSrtp.TryUnprotectSrtcp(keys, Ssrc, second, out plain, out index2));
            Assert.Equal(1u, index1);
            Assert.Equal(2u, index2);
        }

        [Fact]
        public void ProtectCompact208_is_26_bytes_on_the_wire()
        {
            const uint peerSsrc = 0xDCE50599;
            byte[] callKey = Iota32();
            var sender = new MediaSrtcpSender(callKey, SelfLid, Ssrc);

            byte[] packet = sender.ProtectCompact208(peerSsrc);
            Assert.Equal(12 + RtcpPacket.SrtcpTrailerLen, packet.Length);
            Assert.Equal(208, packet[1]);

            E2eSrtpKeys keys = E2eSrtp.DeriveE2eSrtcpKeys(
                callKey,
                SsrcDerivation.FormatE2ESrtpParticipantID(SelfLid));
            byte[] plain;
            uint index;
            Assert.True(E2eSrtp.TryUnprotectSrtcp(keys, Ssrc, packet, out plain, out index));
            Assert.Equal(RtcpPacket.BuildCompactRtcp208(Ssrc, peerSsrc), plain);
        }

        [Fact]
        public void ProtectCompact209_is_22_bytes_on_the_wire()
        {
            byte[] callKey = Iota32();
            var sender = new MediaSrtcpSender(callKey, SelfLid, Ssrc);

            byte[] packet = sender.ProtectCompact209();
            Assert.Equal(8 + RtcpPacket.SrtcpTrailerLen, packet.Length);
            Assert.Equal(209, packet[1]);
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
