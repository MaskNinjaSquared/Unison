// =============================================================================
// CallStanzaBuilders
//
// Outbound <call> wrappers for preaccept / accept / reject / terminate.
// Ports: meowcaller signaling/stanza.go + Baileys rejectCall (MD companion attrs).
// Child order is load-bearing (server 439 when wrong).
// =============================================================================
using System;
using System.Collections.Generic;
using Unison.Baileys.Protocol;

namespace Unison.Socket.UseCases.Calls
{
    public static class CallStanzaBuilders
    {
        /// <summary>
        /// meowcaller <c>CapabilityOffer</c> (offer / video preaccept). Byte 4 is 0xe0;
        /// each set bit claims a capability, so never set one we do not implement.
        /// </summary>
        public static readonly byte[] CapabilityOfferBlob =
            { 0x01, 0x05, 0xf7, 0x09, 0xe0, 0xbb, 0x13 };

        /// <summary>meowcaller <c>CapabilityPreaccept</c> (audio preaccept).</summary>
        public static readonly byte[] CapabilityPreacceptBlob =
            { 0x01, 0x05, 0xf7, 0x09, 0xe0, 0xbb, 0x07 };

        /// <summary>
        /// Eager prep on inbound offer (meowcaller <c>sendPreaccept</c>):
        /// audio(16000) → encopt → capability(Preaccept blob).
        /// Wrapper <c>from</c>: pass device-qualified <c>Me.Lid</c> (Unison does not inject identity
        /// on send). Never PN <c>Me.Id</c>. Mute/terminate still omit <c>from</c>.
        /// </summary>
        public static BinaryNode BuildPreaccept(
            string callId,
            string toJid,
            string callCreatorJid,
            string stanzaId,
            string meJid = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));
            Require(stanzaId, nameof(stanzaId));

            var children = new List<BinaryNode>
            {
                AudioOpus("16000"),
                new BinaryNode(
                    "encopt",
                    new Dictionary<string, string> { { "keygen", "2" } }),
                new BinaryNode(
                    "capability",
                    new Dictionary<string, string> { { "ver", "1" } },
                    CapabilityPreacceptBlob)
            };

            var action = new BinaryNode(
                "preaccept",
                ActionAttrs(callId, callCreatorJid),
                children);
            return WrapCall(toJid, action, meJid, stanzaId);
        }

        /// <summary>
        /// Minimal inbound <c>accept</c> (meowcaller <c>BuildAccept</c> without relay yet):
        /// audio → [video] → net medium=2 → encopt → metadata.
        /// Wrapper <c>from</c>: device-qualified <c>Me.Lid</c> so the phone rekeys recv to our
        /// companion. Never PN <c>Me.Id</c> (peer keys break vs SelfLid:device).
        /// </summary>
        public static BinaryNode BuildAccept(
            string callId,
            string toJid,
            string callCreatorJid,
            string stanzaId,
            bool isVideo = false,
            string meJid = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));
            Require(stanzaId, nameof(stanzaId));

            var children = new List<BinaryNode> { AudioOpus("16000") };
            if (isVideo)
            {
                children.Add(new BinaryNode(
                    "video",
                    new Dictionary<string, string>
                    {
                        { "dec", "H264" },
                        { "device_orientation", "0" }
                    }));
            }

            children.Add(new BinaryNode(
                "net",
                new Dictionary<string, string> { { "medium", "2" } }));
            children.Add(new BinaryNode(
                "encopt",
                new Dictionary<string, string> { { "keygen", "2" } }));
            children.Add(new BinaryNode(
                "metadata",
                new Dictionary<string, string>
                {
                    { "peer_abtest_bucket_id_list", "125208,94276" }
                }));

            var action = new BinaryNode(
                "accept",
                ActionAttrs(callId, callCreatorJid),
                children);
            return WrapCall(toJid, action, meJid, stanzaId);
        }

        /// <summary>
        /// Baileys <c>rejectCall</c> + meowcaller <c>BuildReject</c>:
        /// <c>&lt;call id from=me to=peer&gt;&lt;reject call-id call-creator count="0"/&gt;&lt;/call&gt;</c>
        /// </summary>
        public static BinaryNode BuildReject(
            string callId,
            string toJid,
            string callCreatorJid,
            string meJid = null,
            string stanzaId = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));

            var action = new BinaryNode(
                "reject",
                new Dictionary<string, string>
                {
                    { "call-id", callId },
                    { "call-creator", callCreatorJid },
                    // Baileys rejectCall always sends count="0".
                    { "count", "0" }
                });

            return WrapCall(toJid, action, meJid, stanzaId);
        }

        /// <summary>
        /// meowcaller <c>BuildTransport</c> / WACRG SIG-05:
        /// optional <c>te priority=1</c> then <c>net medium=2</c>
        /// (<c>protocol=0</c> omitted only when <c>transport-message-type=9</c>).
        /// </summary>
        public static BinaryNode BuildTransport(
            string callId,
            string toJid,
            string callCreatorJid,
            string transportMessageType = null,
            string p2pCandRound = null,
            byte[] relayTe = null,
            string stanzaId = null,
            string meJid = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));

            var attrs = new Dictionary<string, string>
            {
                { "call-id", callId },
                { "call-creator", callCreatorJid }
            };
            if (!string.IsNullOrEmpty(p2pCandRound))
            {
                attrs["p2p-cand-round"] = p2pCandRound;
            }

            if (!string.IsNullOrEmpty(transportMessageType))
            {
                attrs["transport-message-type"] = transportMessageType;
            }

            var children = new List<BinaryNode>();
            if (relayTe != null && relayTe.Length > 0)
            {
                children.Add(new BinaryNode(
                    "te",
                    new Dictionary<string, string> { { "priority", "1" } },
                    relayTe));
            }

            var netAttrs = new Dictionary<string, string> { { "medium", "2" } };
            if (!string.Equals(transportMessageType, "9", StringComparison.Ordinal))
            {
                netAttrs["protocol"] = "0";
            }

            children.Add(new BinaryNode("net", netAttrs));
            var action = new BinaryNode("transport", attrs, children);
            return WrapCall(toJid, action, meJid, stanzaId);
        }

        /// <summary>
        /// meowcaller <c>BuildMuteV2</c>:
        /// <c>&lt;call to=…&gt;&lt;mute_v2 call-id call-creator mute-state/&gt;&lt;/call&gt;</c>.
        /// First outbound <c>mute-state=0</c> unlocks the callee's deferred accept.
        /// </summary>
        public static BinaryNode BuildMuteV2(
            string callId,
            string toJid,
            string callCreatorJid,
            string muteState,
            string stanzaId = null,
            string meJid = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));
            if (string.IsNullOrEmpty(muteState))
            {
                throw new ArgumentException("muteState is required", nameof(muteState));
            }

            var action = new BinaryNode(
                "mute_v2",
                new Dictionary<string, string>
                {
                    { "call-id", callId },
                    { "call-creator", callCreatorJid },
                    { "mute-state", muteState }
                });
            return WrapCall(toJid, action, meJid, stanzaId);
        }

        /// <summary>
        /// <c>&lt;call id to=…&gt;&lt;terminate call-id call-creator [reason]/gt;&lt;/call&gt;</c>
        /// </summary>
        public static BinaryNode BuildTerminate(
            string callId,
            string toJid,
            string callCreatorJid,
            string reason = null,
            string meJid = null,
            string stanzaId = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));

            var attrs = new Dictionary<string, string>
            {
                { "call-id", callId },
                { "call-creator", callCreatorJid }
            };
            if (!string.IsNullOrEmpty(reason))
            {
                attrs["reason"] = reason;
            }

            var action = new BinaryNode("terminate", attrs);
            return WrapCall(toJid, action, meJid, stanzaId);
        }

        /// <summary>One per-device encrypted callKey entry inside an offer (meowcaller OfferDeviceKey).</summary>
        public sealed class OfferDeviceKey
        {
            public string DeviceJid { get; set; }

            public byte[] Ciphertext { get; set; }

            /// <summary>"pkmsg" or "msg".</summary>
            public string EncType { get; set; }
        }

        /// <summary>
        /// meowcaller <c>BuildOffer</c> child order:
        /// [privacy] → audio(8k) → audio(16k) → [video] → net medium=3 → capability →
        /// destination|enc → encopt → [device-identity].
        /// Wrapper <c>from</c> omitted (caller); <c>id</c> required for server ack.
        /// </summary>
        public static BinaryNode BuildOffer(
            string callId,
            string toJid,
            string callCreatorJid,
            string stanzaId,
            IReadOnlyList<OfferDeviceKey> deviceKeys,
            byte[] privacyToken = null,
            byte[] capability = null,
            byte[] deviceIdentity = null,
            bool isVideo = false)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));
            Require(stanzaId, nameof(stanzaId));
            if (deviceKeys == null || deviceKeys.Count == 0)
            {
                throw new ArgumentException("At least one device key is required", nameof(deviceKeys));
            }

            var children = new List<BinaryNode>();
            if (privacyToken != null && privacyToken.Length > 0)
            {
                children.Add(new BinaryNode("privacy", null, privacyToken));
            }

            children.Add(AudioOpus("8000"));
            children.Add(AudioOpus("16000"));
            if (isVideo)
            {
                // meowcaller videoOfferNode: 1:1 uses 0×0 and enc=h.264 (1920×1080
                // makes the peer answer without rendering).
                children.Add(new BinaryNode(
                    "video",
                    new Dictionary<string, string>
                    {
                        { "enc", "h.264" },
                        { "dec", "H264" },
                        { "screen_width", "0" },
                        { "screen_height", "0" },
                        { "device_orientation", "0" }
                    }));
            }

            children.Add(new BinaryNode(
                "net",
                new Dictionary<string, string> { { "medium", "3" } }));

            byte[] cap = capability ?? CapabilityOfferBlob;
            if (isVideo &&
                cap != null &&
                cap.Length == CapabilityOfferBlob.Length)
            {
                bool same = true;
                for (int i = 0; i < cap.Length; i++)
                {
                    if (cap[i] != CapabilityOfferBlob[i])
                    {
                        same = false;
                        break;
                    }
                }

                if (same)
                {
                    cap = new byte[] { 0x01, 0x05, 0xf7, 0x09, 0xe0, 0xfa, 0x13 };
                }
            }

            if (cap != null && cap.Length > 0)
            {
                children.Add(new BinaryNode(
                    "capability",
                    new Dictionary<string, string> { { "ver", "1" } },
                    cap));
            }

            if (deviceKeys.Count > 1)
            {
                var tos = new List<BinaryNode>(deviceKeys.Count);
                for (int i = 0; i < deviceKeys.Count; i++)
                {
                    OfferDeviceKey dk = deviceKeys[i];
                    tos.Add(new BinaryNode(
                        "to",
                        new Dictionary<string, string> { { "jid", dk.DeviceJid } },
                        new List<BinaryNode> { EncNode(dk) }));
                }

                children.Add(new BinaryNode("destination", null, tos));
            }
            else
            {
                children.Add(EncNode(deviceKeys[0]));
            }

            children.Add(new BinaryNode(
                "encopt",
                new Dictionary<string, string> { { "keygen", "2" } }));

            if (deviceIdentity != null && deviceIdentity.Length > 0)
            {
                children.Add(new BinaryNode("device-identity", null, deviceIdentity));
            }

            var action = new BinaryNode(
                "offer",
                ActionAttrs(callId, callCreatorJid),
                children);
            return WrapCall(toJid, action, meJid: null, stanzaId: stanzaId);
        }

        private static BinaryNode EncNode(OfferDeviceKey dk)
        {
            if (dk == null || string.IsNullOrEmpty(dk.DeviceJid))
            {
                throw new ArgumentException("Offer device key is incomplete");
            }

            return new BinaryNode(
                "enc",
                new Dictionary<string, string>
                {
                    { "v", "2" },
                    { "type", string.IsNullOrEmpty(dk.EncType) ? "msg" : dk.EncType },
                    { "count", "0" }
                },
                dk.Ciphertext ?? new byte[0]);
        }

        /// <summary>
        /// Mid-call <c>&lt;call&gt;&lt;video state=…/&gt;&lt;/call&gt;</c> (meowcaller
        /// <c>BuildVideoStateWithParams</c>). Upgrade request v2 sets <c>voip_settings=video</c>.
        /// </summary>
        public static BinaryNode BuildVideoState(
            string callId,
            string toJid,
            string callCreatorJid,
            string stanzaId,
            int state,
            string dec = null,
            int? deviceOrientation = null)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));
            Require(stanzaId, nameof(stanzaId));

            var attrs = new Dictionary<string, string>
            {
                { "call-id", callId },
                { "call-creator", callCreatorJid },
                { "state", state.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            };
            if (!string.IsNullOrEmpty(dec))
            {
                attrs["dec"] = dec;
            }

            if (state == 11)
            {
                attrs["voip_settings"] = "video";
            }

            if (deviceOrientation.HasValue)
            {
                int turns = deviceOrientation.Value;
                if (turns < 0 || turns > 3)
                {
                    turns = 0;
                }

                attrs["device_orientation"] = turns.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            }

            var action = new BinaryNode("video", attrs);
            return WrapCall(toJid, action, meJid: null, stanzaId: stanzaId);
        }

        /// <summary>
        /// Typed ack for an inbound mid-call video stanza (meowcaller <c>BuildVideoAck</c>).
        /// </summary>
        public static bool TryBuildVideoAck(BinaryNode original, out BinaryNode ack)
        {
            ack = null;
            if (original == null ||
                !string.Equals(original.Tag, "call", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string id = original.GetAttribute("id");
            string from = original.GetAttribute("from");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(from))
            {
                return false;
            }

            var attrs = new Dictionary<string, string>
            {
                { "class", "call" },
                { "id", id },
                { "to", from },
                { "type", "video" }
            };
            string participant = original.GetAttribute("participant");
            if (!string.IsNullOrEmpty(participant) &&
                !string.Equals(participant, from, StringComparison.OrdinalIgnoreCase))
            {
                attrs["participant"] = participant;
            }

            string recipient = original.GetAttribute("recipient");
            if (!string.IsNullOrEmpty(recipient))
            {
                attrs["recipient"] = recipient;
            }

            ack = new BinaryNode("ack", attrs);
            return true;
        }

        /// <summary>
        /// Callee half of the relay election (meowcaller <c>onRelayLatency</c>): echoes one
        /// probe as <c>&lt;relaylatency&gt;&lt;te latency relay_name&gt;addr&lt;/te&gt;</c>.
        /// No destination — that is only for the caller.
        /// </summary>
        public static BinaryNode BuildRelayLatency(
            string callId,
            string toJid,
            string callCreatorJid,
            uint latencyMs,
            string relayName,
            byte[] addressBytes,
            string stanzaId)
        {
            Require(callId, nameof(callId));
            Require(toJid, nameof(toJid));
            Require(callCreatorJid, nameof(callCreatorJid));

            var te = new BinaryNode(
                "te",
                new Dictionary<string, string>
                {
                    { "latency", (0x02000000u + latencyMs).ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    { "relay_name", relayName ?? string.Empty }
                },
                addressBytes ?? new byte[0]);

            var action = new BinaryNode(
                "relaylatency",
                ActionAttrs(callId, callCreatorJid),
                new List<BinaryNode> { te });
            return WrapCall(toJid, action, meJid: null, stanzaId: stanzaId);
        }

        private static BinaryNode WrapCall(
            string toJid,
            BinaryNode action,
            string meJid,
            string stanzaId)
        {
            var attrs = new Dictionary<string, string> { { "to", toJid } };
            if (!string.IsNullOrEmpty(stanzaId))
            {
                attrs["id"] = stanzaId;
            }

            // Reject + accept/preaccept set from= explicitly. Mute/terminate/offer omit it.
            // Accept/preaccept must be Me.Lid (:device@lid), never the PN — Unison SendNode
            // does not inject the companion identity the way whatsmeow often does.
            if (!string.IsNullOrEmpty(meJid))
            {
                attrs["from"] = meJid;
            }

            return new BinaryNode(
                "call",
                attrs,
                new List<BinaryNode> { action });
        }

        private static Dictionary<string, string> ActionAttrs(string callId, string callCreatorJid) =>
            new Dictionary<string, string>
            {
                { "call-id", callId },
                { "call-creator", callCreatorJid }
            };

        private static BinaryNode AudioOpus(string rate) =>
            new BinaryNode(
                "audio",
                new Dictionary<string, string>
                {
                    { "enc", "opus" },
                    { "rate", rate }
                });

        private static void Require(string value, string name)
        {
            if (string.IsNullOrEmpty(value))
            {
                throw new ArgumentException(name + " is required", name);
            }
        }
    }
}
