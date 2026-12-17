// =============================================================================
// OfferCallUseCase
//
// Places a 1:1 audio offer (meowcaller placeCall): discover peer devices, mint
// callKey, Signal-encrypt Message{Call{CallKey}} per device, BuildOffer, send.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Google.Protobuf;
using Unison.Baileys.Client;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Messages;
using Unison.Socket.Signal;
using Unison.Socket.Session;
using Unison.Socket.UseCases.Messages;
using Unison.Socket.WABinary;

namespace Unison.Socket.UseCases.Calls
{
    public sealed class OfferCallUseCase
    {
        private readonly ConnectionHandler _connection;
        private readonly ISignalRepository _signal;
        private readonly GetUSyncDevicesUseCase _devices;
        private readonly AssertSessionsUseCase _assertSessions;
        private readonly AuthState _auth;
        private readonly Func<string> _meId;
        private readonly Func<string> _meLid;
        private readonly Func<string, Task<byte[]>> _privacyToken;
        private readonly ISocketLog _log;

        public OfferCallUseCase(
            ConnectionHandler connection,
            ISignalRepository signal,
            GetUSyncDevicesUseCase devices,
            AuthState auth,
            Func<string> meId,
            Func<string> meLid,
            Func<string, Task<byte[]>> privacyToken = null,
            ISocketLog log = null,
            AssertSessionsUseCase assertSessions = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _signal = signal ?? throw new ArgumentNullException(nameof(signal));
            _devices = devices ?? throw new ArgumentNullException(nameof(devices));
            _assertSessions = assertSessions;
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _meId = meId ?? (() => null);
            _meLid = meLid ?? (() => null);
            _privacyToken = privacyToken;
            _log = log ?? NullSocketLog.Instance;
        }

        /// <summary>
        /// Sends an offer to <paramref name="peerJid"/> (PN or LID).
        /// meowcaller placeCall: resolve to peer LID, then device-fanout encrypt.
        /// </summary>
        public Task<OfferCallResult> ExecuteAsync(string peerJid) =>
            ExecuteAsync(peerJid, isVideo: false);

        /// <summary>
        /// Sends an offer to <paramref name="peerJid"/>. When <paramref name="isVideo"/>,
        /// BuildOffer includes the 1:1 <c>&lt;video&gt;</c> child (meowcaller opts.Video).
        /// </summary>
        public async Task<OfferCallResult> ExecuteAsync(string peerJid, bool isVideo)
        {
            if (string.IsNullOrWhiteSpace(peerJid))
            {
                throw new ArgumentException("peerJid is required", nameof(peerJid));
            }

            string meLid = _meLid();
            string meId = _meId();
            // call-creator is the device that placed the call (companion LID keeps :device).
            string creator = !string.IsNullOrEmpty(meLid) ? meLid : meId;
            if (string.IsNullOrEmpty(creator))
            {
                throw new InvalidOperationException("No self identity for call offer.");
            }

            // Modern offers address the peer LID — a PN to= is accepted on the wire then
            // dropped silently (screen dials, peer never rings).
            string peerLid = await ResolvePeerLidAsync(peerJid.Trim()).ConfigureAwait(false);
            _log.Info(
                "[Call] offer resolve peer=" + peerJid.Trim() +
                " → lid=" + peerLid +
                " video=" + isVideo);

            // Fresh usync: a stale cache with devices=1 while the peer has companions causes
            // companions to reject with reason=enc (ciphertext not for their session).
            IReadOnlyList<DeviceJid> devices = await _devices
                .ExecuteAsync(new[] { peerLid }, useCache: false, ignoreZeroDevices: false)
                .ConfigureAwait(false);
            if (devices == null || devices.Count == 0)
            {
                throw new InvalidOperationException(
                    "Peer has no devices (unreachable / not on WhatsApp): " + peerLid);
            }

            var deviceJids = new List<string>(devices.Count);
            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i] != null && !string.IsNullOrEmpty(devices[i].Jid))
                {
                    deviceJids.Add(devices[i].Jid);
                }
            }

            _log.Info(
                "[Call] offer devices=" + deviceJids.Count +
                " list=" + string.Join(",", deviceJids));

            // A desynced ratchet encrypts fine locally then the peer rejects with reason=enc.
            // meowcaller FetchPreKeys-on-failure; we refresh first so the offer is pkmsg+identity.
            if (_assertSessions != null && deviceJids.Count > 0)
            {
                await _signal.DeleteSessionsAsync(deviceJids).ConfigureAwait(false);
                await _assertSessions.ExecuteAsync(deviceJids, force: true).ConfigureAwait(false);
            }

            // meowcaller To: peerLID (account form, no device).
            string toJid = peerLid;

            byte[] callKey = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(callKey);
            }

            var envelope = new global::Proto.Message
            {
                Call = new global::Proto.Message.Types.Call
                {
                    CallKey = ByteString.CopyFrom(callKey)
                }
            };
            byte[] plain = envelope.ToByteArray();

            var keys = new List<CallStanzaBuilders.OfferDeviceKey>(devices.Count);
            bool needIdentity = false;
            for (int i = 0; i < devices.Count; i++)
            {
                DeviceJid device = devices[i];
                if (device == null || string.IsNullOrEmpty(device.Jid))
                {
                    continue;
                }

                EncryptedPayload enc = await EncryptCallKeyForDeviceAsync(device.Jid, plain)
                    .ConfigureAwait(false);
                if (enc == null || enc.Ciphertext == null || enc.Ciphertext.Length == 0)
                {
                    _log.Warn("[Call] offer encrypt failed for " + device.Jid);
                    continue;
                }

                if (enc.IsPreKeyMessage)
                {
                    needIdentity = true;
                }

                keys.Add(new CallStanzaBuilders.OfferDeviceKey
                {
                    DeviceJid = device.Jid,
                    Ciphertext = enc.Ciphertext,
                    EncType = enc.Type
                });
            }

            if (keys.Count == 0)
            {
                throw new InvalidOperationException("Could not encrypt callKey for any peer device.");
            }

            byte[] deviceIdentity = null;
            if (needIdentity && _auth.Account != null)
            {
                deviceIdentity = KeyBundleNodes.EncodeSignedDeviceIdentity(_auth.Account, true);
            }

            byte[] privacyToken = await TryPrivacyTokenAsync(peerLid, peerJid.Trim())
                .ConfigureAwait(false);

            string callId = NewCallId();
            string stanzaId = !string.IsNullOrEmpty(meId)
                ? MessageContent.GenerateMessageId(meId)
                : _connection.GenerateMessageTag();

            BinaryNode node = CallStanzaBuilders.BuildOffer(
                callId,
                toJid,
                creator,
                stanzaId,
                keys,
                privacyToken: privacyToken,
                capability: CallStanzaBuilders.CapabilityOfferBlob,
                deviceIdentity: deviceIdentity,
                isVideo: isVideo);

            string encSummary = string.Empty;
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    encSummary += ",";
                }

                encSummary += (keys[i].EncType ?? "?") + ":" + (keys[i].DeviceJid ?? "?");
            }

            if (privacyToken == null || privacyToken.Length == 0)
            {
                // Server checks the peer's privacy token before allowing the ring (Meta call
                // privacy). Missing token → peer/server reject within ~1–2s (privacy=0 in logs).
                _log.Warn(
                    "[Call] offer has no privacy token for " + peerLid +
                    " (issue IQ / privacy_token / history harvest all empty)");
            }

            _log.Info(
                "[Call] offer send callId=" + callId +
                " to=" + toJid +
                " creator=" + creator +
                " devices=" + keys.Count +
                " privacy=" + (privacyToken != null ? privacyToken.Length.ToString() : "0") +
                " identity=" + (deviceIdentity != null ? "yes" : "no") +
                " enc=" + encSummary +
                " id=" + stanzaId);

            await _connection.SendNodeAsync(node).ConfigureAwait(false);
            _log.Info("[Call] offer sent callId=" + callId);

            return new OfferCallResult
            {
                CallId = callId,
                PeerJid = toJid,
                CallCreatorJid = creator,
                CallKey = callKey
            };
        }

        /// <summary>
        /// meowcaller encryptCallKeyForDevice: encrypt, on failure fetch prekeys and retry once.
        /// </summary>
        private async Task<EncryptedPayload> EncryptCallKeyForDeviceAsync(string deviceJid, byte[] plain)
        {
            try
            {
                EncryptedPayload enc = await _signal
                    .EncryptMessageAsync(deviceJid, plain)
                    .ConfigureAwait(false);
                if (enc != null && enc.Ciphertext != null && enc.Ciphertext.Length > 0)
                {
                    return enc;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("[Call] offer encrypt threw for " + deviceJid + ": " + ex.Message);
            }

            if (_assertSessions == null)
            {
                return null;
            }

            try
            {
                await _signal.DeleteSessionsAsync(new[] { deviceJid }).ConfigureAwait(false);
                await _assertSessions.ExecuteAsync(new[] { deviceJid }, force: true).ConfigureAwait(false);
                return await _signal.EncryptMessageAsync(deviceJid, plain).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Warn("[Call] offer encrypt retry failed for " + deviceJid + ": " + ex.Message);
                return null;
            }
        }

        private async Task<byte[]> TryPrivacyTokenAsync(string peerLid, string requestedPeer)
        {
            if (_privacyToken == null)
            {
                return null;
            }

            byte[] token = await _privacyToken(peerLid).ConfigureAwait(false);
            if (token != null && token.Length > 0)
            {
                return token;
            }

            if (!string.IsNullOrEmpty(requestedPeer) &&
                !string.Equals(requestedPeer, peerLid, StringComparison.OrdinalIgnoreCase))
            {
                token = await _privacyToken(JidUtils.NormalizedUser(requestedPeer)).ConfigureAwait(false);
                if (token != null && token.Length > 0)
                {
                    return token;
                }
            }

            LidMappingStore map = _signal.LidMapping;
            if (map != null)
            {
                string pn = await map.GetPnForLidAsync(peerLid).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(pn))
                {
                    token = await _privacyToken(JidUtils.NormalizedUser(pn)).ConfigureAwait(false);
                    if (token != null && token.Length > 0)
                    {
                        return token;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// meowcaller <c>resolvePeerLID</c>: LID stays; PN maps via LidMapping (+ usync seed).
        /// </summary>
        private async Task<string> ResolvePeerLidAsync(string peerJid)
        {
            string normalized = JidUtils.NormalizedUser(peerJid);
            if (string.IsNullOrEmpty(normalized))
            {
                throw new ArgumentException("peerJid is not a usable JID", nameof(peerJid));
            }

            if (JidUtils.IsAnyLid(normalized))
            {
                return normalized;
            }

            LidMappingStore map = _signal.LidMapping;
            if (map != null)
            {
                string lid = await map.GetLidForPnAsync(normalized).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(lid))
                {
                    string lidAccount = JidUtils.NormalizedUser(lid);
                    if (!string.IsNullOrEmpty(lidAccount) && JidUtils.IsAnyLid(lidAccount))
                    {
                        return lidAccount;
                    }
                }
            }

            throw new InvalidOperationException(
                "Could not resolve peer LID for call (peer unreachable or mapping missing): " +
                normalized);
        }

        private static string NewCallId()
        {
            // meowcaller newCallID: 16 random bytes as uppercase hex.
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            return BitConverter.ToString(bytes).Replace("-", string.Empty).ToUpperInvariant();
        }
    }

    public sealed class OfferCallResult
    {
        public string CallId { get; set; }

        public string PeerJid { get; set; }

        public string CallCreatorJid { get; set; }

        public byte[] CallKey { get; set; }
    }
}
