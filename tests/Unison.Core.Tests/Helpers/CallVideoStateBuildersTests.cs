using System.Collections.Generic;
using Unison.Baileys.Protocol;
using Unison.Core.Helpers.Calls;
using Unison.Socket.UseCases.Calls;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class CallVideoStateBuildersTests
    {
        [Fact]
        public void BuildVideoState_upgrade_request_v2_matches_meowcaller()
        {
            BinaryNode node = CallStanzaBuilders.BuildVideoState(
                callId: "ABC",
                toJid: "peer@lid",
                callCreatorJid: "creator@lid",
                stanzaId: "VID1",
                state: CallVideoStates.UpgradeRequestV2,
                dec: CallVideoStates.DecRequest,
                deviceOrientation: 0);

            Assert.Equal("call", node.Tag);
            Assert.Equal("VID1", node.GetAttribute("id"));
            Assert.Equal("peer@lid", node.GetAttribute("to"));
            Assert.Null(node.GetAttribute("from"));

            var children = node.Content as List<BinaryNode>;
            Assert.NotNull(children);
            Assert.Equal("video", children[0].Tag);
            Assert.Equal("ABC", children[0].GetAttribute("call-id"));
            Assert.Equal("creator@lid", children[0].GetAttribute("call-creator"));
            Assert.Equal("11", children[0].GetAttribute("state"));
            Assert.Equal("H264", children[0].GetAttribute("dec"));
            Assert.Equal("video", children[0].GetAttribute("voip_settings"));
            Assert.Equal("0", children[0].GetAttribute("device_orientation"));
        }

        [Fact]
        public void BuildVideoState_accept_omits_orientation_and_voip_settings()
        {
            BinaryNode node = CallStanzaBuilders.BuildVideoState(
                "ABC",
                "peer@lid",
                "creator@lid",
                "VID2",
                CallVideoStates.UpgradeAccept,
                CallVideoStates.DecAccept,
                deviceOrientation: null);

            var video = ((List<BinaryNode>)node.Content)[0];
            Assert.Equal("4", video.GetAttribute("state"));
            Assert.Equal("H264,AV1", video.GetAttribute("dec"));
            Assert.Null(video.GetAttribute("voip_settings"));
            Assert.Null(video.GetAttribute("device_orientation"));
        }

        [Fact]
        public void BuildVideoAck_sets_type_video()
        {
            var original = new BinaryNode(
                "call",
                new Dictionary<string, string>
                {
                    { "id", "ACK1" },
                    { "from", "peer@lid" },
                    { "participant", "other@lid" }
                },
                new List<BinaryNode>
                {
                    new BinaryNode(
                        "video",
                        new Dictionary<string, string> { { "state", "11" } })
                });

            BinaryNode ack;
            Assert.True(CallStanzaBuilders.TryBuildVideoAck(original, out ack));
            Assert.Equal("ack", ack.Tag);
            Assert.Equal("call", ack.GetAttribute("class"));
            Assert.Equal("ACK1", ack.GetAttribute("id"));
            Assert.Equal("peer@lid", ack.GetAttribute("to"));
            Assert.Equal("video", ack.GetAttribute("type"));
            Assert.Equal("other@lid", ack.GetAttribute("participant"));
        }

        [Fact]
        public void BuildOffer_one_to_one_video_uses_zero_geometry_and_h_dot_264()
        {
            BinaryNode node = CallStanzaBuilders.BuildOffer(
                "ABC",
                "peer@s.whatsapp.net",
                "me@s.whatsapp.net",
                "OFF1",
                new[]
                {
                    new CallStanzaBuilders.OfferDeviceKey
                    {
                        DeviceJid = "peer:0@s.whatsapp.net",
                        Ciphertext = new byte[] { 1 },
                        EncType = "pkmsg"
                    }
                },
                isVideo: true);

            var offer = ((List<BinaryNode>)node.Content)[0];
            var body = (List<BinaryNode>)offer.Content;
            BinaryNode video = null;
            foreach (BinaryNode child in body)
            {
                if (child.Tag == "video")
                {
                    video = child;
                    break;
                }
            }

            Assert.NotNull(video);
            Assert.Equal("h.264", video.GetAttribute("enc"));
            Assert.Equal("H264", video.GetAttribute("dec"));
            Assert.Equal("0", video.GetAttribute("screen_width"));
            Assert.Equal("0", video.GetAttribute("screen_height"));
        }
    }
}
