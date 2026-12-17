// =============================================================================
// CallHandler
//
// Incoming calls, and the several ways they end.
//
// Only the first stanza of a call describes it. The one that ends it says the
// call is over and nothing else, so whether the user just missed a video call or
// a voice call is knowledge that has to be carried forward from the offer - that
// is what the cache is for, and why it is keyed by call id rather than by
// caller. Entries expire because a call that was never answered and never
// terminated should not be remembered forever.
//
// Ports: rc14 handleCall and getCallStatusFromNode in src/Socket/messages-recv.ts
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Events;
using Unison.Socket.Models;
using Unison.Socket.UseCases.Messages;
using Unison.Socket.Utils;

namespace Unison.Socket.Notifications
{
    public sealed class CallHandler
    {
        private readonly IWaEventBus _events;
        private readonly SendMessageAckUseCase _ack;
        private readonly TtlCache<CallOffer> _offers = new TtlCache<CallOffer>(TimeSpan.FromMinutes(5));
        private readonly ISocketLog _log;
        private readonly CallKeyDecryptor _callKeys;

        /// <param name="callKeys">Null leaves CallOffer.CallKey empty (no media possible).</param>
        public CallHandler(
            IWaEventBus events,
            SendMessageAckUseCase ack,
            ISocketLog log = null,
            CallKeyDecryptor callKeys = null)
        {
            if (events == null)
            {
                throw new ArgumentNullException(nameof(events));
            }

            if (ack == null)
            {
                throw new ArgumentNullException(nameof(ack));
            }

            _events = events;
            _ack = ack;
            _log = log ?? NullSocketLog.Instance;
            _callKeys = callKeys;
        }

        public async Task HandleAsync(BinaryNode node)
        {
            if (node == null)
            {
                return;
            }

            try
            {
                var call = Read(node);
                if (call != null)
                {
                    await AttachCallKeyAsync(node, call).ConfigureAwait(false);
                    await _events.EmitAsync(
                        WaEventKind.Call,
                        new List<CallOffer> { call }).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _log.Error("[Call] Failed to handle a call node", ex);
            }
            finally
            {
                // Mid-call <video> needs type=video (meowcaller BuildVideoAck).
                BinaryNode toAck = IsStandaloneVideoAction(node)
                    ? StampCallAckType(node, "video")
                    : node;
                await _ack.ExecuteAsync(toAck).ConfigureAwait(false);
            }
        }

        private static bool IsStandaloneVideoAction(BinaryNode node)
        {
            if (node == null)
            {
                return false;
            }

            var children = node.GetAllChildren();
            return children != null &&
                   children.Count > 0 &&
                   string.Equals(children[0].Tag, "video", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Shallow call node with <c>type</c> set so <c>StanzaAck</c> stamps the video ack.
        /// </summary>
        private static BinaryNode StampCallAckType(BinaryNode node, string type)
        {
            var attrs = new Dictionary<string, string>();
            if (node.Attrs != null)
            {
                foreach (var pair in node.Attrs)
                {
                    attrs[pair.Key] = pair.Value;
                }
            }

            attrs["type"] = type;
            return new BinaryNode(node.Tag, attrs, node.Content);
        }

        private CallOffer Read(BinaryNode node)
        {
            var children = node.GetAllChildren();
            if (children == null || children.Count == 0)
            {
                return null;
            }

            var info = children[0];
            var status = CallStatusReader.Read(info);

            // Status replies: prefer the action's from, then the outer <call from>
            // (answering peer). Do not fall back to call-creator first — on outbound
            // accept that is us and poisoned media RekeyRecv to our own LID.
            var from = info.GetAttribute("from");
            if (string.IsNullOrEmpty(from))
            {
                from = node.GetAttribute("from");
            }

            if (string.IsNullOrEmpty(from))
            {
                from = info.GetAttribute("call-creator");
            }

            var call = new CallOffer
            {
                Id = info.GetAttribute("call-id"),
                From = from,
                ChatId = node.GetAttribute("from"),
                Status = status,
                Date = ParseLong(node.GetAttribute("t")),
                Offline = !string.IsNullOrEmpty(node.GetAttribute("offline")),
                DurationSeconds = ReadDurationSeconds(info),
                ActionTag = info.Tag,
                Reason = FirstNonEmpty(
                    info.GetAttribute("reason"),
                    info.GetAttribute("terminate_reason")),
                MuteState = info.GetAttribute("mute-state"),
                TransportMessageType = info.GetAttribute("transport-message-type"),
                P2pCandRound = info.GetAttribute("p2p-cand-round"),
                HasEncryptedPayload = info.GetChild("enc") != null,
                OpaqueChildCount = CountChildren(info),
                CallCreator = info.GetAttribute("call-creator"),
                Relay = CallRelayParser.FindRelay(info),
                RelayLatencyProbes = CallRelayParser.ReadLatencyProbes(info)
            };

            // Log every action (preaccept/relaylatency included) — otherwise outbound
            // dialing looks "stuck" when the peer actually rang and we dropped the tags.
            if (string.Equals(info.Tag, "video", StringComparison.OrdinalIgnoreCase))
            {
                call.VideoState = ParseInt(info.GetAttribute("state"));
                string orientation = info.GetAttribute("device_orientation");
                if (orientation != null)
                {
                    call.VideoOrientation = ParseInt(orientation);
                    call.HasVideoOrientation = true;
                }

                call.VideoDec = info.GetAttribute("dec");
            }

            if (status == CallStatus.Offer)
            {
                call.IsVideo = info.GetChild("video") != null;
                call.GroupJid = info.GetAttribute("group-jid");
                call.IsGroup = info.GetAttribute("type") == "group" || !string.IsNullOrEmpty(call.GroupJid);

                if (!string.IsNullOrEmpty(call.Id))
                {
                    _offers.Set(call.Id, call);
                }

                _log.Info(
                    "[Call] status " + (info.Tag ?? "-") +
                    " callId=" + (call.Id ?? "-") +
                    " statusEnum=" + status +
                    " video=" + call.IsVideo +
                    " from=" + (call.ChatId ?? call.From ?? "-") +
                    " creator=" + (call.CallCreator ?? "-"));
                return call;
            }

            _log.Info(
                "[Call] status " + (info.Tag ?? "-") +
                " callId=" + (call.Id ?? "-") +
                " statusEnum=" + status +
                " reason=" + (call.Reason ?? "-") +
                " from=" + (call.ChatId ?? call.From ?? "-") +
                " creator=" + (call.CallCreator ?? "-") +
                (info.Tag == "transport"
                    ? " type=" + (call.TransportMessageType ?? "-") +
                      " round=" + (call.P2pCandRound ?? "-") +
                      " kids=" + call.OpaqueChildCount +
                      " teBytes=" + TeContentLength(info)
                    : string.Empty));

            // Carry the media type forward from the offer, which is the only stanza that stated it.
            CallOffer offer;
            if (!string.IsNullOrEmpty(call.Id) && _offers.TryGet(call.Id, out offer) && offer != null)
            {
                call.IsVideo = offer.IsVideo;
                call.IsGroup = offer.IsGroup;
                call.GroupJid = offer.GroupJid;
            }
            else if (info.Tag == "offer" || info.Tag == "offer_notice")
            {
                // Ended-offer notice with no live offer cached still states its own media type.
                call.IsVideo = info.GetChild("video") != null;
            }

            // Keep the offer cache across engine controls (mute_v2 / video / relay…);
            // only terminal statuses forget the media type.
            if (!string.IsNullOrEmpty(call.Id) &&
                status != CallStatus.Ringing &&
                status != CallStatus.Control &&
                status != CallStatus.Offer)
            {
                _offers.Remove(call.Id);
            }

            return call;
        }

        /// <summary>1:1 offers only: group calls key from the group epoch, not an offer enc.</summary>
        private async Task AttachCallKeyAsync(BinaryNode node, CallOffer call)
        {
            if (_callKeys == null || call.Status != CallStatus.Offer || call.IsGroup || !call.HasEncryptedPayload)
            {
                return;
            }

            BinaryNode info = node.GetAllChildren()[0];
            call.CallKey = await _callKeys
                .TryDecryptAsync(info, node.GetAttribute("from"), call.CallCreator)
                .ConfigureAwait(false);
        }

        private static int CountChildren(BinaryNode info)
        {
            if (info == null)
            {
                return 0;
            }

            var children = info.GetAllChildren();
            return children == null ? 0 : children.Count;
        }

        /// <summary>Binary length of the first &lt;te&gt; child (0 when absent).</summary>
        private static int TeContentLength(BinaryNode info)
        {
            if (info == null)
            {
                return 0;
            }

            BinaryNode te = info.GetChild("te");
            if (te == null)
            {
                return 0;
            }

            byte[] body = te.GetContentBytes();
            return body == null ? 0 : body.Length;
        }

        private static long ParseLong(string value)
        {
            long parsed;
            return long.TryParse(value, out parsed) ? parsed : 0;
        }

        private static int ParseInt(string value)
        {
            int parsed;
            return int.TryParse(value, out parsed) ? parsed : 0;
        }

        private static string FirstNonEmpty(string a, string b)
        {
            if (!string.IsNullOrEmpty(a))
            {
                return a;
            }

            return string.IsNullOrEmpty(b) ? null : b;
        }

        /// <summary>
        /// Best-effort duration from terminate/accept attrs (WACRG SIG-14: seconds).
        /// Upper layers normalize millisecond lookalikes via CallWireMetrics.
        /// </summary>
        private static int ReadDurationSeconds(BinaryNode info)
        {
            if (info == null)
            {
                return 0;
            }

            string raw = info.GetAttribute("duration");
            if (string.IsNullOrEmpty(raw))
            {
                raw = info.GetAttribute("audio_duration");
            }

            if (string.IsNullOrEmpty(raw))
            {
                raw = info.GetAttribute("secs");
            }

            long parsed;
            if (!long.TryParse(raw, out parsed) || parsed <= 0 || parsed > int.MaxValue)
            {
                return 0;
            }

            return (int)parsed;
        }
    }
}
