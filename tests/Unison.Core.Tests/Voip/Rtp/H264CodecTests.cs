using System.Collections.Generic;
using Unison.Voip.Engine.Rtp;
using Xunit;

namespace Unison.Core.Tests.Voip.Rtp
{
    public sealed class H264CodecTests
    {
        [Fact]
        public void SplitAnnexB_finds_nal_units()
        {
            // Trailing 0x00 before the next start code is trimmed (meowcaller SplitAnnexB).
            byte[] stream =
            {
                0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x0a,
                0x00, 0x00, 0x01, 0x65, 0x88, 0x84
            };

            List<byte[]> nalus = H264Codec.SplitAnnexB(stream);
            Assert.Equal(2, nalus.Count);
            Assert.Equal(new byte[] { 0x67, 0x42, 0x0a }, nalus[0]);
            Assert.Equal(new byte[] { 0x65, 0x88, 0x84 }, nalus[1]);
        }

        [Fact]
        public void PackageNalu_small_stays_single()
        {
            byte[] nalu = { 0x67, 0x42, 0x00, 0x0a };
            List<byte[]> packets = H264Codec.PackageNalu(nalu);
            Assert.Single(packets);
            Assert.Equal(nalu, packets[0]);
        }

        [Fact]
        public void PackageNalu_large_uses_fua_round_trip()
        {
            var nalu = new byte[H264Codec.MtuPayloadMax + 50];
            nalu[0] = 0x65;
            for (int i = 1; i < nalu.Length; i++)
            {
                nalu[i] = (byte)(i & 0xff);
            }

            List<byte[]> packets = H264Codec.PackageNalu(nalu);
            Assert.True(packets.Count > 1);

            var depay = new H264Depacketizer();
            var rebuilt = new List<byte>();
            for (int i = 0; i < packets.Count; i++)
            {
                foreach (byte[] part in depay.Depacketize(packets[i]))
                {
                    rebuilt.AddRange(part);
                }
            }

            Assert.Equal(nalu, rebuilt.ToArray());
        }

        [Fact]
        public void AccessUnitAssembler_emits_on_marker()
        {
            var assembler = new H264AccessUnitAssembler();
            byte[] nalu = { 0x65, 0x01, 0x02 };
            List<byte[]> packets = H264Codec.PackageNalu(nalu);
            Assert.Single(packets);

            var mid = assembler.Push(1, marker: false, packets[0]);
            Assert.False(mid.Item2);

            // Same sequence again would be wrong; feed next seq with marker.
            assembler.Reset();
            var done = assembler.Push(10, marker: true, packets[0]);
            Assert.True(done.Item2);
            Assert.NotNull(done.Item1);
            Assert.True(H264Codec.AccessUnitHasIdr(done.Item1));
        }

        [Fact]
        public void PackageStapA_aggregates_two_small_nalus()
        {
            byte[] a = { 0x67, 0x42 };
            byte[] b = { 0x68, 0xce };
            byte[] stap = H264Codec.PackageStapA(new[] { a, b });
            Assert.NotNull(stap);
            Assert.Equal(H264Codec.StapAType, stap[0] & 0x1f);

            var depay = new H264Depacketizer();
            List<byte[]> outNalus = depay.Depacketize(stap);
            Assert.Equal(2, outNalus.Count);
            Assert.Equal(a, outNalus[0]);
            Assert.Equal(b, outNalus[1]);
        }
    }
}
