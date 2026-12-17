// =============================================================================
// ActiveCallSnapshot
//
// What the call screen shows for the one call ICallService is tracking.
// Immutable: the façade publishes a new snapshot on every change.
// =============================================================================
using System;

namespace Unison.Core.Models
{
    public enum ActiveCallPhase
    {
        Dialing,
        Ringing,
        Connecting,
        Active,
        Ended
    }

    public sealed class ActiveCallSnapshot
    {
        public ActiveCallSnapshot(
            string callId,
            string peerJid,
            string callCreatorJid,
            bool isInbound,
            bool isVideo,
            ActiveCallPhase phase,
            DateTime? connectedAtUtc = null,
            bool isMuted = false,
            bool isSpeakerOn = false,
            bool isBluetoothOn = false,
            string signalingToJid = null,
            bool isPeerMuted = false,
            bool isSendingVideo = false,
            bool isPeerVideoActive = false,
            bool isUpgradePending = false,
            bool isUpgradeRequested = false,
            int peerVideoOrientation = 0,
            int localVideoOrientation = 0)
        {
            CallId = callId;
            PeerJid = peerJid;
            CallCreatorJid = callCreatorJid;
            IsInbound = isInbound;
            IsVideo = isVideo;
            Phase = phase;
            ConnectedAtUtc = connectedAtUtc;
            IsMuted = isMuted;
            IsSpeakerOn = isSpeakerOn;
            IsBluetoothOn = isBluetoothOn;
            SignalingToJid = string.IsNullOrWhiteSpace(signalingToJid) ? peerJid : signalingToJid;
            IsPeerMuted = isPeerMuted;
            IsSendingVideo = isSendingVideo;
            IsPeerVideoActive = isPeerVideoActive;
            IsUpgradePending = isUpgradePending;
            IsUpgradeRequested = isUpgradeRequested;
            PeerVideoOrientation = ClampOrientation(peerVideoOrientation);
            LocalVideoOrientation = ClampOrientation(localVideoOrientation);
        }

        public string CallId { get; }

        /// <summary>UI / chat identity (PN or resolved peer).</summary>
        public string PeerJid { get; }

        public string CallCreatorJid { get; }

        /// <summary>meowcaller <c>m.from</c> — wire <c>to=</c> for call stanzas.</summary>
        public string SignalingToJid { get; }

        public bool IsInbound { get; }

        public bool IsVideo { get; }

        public ActiveCallPhase Phase { get; }

        public DateTime? ConnectedAtUtc { get; }

        public bool IsMuted { get; }

        public bool IsSpeakerOn { get; }

        public bool IsBluetoothOn { get; }

        /// <summary>Peer reported muted via inbound mute_v2 (meowcaller onMuteStateFn).</summary>
        public bool IsPeerMuted { get; }

        /// <summary>We are sending camera (or waiting on an upgrade gate).</summary>
        public bool IsSendingVideo { get; }

        /// <summary>Peer camera is on (state 1 / 11).</summary>
        public bool IsPeerVideoActive { get; }

        /// <summary>We sent upgrade request v2 and await accept/reject.</summary>
        public bool IsUpgradePending { get; }

        /// <summary>Peer asked for audio→video upgrade; show accept/deny.</summary>
        public bool IsUpgradeRequested { get; }

        /// <summary>Peer frame orientation in quarter turns (0..3).</summary>
        public int PeerVideoOrientation { get; }

        /// <summary>Local camera orientation announced to the peer (0..3).</summary>
        public int LocalVideoOrientation { get; }

        /// <summary>Show the remote video surface (native video call or peer camera).</summary>
        public bool ShowsRemoteVideo => IsVideo || IsPeerVideoActive;

        public ActiveCallSnapshot With(
            ActiveCallPhase? phase = null,
            DateTime? connectedAtUtc = null,
            bool? isMuted = null,
            bool? isSpeakerOn = null,
            bool? isBluetoothOn = null,
            bool? isPeerMuted = null,
            bool? isVideo = null,
            bool? isSendingVideo = null,
            bool? isPeerVideoActive = null,
            bool? isUpgradePending = null,
            bool? isUpgradeRequested = null,
            int? peerVideoOrientation = null,
            int? localVideoOrientation = null) =>
            new ActiveCallSnapshot(
                CallId,
                PeerJid,
                CallCreatorJid,
                IsInbound,
                isVideo ?? IsVideo,
                phase ?? Phase,
                connectedAtUtc ?? ConnectedAtUtc,
                isMuted ?? IsMuted,
                isSpeakerOn ?? IsSpeakerOn,
                isBluetoothOn ?? IsBluetoothOn,
                SignalingToJid,
                isPeerMuted ?? IsPeerMuted,
                isSendingVideo ?? IsSendingVideo,
                isPeerVideoActive ?? IsPeerVideoActive,
                isUpgradePending ?? IsUpgradePending,
                isUpgradeRequested ?? IsUpgradeRequested,
                peerVideoOrientation ?? PeerVideoOrientation,
                localVideoOrientation ?? LocalVideoOrientation);

        private static int ClampOrientation(int value) =>
            value < 0 || value > 3 ? 0 : value;
    }
}
