using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts.WhatsApp
{
    /// <summary>
    /// Call signaling and the one call the screen tracks. Media accept/offer stay gated until
    /// the Voip engine lands (<see cref="IsMediaAvailable"/>).
    /// </summary>
    public interface ICallService
    {
        /// <summary>
        /// Places a 1:1 audio call (meowcaller placeCall). Opens the call screen in Dialing.
        /// </summary>
        Task StartOutgoingAudioCallAsync(
            string peerJid,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// Places a 1:1 video call (offer with <c>&lt;video&gt;</c>). Opens Dialing as video.
        /// </summary>
        Task StartOutgoingVideoCallAsync(
            string peerJid,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Reject an inbound ringing offer.</summary>
        Task RejectAsync(
            string callId,
            string peerJid,
            string callCreatorJid,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Terminate / hang up.</summary>
        Task HangupAsync(
            string callId,
            string peerJid,
            string callCreatorJid,
            string reason = null,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>True when the host can place/answer with media (engine ready).</summary>
        bool IsMediaAvailable { get; }

        /// <summary>The call the screen shows, or null when none is up.</summary>
        ActiveCallSnapshot ActiveCall { get; }

        /// <summary>
        /// True when this device reached Connecting/Active for <paramref name="callId"/>
        /// (sticky after hangup so call-log chrome can tell local answer from answered-elsewhere).
        /// </summary>
        bool WasJoinedOnThisDevice(string callId);

        /// <summary>
        /// Local wall-clock duration for a joined call when the wire stanza omitted
        /// <c>duration</c>/<c>secs</c>. 0 when unknown.
        /// </summary>
        int GetJoinedDurationSeconds(string callId);

        /// <summary>
        /// Whether the call screen on this device treated <paramref name="callId"/> as inbound.
        /// Sticky for the last dialed/rung call — Accept stanzas put the peer in
        /// <c>from=</c>, so Recents must not trust that alone for Outgoing vs Incoming.
        /// </summary>
        bool TryGetLocalCallIsInbound(string callId, out bool isInbound);

        /// <summary>Raised off the UI thread whenever <see cref="ActiveCall"/> changes.</summary>
        event EventHandler ActiveCallChanged;

        /// <summary>Live call statuses from the socket: a fresh offer rings, a later status ends it.</summary>
        void NotifyCallEvents(IReadOnlyList<CallEventNotifyRequest> events);

        /// <summary>Rejects a ringing offer, hangs up anything else. No-op when nothing is up.</summary>
        Task EndActiveCallAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// Accepts an inbound ring (meowcaller): phase → Connecting and the accept stanza goes
        /// out at once, without waiting for the caller's <c>mute_v2</c>.
        /// Media/engine still gated by <see cref="IsMediaAvailable"/>. No-op when nothing is ringing.
        /// </summary>
        Task AnswerActiveCallAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// While a video offer is ringing: whether Accept starts our camera (default true).
        /// No-op when not ringing or the offer is audio-only.
        /// </summary>
        void SetAnswerWithVideo(bool enabled);

        /// <summary>Mute applies once dialing or connected.</summary>
        void SetMuted(bool muted);

        /// <summary>Speaker flag applies while ringing, connecting, dialing or active.</summary>
        void SetSpeakerOn(bool on);

        /// <summary>Bluetooth applies once dialing or connected.</summary>
        void SetBluetoothOn(bool on);

        /// <summary>
        /// Request audio→video upgrade (meowcaller StartVideo / state 11). No-op unless
        /// Connecting or Active on an audio call.
        /// </summary>
        Task RequestVideoUpgradeAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Accept a peer upgrade request (state 4). Does not turn our camera on.</summary>
        Task AcceptVideoUpgradeAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Reject a peer upgrade request (state 5).</summary>
        Task RejectVideoUpgradeAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Stop our outbound video (state 6) while keeping the audio call.</summary>
        Task StopVideoAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// Toggle camera on an already-video call (state 0/1). For from-start video or
        /// after an accepted upgrade.
        /// </summary>
        Task SetVideoEnabledAsync(
            bool enabled,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>
        /// Push one local H.264 Annex-B access unit to the peer (meowcaller SendVideo).
        /// Host capture (UWP MediaCapture sink) calls this; no-op when media is down.
        /// </summary>
        bool TrySendVideoFrame(byte[] annexBAccessUnit, TimeSpan frameDuration);
    }
}
