// =============================================================================
// CallFacade
//
// UI → CallSession → signaling channel. No WinRT; media gated by IsMediaAvailable.
// Tracks the one call the call screen shows, fed by live socket call statuses.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using System.Net;
using Unison.Voip.Abstractions;
using Unison.Voip.Engine;
using Unison.Voip.Engine.Mlow;
using Unison.Voip.Engine.Relay;
using Unison.Voip.Session;

namespace Unison.WhatsAppClient.Calls
{
    public sealed class CallFacade : ICallService
    {
        private readonly ICallSignalingChannel _signaling;
        private readonly Func<string, bool> _isSelfJid;
        private readonly Func<DateTime> _utcNow;
        private readonly Func<TimeSpan, Task> _delay;
        private readonly Action<string> _log;
        private readonly ICallIoFactory _io;
        private readonly Func<string> _selfLid;
        private readonly object _gate = new object();
        private ActiveCallSnapshot _active;
        /// <summary>callKey + relay for <see cref="_active"/>; stale once _active changes call.</summary>
        private CallMediaHints _activeHints;
        private CallEngine _engine;
        /// <summary>Cancels in-flight DTLS connect when the user hangs up mid-handshake.</summary>
        private CancellationTokenSource _mediaConnectCts;
        /// <summary>Single-flight: preaccept/relaylatency must not stack DTLS handshakes.</summary>
        private int _mediaConnectBusy;
        /// <summary>Outbound dial watchdog deadline; extended when the peer signals (preaccept/…).</summary>
        private DateTime _outboundDialDeadlineUtc;
        /// <summary>One mute_v2 mute-state=0 after outbound media + peer preaccept.</summary>
        private bool _outboundMuteV2Sent;
        /// <summary>Outbound media loop started — mute waits for peer prep (preaccept).</summary>
        private bool _outboundMuteArmed;
        /// <summary>Peer preaccept (or later dialing control) — relay election underway.</summary>
        private bool _outboundPeerPrepared;
        /// <summary>Live mic source for the running relay loop (null when media is down).</summary>
        private ICallAudioSource _liveSource;
        /// <summary>Mic muted for RTP — volatile so the send loop sees it without the snapshot race.</summary>
        private int _micMuted;
        private string _lastCallTag;
        private string _lastCallDecision;
        /// <summary>Last callId that reached Connecting/Active on this device (survives hangup).</summary>
        private string _joinedCallId;
        private DateTime? _joinedConnectedAtUtc;
        private int _joinedDurationSeconds;
        /// <summary>Last callId shown on the call screen + whether it was inbound (survives hangup).</summary>
        private string _localCallId;
        private bool _localCallIsInbound;
        /// <summary>Ringing video offer: Accept starts our camera when true (default).</summary>
        private bool _answerWithVideo = true;

        public CallFacade(
            ICallSignalingChannel signaling,
            Func<string, bool> isSelfJid,
            Func<DateTime> utcNow = null,
            Func<TimeSpan, Task> delay = null,
            Action<string> log = null,
            ICallIoFactory ioFactory = null,
            Func<string> selfLid = null)
        {
            _signaling = signaling ?? throw new ArgumentNullException(nameof(signaling));
            _isSelfJid = isSelfJid ?? throw new ArgumentNullException(nameof(isSelfJid));
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _delay = delay ?? Task.Delay;
            _log = log;
            _io = ioFactory;
            _selfLid = selfLid;
        }

        /// <summary>Mic/speaker not wired yet — keep UI “unavailable” for place/answer.</summary>
        public bool IsMediaAvailable => false;

        public ActiveCallSnapshot ActiveCall
        {
            get
            {
                lock (_gate)
                {
                    return _active;
                }
            }
        }

        public bool WasJoinedOnThisDevice(string callId)
        {
            if (string.IsNullOrWhiteSpace(callId))
            {
                return false;
            }

            string id = callId.Trim();
            lock (_gate)
            {
                if (_active != null &&
                    string.Equals(_active.CallId, id, StringComparison.Ordinal) &&
                    (_active.Phase == ActiveCallPhase.Connecting ||
                     _active.Phase == ActiveCallPhase.Active))
                {
                    return true;
                }

                return string.Equals(_joinedCallId, id, StringComparison.Ordinal);
            }
        }

        public int GetJoinedDurationSeconds(string callId)
        {
            if (string.IsNullOrWhiteSpace(callId))
            {
                return 0;
            }

            string id = callId.Trim();
            lock (_gate)
            {
                if (!string.Equals(_joinedCallId, id, StringComparison.Ordinal))
                {
                    return 0;
                }

                if (_joinedDurationSeconds > 0)
                {
                    return _joinedDurationSeconds;
                }

                DateTime? connected = _active != null &&
                    string.Equals(_active.CallId, id, StringComparison.Ordinal)
                    ? _active.ConnectedAtUtc
                    : _joinedConnectedAtUtc;
                if (connected == null)
                {
                    return 0;
                }

                int seconds = (int)Math.Max(0, (_utcNow() - connected.Value).TotalSeconds);
                return seconds;
            }
        }

        public bool TryGetLocalCallIsInbound(string callId, out bool isInbound)
        {
            isInbound = false;
            if (string.IsNullOrWhiteSpace(callId))
            {
                return false;
            }

            string id = callId.Trim();
            lock (_gate)
            {
                if (_active != null &&
                    string.Equals(_active.CallId, id, StringComparison.Ordinal))
                {
                    isInbound = _active.IsInbound;
                    return true;
                }

                if (!string.Equals(_localCallId, id, StringComparison.Ordinal))
                {
                    return false;
                }

                isInbound = _localCallIsInbound;
                return true;
            }
        }

        public event EventHandler ActiveCallChanged;

        /// <summary>Compact active-call fields for the health snapshot (no key material).</summary>
        public CallRuntimeDiagnostics CaptureRuntimeDiagnostics()
        {
            lock (_gate)
            {
                if (_active == null)
                {
                    return new CallRuntimeDiagnostics();
                }

                string peerMedia = _activeHints != null && !string.IsNullOrWhiteSpace(_activeHints.RelayPeerJid)
                    ? _activeHints.RelayPeerJid
                    : WireTo(_active);
                return new CallRuntimeDiagnostics
                {
                    CallId = _active.CallId,
                    Phase = _active.Phase.ToString(),
                    IsInbound = _active.IsInbound,
                    HasCallKey = _activeHints != null &&
                                 _activeHints.CallKey != null &&
                                 _activeHints.CallKey.Length > 0,
                    HasRelayKey = _activeHints != null && _activeHints.RelayKey != null,
                    RelayEndpointCount = _activeHints != null && _activeHints.RelayEndpoints != null
                        ? _activeHints.RelayEndpoints.Count
                        : 0,
                    MediaLoop = _engine != null && _engine.IsMediaLoopRunning,
                    MediaReady = _engine != null && _engine.IsMediaReady,
                    UnprotectFailCount = _engine != null ? _engine.UnprotectFailCount : 0,
                    DecodedAudioFrames = _engine != null ? _engine.DecodedAudioFrames : 0,
                    PacketsSent = _engine != null ? _engine.PacketsSent : 0,
                    PeerMediaLid = peerMedia,
                    DialDeadlineUtc = _outboundDialDeadlineUtc,
                    LastCallTag = _lastCallTag,
                    LastCallDecision = _lastCallDecision,
                    IsMuted = _active.IsMuted || Volatile.Read(ref _micMuted) != 0
                };
            }
        }

        /// <summary>Media material for the active call; null for any other call or none yet.</summary>
        public CallMediaHints GetMediaHints(string callId)
        {
            lock (_gate)
            {
                return IsActiveCall(callId) ? _activeHints : null;
            }
        }

        public void NotifyCallEvents(IReadOnlyList<CallEventNotifyRequest> events)
        {
            if (events == null)
            {
                return;
            }

            foreach (CallEventNotifyRequest callEvent in events)
            {
                Apply(callEvent);
            }
        }

        public Task StartOutgoingAudioCallAsync(
            string peerJid,
            CancellationToken cancellationToken = default(CancellationToken)) =>
            StartOutgoingCallAsync(peerJid, isVideo: false, cancellationToken);

        public Task StartOutgoingVideoCallAsync(
            string peerJid,
            CancellationToken cancellationToken = default(CancellationToken)) =>
            StartOutgoingCallAsync(peerJid, isVideo: true, cancellationToken);

        private async Task StartOutgoingCallAsync(
            string peerJid,
            bool isVideo,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(peerJid))
            {
                throw new ArgumentException("peerJid is required", nameof(peerJid));
            }

            lock (_gate)
            {
                if (_active != null && _active.Phase != ActiveCallPhase.Ended)
                {
                    throw new InvalidOperationException("A call is already active.");
                }
            }

            Note("offer begin peer=" + peerJid.Trim() + " video=" + isVideo);
            CallOfferWireResult offer = await _signaling
                .OfferCallAsync(peerJid.Trim(), isVideo, cancellationToken)
                .ConfigureAwait(false);
            if (offer == null || string.IsNullOrWhiteSpace(offer.CallId))
            {
                throw new InvalidOperationException("Call offer returned no call id.");
            }

            string peer = !string.IsNullOrWhiteSpace(offer.PeerJid) ? offer.PeerJid : peerJid.Trim();
            string creator = !string.IsNullOrWhiteSpace(offer.CallCreatorJid)
                ? offer.CallCreatorJid
                : (_selfLid != null ? _selfLid() : null);

            ActiveCallSnapshot dialing;
            CallEngine stop;
            lock (_gate)
            {
                if (_active != null && _active.Phase != ActiveCallPhase.Ended)
                {
                    throw new InvalidOperationException("A call is already active.");
                }

                // meowcaller video offer: both directions armed from placeCall.
                _active = new ActiveCallSnapshot(
                    offer.CallId.Trim(),
                    peer,
                    creator ?? peer,
                    isInbound: false,
                    isVideo: isVideo,
                    ActiveCallPhase.Dialing,
                    isSendingVideo: isVideo,
                    isPeerVideoActive: isVideo);
                NoteLocalOriginLocked(_active);
                _activeHints = offer.CallKey != null
                    ? new CallMediaHints { CallKey = offer.CallKey }
                    : null;
                stop = _engine;
                _engine = CreateEngine(offer.CallId.Trim(), inbound: false);
                dialing = _active;
                _outboundDialDeadlineUtc = _utcNow() + ActiveCallEventPolicy.RingFreshWindow;
                ResetOutboundMuteGate();
                _lastCallTag = "offer";
                _lastCallDecision = "Dialing";
            }

            TearDownEngine(stop);
            Note(
                "offer dialing callId=" + dialing.CallId +
                " peer=" + peer +
                " video=" + isVideo);
            RaiseChanged();
            // Inbound only uses DropUnansweredRingAsync (silent clear). Outbound must
            // hang up on the wire when nobody answers — otherwise the screen dies with
            // no terminate and a second dial thinks nothing was up.
            _ = WatchOutboundDialAsync(dialing);
        }

        private CallEngine CreateEngine(string callId, bool inbound)
        {
            var engine = new CallEngine(callId, inbound);
            engine.MediaLost = () =>
            {
                Note("media lost → end callId=" + callId);
                _ = EndActiveCallAsync();
            };
            return engine;
        }

        public async Task EndActiveCallAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            ActiveCallSnapshot ending;
            lock (_gate)
            {
                ending = _active;
                if (ending == null)
                {
                    Note("end skipped — no active call");
                    return;
                }
            }

            string toJid = WireTo(ending);
            string creator = WireCreator(ending);

            // Signal first, then clear — so a failed RequireConnection does not look like a hang-up.
            Note(
                "end begin callId=" + ending.CallId +
                " phase=" + ending.Phase +
                " to=" + toJid +
                " creator=" + creator);

            try
            {
                if (ending.Phase == ActiveCallPhase.Ringing)
                {
                    await RejectAsync(ending.CallId, toJid, creator, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    // meowcaller hangup: terminate once answered, even if the accept send failed.
                    await HangupAsync(ending.CallId, toJid, creator, null, cancellationToken)
                        .ConfigureAwait(false);
                }

                Note("end signaled callId=" + ending.CallId);
            }
            catch (Exception ex)
            {
                Note("end failed callId=" + ending.CallId + " — " + ex.Message);
            }
            finally
            {
                lock (_gate)
                {
                    if (_active != null &&
                        string.Equals(_active.CallId, ending.CallId, StringComparison.Ordinal))
                    {
                        ClearActiveRememberingJoinLocked();
                        _activeHints = null;
                        ResetOutboundMuteGate();
                    }
                }

                StopEngine();
                RaiseChanged();
            }
        }

        public Task AnswerActiveCallAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            // meowcaller answer: phase → Connecting and the accept goes out now. Holding it for
            // the caller's mute_v2 never accepts a caller that sends none.
            ActiveCallSnapshot pending;
            bool mediaAlreadyReady;
            lock (_gate)
            {
                ActiveCallSnapshot ringing = _active;
                if (ringing == null ||
                    !ringing.IsInbound ||
                    ringing.Phase != ActiveCallPhase.Ringing)
                {
                    return Task.CompletedTask;
                }

                // first_rtp_in often lands while still Ringing (preaccept media); mirror
                // outbound OnPeerAccepted so we do not stick on Connecting with no clock.
                mediaAlreadyReady = _engine != null && _engine.IsMediaReady;
                _active = ActiveCallMediaPhase.OnLocalAnswered(ringing, mediaAlreadyReady, _utcNow());
                // meowcaller onOffer video: peer camera on; ours follows the ring toggle.
                if (_active.IsVideo)
                {
                    _active = _active.With(
                        isSendingVideo: _answerWithVideo,
                        isPeerVideoActive: true,
                        localVideoOrientation: 0);
                    SyncLocalVideoSendLocked();
                }

                NoteJoinedLocked();
                pending = _active;
            }

            if (mediaAlreadyReady)
            {
                Note("answer + media already ready → Active callId=" + pending.CallId);
            }

            Note(
                "answer → accept now callId=" + pending.CallId +
                " video=" + pending.IsVideo);
            RaiseChanged();
            KickRelayMedia();
            _ = SendAcceptAsync(pending);
            return Task.CompletedTask;
        }

        public void SetMuted(bool muted)
        {
            Note("mute set muted=" + muted + " phase=" + (_active?.Phase.ToString() ?? "-"));
            if (!UpdateAudio(call => call.With(isMuted: muted), mediaControlsOnly: true))
            {
                return;
            }

            Volatile.Write(ref _micMuted, muted ? 1 : 0);
            ICallAudioSource source;
            lock (_gate)
            {
                source = _liveSource;
            }

            try
            {
                source?.SetMuted(muted);
            }
            catch (Exception ex)
            {
                Note("mute capture apply failed — " + ex.Message);
            }
        }

        public void SetSpeakerOn(bool on)
        {
            Note("speaker set on=" + on + " phase=" + (_active?.Phase.ToString() ?? "-"));
            UpdateAudio(call => call.With(isSpeakerOn: on), mediaControlsOnly: false);
        }

        public void SetBluetoothOn(bool on) =>
            UpdateAudio(call => call.With(isBluetoothOn: on), mediaControlsOnly: true);

        public void SetAnswerWithVideo(bool enabled)
        {
            lock (_gate)
            {
                if (_active == null ||
                    _active.Phase != ActiveCallPhase.Ringing ||
                    !_active.IsVideo)
                {
                    return;
                }

                _answerWithVideo = enabled;
                // Mirror onto the snapshot so the ring toggle binds IsSendingVideo.
                _active = _active.With(isSendingVideo: enabled);
            }

            Note("answer-with-video set=" + enabled);
            RaiseChanged();
        }

        public Task RequestVideoUpgradeAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            bool alreadyVideo;
            lock (_gate)
            {
                alreadyVideo = _active != null && _active.IsVideo;
            }

            // Video call: camera back on is state 1; state 11 would gate send until an accept.
            return alreadyVideo
                ? SetVideoEnabledAsync(true, cancellationToken)
                : RequestUpgradeAsync(cancellationToken);
        }

        private Task RequestUpgradeAsync(CancellationToken cancellationToken) =>
            TransitionVideoAsync(
                CallVideoStates.UpgradeRequestV2,
                CallVideoStates.DecRequest,
                deviceOrientation: 0,
                after: call => call.With(
                    isSendingVideo: true,
                    isUpgradePending: true,
                    isVideo: true,
                    localVideoOrientation: 0),
                cancellationToken);

        public Task AcceptVideoUpgradeAsync(
            CancellationToken cancellationToken = default(CancellationToken)) =>
            TransitionVideoAsync(
                CallVideoStates.UpgradeAccept,
                CallVideoStates.DecAccept,
                deviceOrientation: null,
                after: call => call.With(
                    isUpgradeRequested: false,
                    isVideo: true,
                    isPeerVideoActive: true),
                cancellationToken);

        public Task RejectVideoUpgradeAsync(
            CancellationToken cancellationToken = default(CancellationToken)) =>
            TransitionVideoAsync(
                CallVideoStates.UpgradeReject,
                dec: null,
                deviceOrientation: null,
                after: call => call.With(isUpgradeRequested: false),
                cancellationToken);

        public Task StopVideoAsync(
            CancellationToken cancellationToken = default(CancellationToken)) =>
            TransitionVideoAsync(
                CallVideoStates.Stopped,
                dec: null,
                deviceOrientation: 0,
                after: call => call.With(
                    isSendingVideo: false,
                    isUpgradePending: false),
                cancellationToken);

        public Task SetVideoEnabledAsync(
            bool enabled,
            CancellationToken cancellationToken = default(CancellationToken)) =>
            TransitionVideoAsync(
                enabled ? CallVideoStates.Enabled : CallVideoStates.Disabled,
                enabled ? CallVideoStates.DecH264 : null,
                deviceOrientation: enabled ? (int?)0 : null,
                after: call => call.With(
                    isSendingVideo: enabled,
                    isVideo: call.IsVideo || enabled,
                    isUpgradePending: false),
                cancellationToken);

        public bool TrySendVideoFrame(byte[] annexBAccessUnit, TimeSpan frameDuration)
        {
            CallEngine engine;
            lock (_gate)
            {
                engine = _engine;
            }

            return engine != null && engine.TrySendVideo(annexBAccessUnit, frameDuration);
        }

        public Task RejectAsync(
            string callId,
            string peerJid,
            string callCreatorJid,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var session = new CallSession(
                callId,
                peerJid,
                callCreatorJid,
                isVideo: false,
                inbound: true,
                _signaling);
            return session.RejectAsync(cancellationToken);
        }

        public Task HangupAsync(
            string callId,
            string peerJid,
            string callCreatorJid,
            string reason = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var session = new CallSession(
                callId,
                peerJid,
                callCreatorJid,
                isVideo: false,
                inbound: false,
                _signaling);
            // Hangup is valid from Connecting/Active; outbound starts Connecting.
            return session.HangupAsync(reason, cancellationToken);
        }

        /// <summary>Builds a session for hosts that need Answer / state without sending yet.</summary>
        public CallSession CreateInboundSession(
            string callId,
            string peerJid,
            string callCreatorJid,
            bool isVideo)
        {
            return new CallSession(
                callId,
                peerJid,
                callCreatorJid,
                isVideo,
                inbound: true,
                _signaling);
        }

        private void Apply(CallEventNotifyRequest callEvent)
        {
            if (callEvent == null)
            {
                return;
            }

            if (callEvent.IsSignalingControl || CallSignalingControl.IsControlTag(callEvent.ActionTag))
            {
                if (string.Equals(callEvent.ActionTag, "preaccept", StringComparison.OrdinalIgnoreCase))
                {
                    Note(
                        "status preaccept callId=" + callEvent.CallId +
                        " from=" + (callEvent.ChatJid ?? callEvent.CallerJid ?? "-") +
                        " phase=" + (_active != null ? _active.Phase.ToString() : "-"));
                }

                ApplyControl(callEvent);
                return;
            }

            ActiveCallSnapshot rang = null;
            bool changed;
            bool actionWasConnect = false;
            string rekeyPeerLid = null;
            CallEngine stop = null;
            lock (_gate)
            {
                ActiveCallEventAction action = ActiveCallEventPolicy.Decide(
                    callEvent,
                    _isSelfJid(callEvent.CallerJid),
                    _active,
                    _utcNow(),
                    eventFromIsSelf: IsEventFromSelfAccount(callEvent));
                _lastCallTag = callEvent.ActionTag;
                _lastCallDecision = action.ToString();
                Note(
                    "decide action=" + action +
                    " callId=" + callEvent.CallId +
                    " tag=" + (callEvent.ActionTag ?? "-") +
                    " kind=" + callEvent.Kind +
                    " phase=" + (_active != null ? _active.Phase.ToString() : "-"));
                switch (action)
                {
                    case ActiveCallEventAction.Ring:
                        string peer = string.IsNullOrWhiteSpace(callEvent.ChatJid)
                            ? callEvent.CallerJid
                            : callEvent.ChatJid;
                        // Reject stanza needs a real call-creator, not the @call relay outer from.
                        string creator = string.IsNullOrWhiteSpace(callEvent.CallerJid) ||
                                         JidHelper.IsCallRelayJid(callEvent.CallerJid)
                            ? peer
                            : callEvent.CallerJid;
                        if (string.IsNullOrWhiteSpace(peer))
                        {
                            peer = creator;
                        }

                        string wireTo = string.IsNullOrWhiteSpace(callEvent.SignalingToJid)
                            ? peer
                            : callEvent.SignalingToJid;

                        _answerWithVideo = callEvent.IsVideo;
                        _active = new ActiveCallSnapshot(
                            callEvent.CallId.Trim(),
                            peer,
                            creator,
                            isInbound: true,
                            isVideo: callEvent.IsVideo,
                            ActiveCallPhase.Ringing,
                            signalingToJid: wireTo);
                        if (callEvent.IsVideo)
                        {
                            _active = _active.With(isSendingVideo: true);
                        }

                        NoteLocalOriginLocked(_active);
                        _activeHints = null;
                        ResetOutboundMuteGate();
                        stop = _engine;
                        _engine = CreateEngine(callEvent.CallId.Trim(), inbound: true);
                        MergeHints(callEvent.MediaHints);
                        rang = _active;
                        changed = true;
                        Note(
                            "ring video=" + callEvent.IsVideo +
                            " callId=" + callEvent.CallId);
                        break;
                    case ActiveCallEventAction.Connect:
                        // meowcaller onAccept: Connecting; Active waits for first inbound RTP.
                        bool mediaReady = _engine != null && _engine.IsMediaReady;
                        Note(
                            "status connect callId=" + callEvent.CallId +
                            " tag=" + (callEvent.ActionTag ?? "-") +
                            " mediaReady=" + mediaReady);
                        _active = ActiveCallMediaPhase.OnPeerAccepted(_active, mediaReady, _utcNow());
                        NoteJoinedLocked();
                        MergeHints(callEvent.MediaHints);
                        actionWasConnect = true;
                        changed = true;
                        // Outbound accept: answering peer is outer from / chat, never
                        // call-creator (CallerJid often falls back to creator when child
                        // has no from=) — that rekeyed recv to our own LID and broke audio.
                        rekeyPeerLid = CallMediaIdentity.ResolveAnsweringPeerForRekey(
                            _active != null ? _active.PeerJid : null,
                            callEvent.ChatJid,
                            callEvent.CallerJid,
                            !string.IsNullOrWhiteSpace(callEvent.CallCreatorJid)
                                ? callEvent.CallCreatorJid
                                : WireCreator(_active),
                            callEvent.MediaHints != null
                                ? callEvent.MediaHints.RelayPeerJid
                                : null);
                        break;
                    case ActiveCallEventAction.End:
                        // No EndActiveCallAsync path — live status tore the screen down.
                        Note(
                            "status end callId=" + callEvent.CallId +
                            " kind=" + callEvent.Kind +
                            " tag=" + (callEvent.ActionTag ?? "-") +
                            " reason=" + (callEvent.Reason ?? "-") +
                            " phase=" + (_active != null ? _active.Phase.ToString() : "-"));
                        ClearActiveRememberingJoinLocked();
                        _activeHints = null;
                        ResetOutboundMuteGate();
                        stop = _engine;
                        _engine = null;
                        changed = true;
                        break;
                    default:
                        if (_active != null &&
                            !_active.IsInbound &&
                            _active.Phase == ActiveCallPhase.Dialing &&
                            IsActiveCall(callEvent.CallId))
                        {
                            Note(
                                "status ignored while dialing callId=" + callEvent.CallId +
                                " kind=" + callEvent.Kind +
                                " tag=" + (callEvent.ActionTag ?? "-") +
                                " action=" + action);
                        }

                        changed = false;
                        break;
                }
            }

            TearDownEngine(stop);

            if (changed)
            {
                RaiseChanged();
            }

            if (!string.IsNullOrWhiteSpace(rekeyPeerLid))
            {
                TryRekeyMediaPeer(rekeyPeerLid);
            }

            if (actionWasConnect)
            {
                KickRelayMedia();
            }

            if (rang != null)
            {
                KickPreaccept(rang);
                _ = DropUnansweredRingAsync(rang, callEvent.TimestampUtc);
            }
        }

        /// <summary>
        /// mute_v2 → peer mute state; relaylatency → echo probes; relay/transport → merge +
        /// maybeStartMedia when hints are usable. Inbound Ringing defers media until Answer
        /// (early RTP made the peer treat the call as answered while our UI still rang).
        /// Peer signals while we are still Dialing extend the outbound dial watchdog.
        /// </summary>
        private void ApplyControl(CallEventNotifyRequest callEvent)
        {
            ActiveCallSnapshot target = null;
            bool kickMedia = false;
            bool deferInboundMedia = false;
            bool hasCallKey = false;
            bool hasRelayKey = false;
            int endpointCount = 0;
            lock (_gate)
            {
                _lastCallTag = callEvent.ActionTag;
                _lastCallDecision = "control";
                if (IsActiveCall(callEvent.CallId))
                {
                    MergeHints(callEvent.MediaHints);
                    target = _active;
                    hasCallKey = _activeHints != null &&
                                 _activeHints.CallKey != null &&
                                 _activeHints.CallKey.Length > 0;
                    hasRelayKey = _activeHints != null && _activeHints.RelayKey != null;
                    endpointCount = _activeHints != null && _activeHints.RelayEndpoints != null
                        ? _activeHints.RelayEndpoints.Count
                        : 0;
                    kickMedia = HasUsableRelayHints(_activeHints);
                    // Keep preaccept + relaylatency probes; do not open mic/RTP until Answer.
                    if (kickMedia &&
                        target != null &&
                        target.IsInbound &&
                        target.Phase == ActiveCallPhase.Ringing)
                    {
                        kickMedia = false;
                        deferInboundMedia = true;
                    }

                    if (target != null &&
                        !target.IsInbound &&
                        target.Phase == ActiveCallPhase.Dialing)
                    {
                        ExtendOutboundDialDeadlineLocked(callEvent.ActionTag ?? "peer-signal");
                    }
                }
            }

            Note(
                "control tag=" + (callEvent.ActionTag ?? "-") +
                " callId=" + (callEvent.CallId ?? "-") +
                " hasCallKey=" + hasCallKey +
                " hasRelayKey=" + hasRelayKey +
                " endpoints=" + endpointCount +
                " kickMedia=" + kickMedia +
                (string.Equals(callEvent.ActionTag, "transport", StringComparison.OrdinalIgnoreCase)
                    ? " type=" + (callEvent.TransportMessageType ?? "-") +
                      " round=" + (callEvent.P2pCandRound ?? "-")
                    : string.Empty));

            if (string.Equals(callEvent.ActionTag, "mute_v2", StringComparison.OrdinalIgnoreCase))
            {
                // meowcaller: onMuteStateFn on every mute_v2.
                ApplyRemoteMuteState(callEvent.MuteState, callEvent.CallId);
                return;
            }

            if (string.Equals(callEvent.ActionTag, "video", StringComparison.OrdinalIgnoreCase))
            {
                ApplyPeerVideoState(callEvent);
                return;
            }

            if (target != null &&
                !target.IsInbound &&
                (string.Equals(callEvent.ActionTag, "preaccept", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(callEvent.ActionTag, "relaylatency", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(callEvent.ActionTag, "transport", StringComparison.OrdinalIgnoreCase)))
            {
                MarkOutboundPeerPrepared(target, callEvent.ActionTag);
            }

            if (target != null &&
                target.IsInbound &&
                string.Equals(callEvent.ActionTag, "transport", StringComparison.OrdinalIgnoreCase) &&
                CallTransportReply.ShouldReplyType9(callEvent.TransportMessageType))
            {
                KickTransportType9Reply(target, callEvent.P2pCandRound);
            }

            if (target != null &&
                target.IsInbound &&
                string.Equals(callEvent.ActionTag, "relaylatency", StringComparison.OrdinalIgnoreCase) &&
                callEvent.MediaHints != null)
            {
                foreach (CallRelayLatencyCandidate probe in callEvent.MediaHints.LatencyProbes)
                {
                    KickRelayLatency(target, probe);
                }
            }

            if (deferInboundMedia)
            {
                Note("relay media deferred — awaiting answer callId=" + (callEvent.CallId ?? "-"));
            }

            // Offer-ack <relay> / later transport may land before or after accept — re-kick.
            // Inbound Ringing is gated above; AnswerActiveCallAsync kicks after phase advance.
            if (kickMedia)
            {
                KickRelayMedia();
            }

            if (callEvent.MediaHints != null &&
                !string.IsNullOrWhiteSpace(callEvent.MediaHints.RelayPeerJid))
            {
                TryRekeyMediaPeer(callEvent.MediaHints.RelayPeerJid);
            }
        }

        /// <summary>meowcaller RekeyRecv after accept/transport elects a peer device LID.</summary>
        private void TryRekeyMediaPeer(string signaledPeer)
        {
            if (string.IsNullOrWhiteSpace(signaledPeer))
            {
                return;
            }

            CallEngine engine;
            string current;
            string selfLid;
            lock (_gate)
            {
                engine = _engine;
                current = _activeHints != null && !string.IsNullOrWhiteSpace(_activeHints.RelayPeerJid)
                    ? _activeHints.RelayPeerJid
                    : (_active != null ? _active.PeerJid : null);
                selfLid = WireCreator(_active);
                if (string.IsNullOrWhiteSpace(selfLid) && _selfLid != null)
                {
                    selfLid = _selfLid();
                }
            }

            // Never rekey recv to our own call-creator LID (broke outbound after accept).
            if (CallMediaIdentity.IsSameLidAccount(signaledPeer, selfLid))
            {
                Note("rekey skipped — signaled peer is self " + signaledPeer.Trim());
                return;
            }

            string next = CallMediaIdentity.PreferQualifiedPeer(current, signaledPeer);
            if (string.IsNullOrWhiteSpace(next) ||
                CallMediaIdentity.IsSameLidAccount(next, selfLid))
            {
                return;
            }

            if (CallMediaIdentity.SameE2EParticipant(current, next))
            {
                Note("rekey skipped — same E2E peer " + next);
                lock (_gate)
                {
                    if (_activeHints == null)
                    {
                        _activeHints = new CallMediaHints();
                    }

                    _activeHints.RelayPeerJid = next;
                }

                return;
            }

            lock (_gate)
            {
                if (_activeHints == null)
                {
                    _activeHints = new CallMediaHints();
                }

                _activeHints.RelayPeerJid = next;
            }

            if (engine != null && engine.TryRekeyRecv(next))
            {
                Note("rekeyed media to peer=" + next);
            }
            else if (engine != null)
            {
                Note("rekey skipped — engine peer unchanged " + next);
            }
        }

        /// <summary>Same gate as <see cref="RunRelayMediaAsync"/>: callKey + relay key + endpoints.</summary>
        private static bool HasUsableRelayHints(CallMediaHints hints) =>
            hints != null &&
            hints.CallKey != null &&
            hints.CallKey.Length > 0 &&
            hints.RelayKey != null &&
            hints.RelayEndpoints != null &&
            hints.RelayEndpoints.Count > 0;

        private void KickRelayLatency(ActiveCallSnapshot call, CallRelayLatencyCandidate probe)
        {
            if (probe == null)
            {
                return;
            }

            try
            {
                Task task = _signaling.SendRelayLatencyAsync(
                    call.CallId,
                    WireTo(call),
                    WireCreator(call),
                    probe.LatencyMs,
                    probe.RelayName,
                    probe.AddressBytes,
                    CancellationToken.None);
                if (task != null && !task.IsCompleted)
                {
                    _ = ObserveSignalAsync(task, call.CallId);
                }
            }
            catch (Exception ex)
            {
                Note("relaylatency failed callId=" + call.CallId + " relay=" + probe.RelayName + " — " + ex.Message);
            }
        }

        /// <summary>WACRG SIG-05: peer ICE transport type 3 → callee keepalive/reply type 9.</summary>
        private void KickTransportType9Reply(ActiveCallSnapshot call, string p2pCandRound)
        {
            if (call == null)
            {
                return;
            }

            try
            {
                Note(
                    "transport type3 → reply type9 callId=" + call.CallId +
                    " round=" + (p2pCandRound ?? "-"));
                Task task = _signaling.SendTransportAsync(
                    call.CallId,
                    WireTo(call),
                    WireCreator(call),
                    CallTransportReply.KeepaliveOrReply,
                    p2pCandRound,
                    CancellationToken.None);
                if (task != null && !task.IsCompleted)
                {
                    _ = ObserveSignalAsync(task, call.CallId);
                }
            }
            catch (Exception ex)
            {
                Note("transport type9 reply failed callId=" + call.CallId + " — " + ex.Message);
            }
        }

        /// <summary>Caller holds _gate. Later stanzas refresh the relay; the offer's callKey stays.</summary>
        private void MergeHints(CallMediaHints incoming)
        {
            if (incoming == null)
            {
                return;
            }

            if (_activeHints == null)
            {
                _activeHints = new CallMediaHints();
            }

            if (incoming.CallKey != null)
            {
                _activeHints.CallKey = incoming.CallKey;
            }

            if (incoming.RelayKey != null)
            {
                _activeHints.RelayKey = incoming.RelayKey;
            }

            if (incoming.RelayTokens != null && incoming.RelayTokens.Count > 0)
            {
                _activeHints.RelayTokens = incoming.RelayTokens;
            }

            if (incoming.RelayEndpoints != null && incoming.RelayEndpoints.Count > 0)
            {
                _activeHints.RelayEndpoints = incoming.RelayEndpoints;
            }

            if (!string.IsNullOrWhiteSpace(incoming.RelayPeerJid))
            {
                _activeHints.RelayPeerJid = incoming.RelayPeerJid;
            }
        }

        /// <summary>Caller holds _gate.</summary>
        private bool IsActiveCall(string callId) =>
            _active != null &&
            !string.IsNullOrWhiteSpace(callId) &&
            string.Equals(_active.CallId, callId.Trim(), StringComparison.Ordinal);

        /// <summary>Caller holds _gate. Sticky call-screen origin for Recents direction.</summary>
        private void NoteLocalOriginLocked(ActiveCallSnapshot call)
        {
            if (call == null || string.IsNullOrWhiteSpace(call.CallId))
            {
                return;
            }

            _localCallId = call.CallId;
            _localCallIsInbound = call.IsInbound;
        }

        /// <summary>Caller holds _gate. Sticky join id for call-log chrome after hangup.</summary>
        private void NoteJoinedLocked()
        {
            if (_active == null || string.IsNullOrWhiteSpace(_active.CallId))
            {
                return;
            }

            if (_active.Phase != ActiveCallPhase.Connecting &&
                _active.Phase != ActiveCallPhase.Active)
            {
                return;
            }

            NoteLocalOriginLocked(_active);
            _joinedCallId = _active.CallId;
            if (_active.ConnectedAtUtc.HasValue)
            {
                _joinedConnectedAtUtc = _active.ConnectedAtUtc;
            }

            _joinedDurationSeconds = 0;
        }

        /// <summary>Caller holds _gate. Clears <see cref="_active"/> and freezes join duration.</summary>
        private void ClearActiveRememberingJoinLocked()
        {
            if (_active != null &&
                !string.IsNullOrWhiteSpace(_joinedCallId) &&
                string.Equals(_active.CallId, _joinedCallId, StringComparison.Ordinal))
            {
                DateTime? connected = _active.ConnectedAtUtc ?? _joinedConnectedAtUtc;
                if (_active.ConnectedAtUtc.HasValue)
                {
                    _joinedConnectedAtUtc = _active.ConnectedAtUtc;
                }

                if (connected.HasValue)
                {
                    int seconds = (int)Math.Max(0, (_utcNow() - connected.Value).TotalSeconds);
                    if (seconds > 0)
                    {
                        _joinedDurationSeconds = seconds;
                    }
                }
            }

            _active = null;
            _liveSource = null;
            Volatile.Write(ref _micMuted, 0);
        }

        /// <summary>True when the stanza from=/caller is our LID account (any device).</summary>
        private bool IsEventFromSelfAccount(CallEventNotifyRequest callEvent)
        {
            if (callEvent == null)
            {
                return false;
            }

            if (_isSelfJid(callEvent.CallerJid) || _isSelfJid(callEvent.ChatJid))
            {
                return true;
            }

            string selfLid = _selfLid != null ? _selfLid() : null;
            if (string.IsNullOrWhiteSpace(selfLid))
            {
                return false;
            }

            return CallMediaIdentity.IsSameLidAccount(callEvent.CallerJid, selfLid) ||
                   CallMediaIdentity.IsSameLidAccount(callEvent.ChatJid, selfLid);
        }

        private async Task SendAcceptAsync(ActiveCallSnapshot pending)
        {
            if (pending == null)
            {
                return;
            }

            Note("accept callId=" + pending.CallId + " to=" + WireTo(pending));
            try
            {
                await _signaling.AcceptAsync(
                    pending.CallId,
                    WireTo(pending),
                    WireCreator(pending),
                    pending.IsVideo,
                    CancellationToken.None).ConfigureAwait(false);
                Note("accept sent callId=" + pending.CallId);
            }
            catch (Exception ex)
            {
                Note("accept failed callId=" + pending.CallId + " — " + ex.Message);
            }
        }

        /// <summary>meowcaller OnVideoState — peer mid-call video stanza.</summary>
        private void ApplyPeerVideoState(CallEventNotifyRequest callEvent)
        {
            if (callEvent == null)
            {
                return;
            }

            int state = callEvent.VideoState;
            bool upgrade = CallVideoStates.IsUpgradeRequest(state);
            bool peerOn = CallVideoStates.IsPeerCameraOn(state) ||
                          state == CallVideoStates.UpgradeAccept;
            bool peerOff = state == CallVideoStates.Disabled ||
                           state == CallVideoStates.Stopped ||
                           state == CallVideoStates.UpgradeReject ||
                           state == CallVideoStates.UpgradeCancel;

            bool changed;
            lock (_gate)
            {
                if (_active == null ||
                    (!string.IsNullOrWhiteSpace(callEvent.CallId) &&
                     !string.Equals(_active.CallId, callEvent.CallId, StringComparison.Ordinal)))
                {
                    Note(
                        "video ignored state=" + state +
                        " callId=" + (callEvent.CallId ?? "-") +
                        " active=" + (_active != null ? _active.CallId : "-"));
                    return;
                }

                bool upgradeRefused = _active.IsUpgradePending &&
                                      (state == CallVideoStates.UpgradeReject ||
                                       state == CallVideoStates.UpgradeCancel);
                ActiveCallSnapshot next = _active.With(
                    isVideo: upgradeRefused
                        ? _active.IsPeerVideoActive
                        : _active.IsVideo || upgrade || peerOn,
                    isPeerVideoActive: peerOff ? false : (peerOn || _active.IsPeerVideoActive),
                    isUpgradeRequested: upgrade,
                    isUpgradePending: state == CallVideoStates.UpgradeAccept ||
                                      state == CallVideoStates.UpgradeReject ||
                                      state == CallVideoStates.UpgradeCancel
                        ? false
                        : _active.IsUpgradePending,
                    isSendingVideo: state == CallVideoStates.UpgradeReject ||
                                    state == CallVideoStates.UpgradeCancel
                        ? false
                        : _active.IsSendingVideo,
                    peerVideoOrientation: callEvent.HasVideoOrientation
                        ? (int?)callEvent.VideoOrientation
                        : null,
                    hasExplicitPeerVideoOrientation: callEvent.HasVideoOrientation
                        ? true
                        : (bool?)null);
                changed = !ReferenceEquals(next, _active);
                _active = next;
                SyncLocalVideoSendLocked();
            }

            Note(
                "video peer state=" + state +
                " callId=" + (callEvent.CallId ?? "-") +
                " upgrade=" + upgrade +
                " peerOn=" + peerOn);
            if (changed)
            {
                RaiseChanged();
            }
        }

        /// <summary>
        /// RTP frame-info low bits are counter-clockwise (zapo/iPhone); map to clockwise
        /// quarter turns for the call-screen <c>RotateTransform</c>. Prefer over stanza.
        /// </summary>
        private void ApplyPeerVideoOrientationFromRtp(int turns)
        {
            if (turns < 0 || turns > 3)
            {
                turns = 0;
            }

            // CCW → CW so Angle = turns * 90 matches XAML.
            int cwTurns = (4 - turns) % 4;

            bool changed;
            lock (_gate)
            {
                if (_active == null)
                {
                    return;
                }

                if (_active.HasExplicitPeerVideoOrientation &&
                    _active.PeerVideoOrientation == cwTurns)
                {
                    return;
                }

                _active = _active.With(
                    peerVideoOrientation: cwTurns,
                    hasExplicitPeerVideoOrientation: true);
                changed = true;
            }

            if (changed)
            {
                RaiseChanged();
            }
        }

        private async Task TransitionVideoAsync(
            int state,
            string dec,
            int? deviceOrientation,
            Func<ActiveCallSnapshot, ActiveCallSnapshot> after,
            CancellationToken cancellationToken)
        {
            ActiveCallSnapshot call;
            lock (_gate)
            {
                call = _active;
                if (call == null ||
                    (call.Phase != ActiveCallPhase.Connecting &&
                     call.Phase != ActiveCallPhase.Active &&
                     call.Phase != ActiveCallPhase.Dialing))
                {
                    Note("video transition skipped — no live call state=" + state);
                    return;
                }
            }

            Note("video transition state=" + state + " callId=" + call.CallId);
            try
            {
                await _signaling.SendVideoStateAsync(
                    call.CallId,
                    WireTo(call),
                    WireCreator(call),
                    state,
                    dec,
                    deviceOrientation,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Note("video transition failed state=" + state + " — " + ex.Message);
                return;
            }

            lock (_gate)
            {
                if (_active == null ||
                    !string.Equals(_active.CallId, call.CallId, StringComparison.Ordinal))
                {
                    return;
                }

                _active = after(_active);
                SyncLocalVideoSendLocked();
            }

            RaiseChanged();
        }

        /// <summary>
        /// Outbound H.264 is gated while an upgrade is still pending (meowcaller sendGated).
        /// </summary>
        private void SyncLocalVideoSendLocked()
        {
            bool enable = _active != null && _active.IsSendingVideo && !_active.IsUpgradePending;
            try
            {
                _engine?.SetLocalVideoSendEnabled(enable);
            }
            catch (Exception ex)
            {
                Note("video send enable failed — " + ex.Message);
            }
        }

        /// <summary>meowcaller onMuteStateFn — peer mute-state from any inbound mute_v2.</summary>
        private void ApplyRemoteMuteState(string muteState, string callId)
        {
            bool muted = string.Equals(muteState, "1", StringComparison.Ordinal);
            lock (_gate)
            {
                if (_active == null ||
                    (!string.IsNullOrWhiteSpace(callId) &&
                     !string.Equals(_active.CallId, callId, StringComparison.Ordinal)))
                {
                    Note(
                        "mute_v2 observed mute-state=" + (muteState ?? "-") +
                        " (no active call" +
                        (string.IsNullOrWhiteSpace(callId) ? string.Empty : " callId=" + callId) +
                        ")");
                    return;
                }

                if (_active.IsPeerMuted == muted)
                {
                    Note(
                        "mute_v2 observed mute-state=" + (muteState ?? "-") +
                        " callId=" + _active.CallId + " (unchanged)");
                    return;
                }

                _active = _active.With(isPeerMuted: muted);
            }

            Note(
                "mute_v2 peer muted=" + muted +
                (string.IsNullOrWhiteSpace(callId) ? string.Empty : " callId=" + callId));
            RaiseChanged();
        }

        /// <summary>meowcaller sendPreaccept — must not block the UI; sync completions finish inline.</summary>
        private void KickPreaccept(ActiveCallSnapshot ringing)
        {
            if (ringing == null)
            {
                return;
            }

            try
            {
                Task task = _signaling.PreacceptAsync(
                    ringing.CallId,
                    WireTo(ringing),
                    WireCreator(ringing),
                    CancellationToken.None);
                if (task == null || task.IsCompleted)
                {
                    return;
                }

                _ = ObserveSignalAsync(task, ringing.CallId);
            }
            catch
            {
            }
        }

        private async Task ObserveSignalAsync(Task task, string callId)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        /// <summary>A ring whose end status never reaches us must not hold the screen forever.</summary>
        private async Task DropUnansweredRingAsync(ActiveCallSnapshot ringing, DateTime offeredAtUtc)
        {
            TimeSpan left = ActiveCallEventPolicy.RingFreshWindow - (_utcNow() - offeredAtUtc);
            if (left > TimeSpan.Zero)
            {
                await _delay(left).ConfigureAwait(false);
            }

            CallEngine stop = null;
            lock (_gate)
            {
                if (!ReferenceEquals(_active, ringing))
                {
                    return;
                }

                Note("ring timeout callId=" + ringing.CallId);
                ClearActiveRememberingJoinLocked();
                _activeHints = null;
                stop = _engine;
                _engine = null;
            }

            TearDownEngine(stop);
            RaiseChanged();
        }

        /// <summary>
        /// Outbound dialing watchdog. Deadline starts at RingFreshWindow and is pushed out
        /// when the peer signals (preaccept / relaylatency / relay / transport) so a late
        /// accept under load is not killed by a fixed 60s terminate.
        /// </summary>
        private async Task WatchOutboundDialAsync(ActiveCallSnapshot dialing)
        {
            while (true)
            {
                TimeSpan left;
                lock (_gate)
                {
                    if (!IsOutboundDialing(dialing.CallId))
                    {
                        return;
                    }

                    left = _outboundDialDeadlineUtc - _utcNow();
                }

                if (left <= TimeSpan.Zero)
                {
                    break;
                }

                TimeSpan slice = left > TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2) : left;
                await _delay(slice).ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (!IsOutboundDialing(dialing.CallId))
                {
                    return;
                }
            }

            Note("dial timeout callId=" + dialing.CallId + " — terminating");
            await EndActiveCallAsync().ConfigureAwait(false);
        }

        /// <summary>Caller holds _gate.</summary>
        private void ExtendOutboundDialDeadlineLocked(string reason)
        {
            DateTime next = _utcNow() + TimeSpan.FromSeconds(45);
            if (next <= _outboundDialDeadlineUtc)
            {
                return;
            }

            _outboundDialDeadlineUtc = next;
            Note(
                "dial deadline extended reason=" + reason +
                " callId=" + (_active != null ? _active.CallId : "-") +
                " until=" + next.ToString("o"));
        }

        /// <summary>Caller holds _gate.</summary>
        private bool IsOutboundDialing(string callId) =>
            _active != null &&
            !_active.IsInbound &&
            _active.Phase == ActiveCallPhase.Dialing &&
            !string.IsNullOrWhiteSpace(callId) &&
            string.Equals(_active.CallId, callId.Trim(), StringComparison.Ordinal);

        private void KickRelayMedia()
        {
            _ = RunRelayMediaAsync();
        }

        private void ResetOutboundMuteGate()
        {
            _outboundMuteV2Sent = false;
            _outboundMuteArmed = false;
            _outboundPeerPrepared = false;
            Volatile.Write(ref _micMuted, 0);
            _liveSource = null;
        }

        /// <summary>
        /// Arm mute after media starts; send only once the peer has preaccepted
        /// (meowcaller: first mute_v2 follows relaylatency/transport).
        /// </summary>
        private void ArmOutboundMuteV2(ActiveCallSnapshot call)
        {
            if (call == null || call.IsInbound)
            {
                return;
            }

            lock (_gate)
            {
                _outboundMuteArmed = true;
            }

            KickOutboundMuteV2Unmuted(call);
        }

        private void MarkOutboundPeerPrepared(ActiveCallSnapshot call, string reason)
        {
            if (call == null || call.IsInbound)
            {
                return;
            }

            bool first;
            lock (_gate)
            {
                first = !_outboundPeerPrepared;
                _outboundPeerPrepared = true;
            }

            if (!first)
            {
                return;
            }

            Note("outbound peer prepared reason=" + (reason ?? "-") + " callId=" + call.CallId);
            KickOutboundMuteV2Unmuted(call);
        }

        /// <summary>Once per outbound call after media + peer preaccept (meowcaller mute_v2).</summary>
        private void KickOutboundMuteV2Unmuted(ActiveCallSnapshot call)
        {
            if (call == null || call.IsInbound)
            {
                return;
            }

            lock (_gate)
            {
                if (!IsActiveCall(call.CallId) ||
                    !OutboundMuteV2Timing.ShouldSend(
                        _outboundMuteArmed,
                        _outboundPeerPrepared,
                        _outboundMuteV2Sent))
                {
                    if (_outboundMuteArmed && !_outboundPeerPrepared && !_outboundMuteV2Sent)
                    {
                        Note("mute_v2 deferred — awaiting peer preaccept callId=" + call.CallId);
                    }

                    return;
                }

                _outboundMuteV2Sent = true;
            }

            try
            {
                Note("mute_v2 outbound mute-state=0 callId=" + call.CallId);
                Task task = _signaling.SendMuteV2Async(
                    call.CallId,
                    WireTo(call),
                    WireCreator(call),
                    "0",
                    CancellationToken.None);
                if (task != null && !task.IsCompleted)
                {
                    _ = ObserveSignalAsync(task, call.CallId);
                }
            }
            catch (Exception ex)
            {
                Note("mute_v2 outbound failed callId=" + call.CallId + " — " + ex.Message);
            }
        }

        private async Task RunRelayMediaAsync()
        {
            CallEngine engine;
            CallMediaHints hints;
            ActiveCallSnapshot active;
            CancellationTokenSource connectCts;
            lock (_gate)
            {
                engine = _engine;
                hints = _activeHints;
                active = _active;
                if (engine != null && engine.IsMediaLoopRunning)
                {
                    Note("relay media skipped — already running callId=" +
                         (active != null ? active.CallId : "-"));
                    return;
                }

                // meowcaller maybeStartMedia is once: do not cancel a live handshake for
                // every preaccept/relaylatency/transport (that caused DTLS storms).
                if (_mediaConnectBusy != 0)
                {
                    Note("relay media skipped — connect in flight callId=" +
                         (active != null ? active.CallId : "-"));
                    return;
                }

                _mediaConnectBusy = 1;
                connectCts = new CancellationTokenSource();
                _mediaConnectCts = connectCts;
            }

            try
            {
                if (engine == null || active == null || _io == null)
                {
                    Note("relay media skipped — no engine/io");
                    return;
                }

                // E2E-SRTP self must keep companion :device. Host SelfLid is often
                // JidHelper.Normalize'd (bare) — FormatE2E would then key as :0 while the
                // peer decrypts with offer call-creator (:n). Prefer WireCreator outbound.
                string selfLid = CallMediaIdentity.ResolveSelfLid(
                    active.IsInbound,
                    WireCreator(active),
                    _selfLid != null ? _selfLid() : null);
                RelayMediaConfig config = RelayMediaConfigMapper.From(
                    hints, active.CallId, selfLid, WireTo(active), inbound: active.IsInbound);
                bool missingCallKey = config == null ||
                                      config.CallKey == null ||
                                      config.CallKey.Length == 0;
                bool missingRelay = config == null ||
                                    config.RelayKey == null ||
                                    config.Endpoints.Count == 0;
                if (missingCallKey || missingRelay)
                {
                    Note(
                        "relay media skipped — missing relay hints callId=" + active.CallId +
                        " hasCallKey=" + !missingCallKey +
                        " hasRelayKey=" + (config != null && config.RelayKey != null) +
                        " endpoints=" + (config != null ? config.Endpoints.Count : 0));
                    return;
                }

                RelayMediaEndpoint endpoint = RelayMediaEndpointSelector.Select(
                    config.Endpoints, config.Inbound);
                IPEndPoint remote = RelayMediaLoop.ToEndPoint(endpoint);
                if (remote == null)
                {
                    Note("relay media skipped — bad endpoint callId=" + active.CallId);
                    return;
                }

                ICallUdpTransport udp = null;
                ICallAudioSource source = null;
                ICallAudioSink sink = null;
                try
                {
                    udp = _io.CreateUdpTransport();
                    Note("relay media connect callId=" + active.CallId + " to=" + remote);
                    RelayMediaChannel channel = await RelayMediaChannel
                        .ConnectAsync(udp, remote, connectCts.Token, ownsUdp: true)
                        .ConfigureAwait(false);
                    udp = null; // owned by channel

                    lock (_gate)
                    {
                        if (!ReferenceEquals(_engine, engine) ||
                            _active == null ||
                            !string.Equals(_active.CallId, active.CallId, StringComparison.Ordinal) ||
                            engine.IsMediaLoopRunning)
                        {
                            try
                            {
                                channel.Dispose();
                            }
                            catch
                            {
                            }

                            Note(
                                engine.IsMediaLoopRunning
                                    ? "relay media abandoned — already running callId=" + active.CallId
                                    : "relay media abandoned — call ended during connect callId=" + active.CallId);
                            return;
                        }
                    }

                    source = await StartAudioSourceAsync().ConfigureAwait(false);
                    sink = await StartAudioSinkAsync().ConfigureAwait(false);

                    ICallAudioSource capture = source;
                    bool micMuted = Volatile.Read(ref _micMuted) != 0;
                    lock (_gate)
                    {
                        _liveSource = capture;
                    }

                    try
                    {
                        capture?.SetMuted(micMuted);
                    }
                    catch (Exception ex)
                    {
                        Note("mute capture seed failed — " + ex.Message);
                    }

                    bool started;
                    try
                    {
                        Note(
                            "relay media start callId=" + active.CallId +
                            " endpoint=" + remote +
                            " tokenId=" + endpoint.TokenId +
                            " authTokenId=" + endpoint.AuthTokenId +
                            " isFna=" + endpoint.IsFna +
                            " hasSelfLid=" + !string.IsNullOrWhiteSpace(selfLid) +
                            " peerLid=" + (config.PeerLid ?? "-") +
                            " capture=" + (source != null) +
                            " playback=" + (sink != null) +
                            " micMuted=" + micMuted);
                        ICallVideoSink videoSink = null;
                        try
                        {
                            videoSink = _io?.CreateVideoSink();
                        }
                        catch (Exception ex)
                        {
                            Note("video sink create failed — " + ex.Message);
                        }

                        bool sendVideo = active.IsSendingVideo && !active.IsUpgradePending;
                        started = engine.StartRelayMedia(channel, config, new RelayMediaOptions
                        {
                            Encoder = new MlowEncoder(),
                            Decoder = sink != null ? new MlowDecoder() : null,
                            Source = source,
                            Sink = sink,
                            VideoSink = videoSink,
                            NextFrame = () => IsActiveMuted()
                                ? null
                                : (capture != null ? capture.TryReadFrame() : null),
                            Log = line => Note("relay loop " + line),
                            OnFirstDecodedAudio = () => OnMediaReady(active.CallId),
                            OnPeerVideoOrientation = ApplyPeerVideoOrientationFromRtp
                        });
                        if (started && sendVideo)
                        {
                            engine.SetLocalVideoSendEnabled(true);
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        try
                        {
                            channel.Dispose();
                        }
                        catch
                        {
                        }

                        Note("relay media abandoned — engine ended callId=" + active.CallId);
                        return;
                    }

                    if (!started)
                    {
                        try
                        {
                            channel.Dispose();
                        }
                        catch
                        {
                        }

                        try
                        {
                            source?.Dispose();
                        }
                        catch
                        {
                        }

                        try
                        {
                            sink?.Dispose();
                        }
                        catch
                        {
                        }

                        lock (_gate)
                        {
                            if (ReferenceEquals(_liveSource, source))
                            {
                                _liveSource = null;
                            }
                        }

                        source = null;
                        sink = null;
                        Note("relay media skipped — already running after connect callId=" + active.CallId);
                        return;
                    }

                    source = null; // owned by CallEngine via options
                    sink = null;
                    Note("relay media loop started callId=" + active.CallId);
                    // Arm mute; send only after peer preaccept (relay election underway).
                    if (!active.IsInbound)
                    {
                        ArmOutboundMuteV2(active);
                    }
                }
                catch (OperationCanceledException)
                {
                    Note("relay media connect cancelled callId=" + active.CallId);
                    if (udp != null)
                    {
                        try
                        {
                            udp.Dispose();
                        }
                        catch
                        {
                        }
                    }
                }
                catch (Exception ex)
                {
                    Note("relay media failed callId=" + active.CallId + " — " + ex.Message);
                    if (udp != null)
                    {
                        try
                        {
                            udp.Dispose();
                        }
                        catch
                        {
                        }
                    }

                    try
                    {
                        source?.Dispose();
                    }
                    catch
                    {
                    }

                    try
                    {
                        sink?.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _mediaConnectBusy = 0;
                }

                ClearMediaConnectCts(connectCts);
            }
        }

        private async Task<ICallAudioSource> StartAudioSourceAsync()
        {
            ICallAudioSource source = _io.CreateAudioSource();
            try
            {
                await source.StartAsync(CancellationToken.None).ConfigureAwait(false);
                return source;
            }
            catch (Exception ex)
            {
                Note("call capture unavailable — " + ex.Message);
                try
                {
                    source.Dispose();
                }
                catch
                {
                }

                return null;
            }
        }

        private async Task<ICallAudioSink> StartAudioSinkAsync()
        {
            ICallAudioSink sink = _io.CreateAudioSink();
            try
            {
                await sink.StartAsync(CancellationToken.None).ConfigureAwait(false);
                return sink;
            }
            catch (Exception ex)
            {
                Note("call playback unavailable — " + ex.Message);
                try
                {
                    sink.Dispose();
                }
                catch
                {
                }

                return null;
            }
        }

        private void OnMediaReady(string callId)
        {
            ActiveCallPhase from;
            bool promoted;
            lock (_gate)
            {
                from = _active != null ? _active.Phase : ActiveCallPhase.Ended;
                ActiveCallSnapshot next = ActiveCallMediaPhase.OnMediaReady(_active, callId, _utcNow());
                promoted = !ReferenceEquals(next, _active);
                _active = next;
                if (promoted)
                {
                    NoteJoinedLocked();
                }
            }

            Note("media ready (first inbound RTP) callId=" + callId + " phase=" + from + " promoted=" + promoted);
            RaiseChanged();
        }

        private bool IsActiveMuted()
        {
            if (Volatile.Read(ref _micMuted) != 0)
            {
                return true;
            }

            lock (_gate)
            {
                return _active != null && _active.IsMuted;
            }
        }

        private void StopEngine()
        {
            CallEngine engine;
            CancellationTokenSource connectCts;
            lock (_gate)
            {
                engine = _engine;
                _engine = null;
                _liveSource = null;
                connectCts = _mediaConnectCts;
                _mediaConnectCts = null;
            }

            CancelAndDisposeCts(connectCts);
            HangupEngine(engine);
        }

        /// <summary>Cancel in-flight media connect, then hang up the engine (if any).</summary>
        private void TearDownEngine(CallEngine engine)
        {
            CancellationTokenSource connectCts;
            lock (_gate)
            {
                connectCts = _mediaConnectCts;
                _mediaConnectCts = null;
                _liveSource = null;
            }

            CancelAndDisposeCts(connectCts);
            HangupEngine(engine);
        }

        private void ClearMediaConnectCts(CancellationTokenSource connectCts)
        {
            if (connectCts == null)
            {
                return;
            }

            lock (_gate)
            {
                if (ReferenceEquals(_mediaConnectCts, connectCts))
                {
                    _mediaConnectCts = null;
                }
            }

            CancelAndDisposeCts(connectCts);
        }

        private static void CancelAndDisposeCts(CancellationTokenSource cts)
        {
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch
            {
            }

            try
            {
                cts.Dispose();
            }
            catch
            {
            }
        }

        private static void HangupEngine(CallEngine engine)
        {
            if (engine == null)
            {
                return;
            }

            try
            {
                engine.Hangup();
            }
            catch
            {
            }
        }

        /// <returns>True when the snapshot changed (and <see cref="ActiveCallChanged"/> was raised).</returns>
        private bool UpdateAudio(
            Func<ActiveCallSnapshot, ActiveCallSnapshot> change,
            bool mediaControlsOnly)
        {
            lock (_gate)
            {
                if (_active == null)
                {
                    return false;
                }

                ActiveCallPhase phase = _active.Phase;
                bool allowed = mediaControlsOnly
                    ? phase == ActiveCallPhase.Dialing ||
                      phase == ActiveCallPhase.Connecting ||
                      phase == ActiveCallPhase.Active
                    : phase == ActiveCallPhase.Ringing ||
                      phase == ActiveCallPhase.Connecting ||
                      phase == ActiveCallPhase.Dialing ||
                      phase == ActiveCallPhase.Active;
                if (!allowed)
                {
                    Note(
                        "audio control skipped phase=" + phase +
                        " mediaControlsOnly=" + mediaControlsOnly);
                    return false;
                }

                _active = change(_active);
            }

            RaiseChanged();
            return true;
        }

        private void RaiseChanged() => ActiveCallChanged?.Invoke(this, EventArgs.Empty);

        /// <summary>meowcaller <c>m.from</c> for stanza <c>to=</c>.</summary>
        private static string WireTo(ActiveCallSnapshot call) =>
            call == null
                ? null
                : (!string.IsNullOrWhiteSpace(call.SignalingToJid)
                    ? call.SignalingToJid
                    : call.PeerJid);

        private static string WireCreator(ActiveCallSnapshot call)
        {
            if (call == null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(call.CallCreatorJid) ||
                JidHelper.IsCallRelayJid(call.CallCreatorJid))
            {
                return call.PeerJid;
            }

            return call.CallCreatorJid;
        }

        private void Note(string detail)
        {
            if (_log == null || string.IsNullOrEmpty(detail))
            {
                return;
            }

            try
            {
                _log("[Call] " + detail);
            }
            catch
            {
                // Diagnostics must never break hang-up / answer.
            }
        }
    }
}
