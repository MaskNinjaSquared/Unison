// =============================================================================
// CallEventNotifyRequest
//
// Host → MessageFacade: turn a finished CallHandler status into chat chrome.
// =============================================================================
using System;

namespace Unison.Core.Models
{
    public enum CallEventChromeKind
    {
        Missed = 0,
        Completed = 1,
        /// <summary>Live offer / offer_notice — toast only, no CallLog / chrome.</summary>
        Incoming = 2,
        /// <summary>Incoming Accept/Terminate on a companion that cannot answer locally.</summary>
        AnsweredElsewhere = 3
    }

    public sealed class CallEventNotifyRequest
    {
        public string ChatJid { get; set; }

        public string CallId { get; set; }

        public CallEventChromeKind Kind { get; set; }

        public bool IsVideo { get; set; }

        public DateTime TimestampUtc { get; set; }

        /// <summary>CallOffer.From — who initiated; used for Outgoing vs Incoming.</summary>
        public string CallerJid { get; set; }

        /// <summary>
        /// Outer <c>&lt;call from&gt;</c> (meowcaller <c>ev.From</c> / <c>m.from</c>) — stanza
        /// <c>to=</c> for preaccept/accept/reject/terminate. May differ from <see cref="ChatJid"/>.
        /// </summary>
        public string SignalingToJid { get; set; }

        /// <summary>Raw action child tag (offer, mute_v2, terminate, …).</summary>
        public string ActionTag { get; set; }

        /// <summary>Optional reject / terminate reason from the wire.</summary>
        public string Reason { get; set; }

        /// <summary>mute_v2 <c>mute-state</c> ("0" / "1") when the action carried it.</summary>
        public string MuteState { get; set; }

        /// <summary>transport <c>transport-message-type</c> when present (WACRG SIG-05).</summary>
        public string TransportMessageType { get; set; }

        /// <summary>transport <c>p2p-cand-round</c> when present.</summary>
        public string P2pCandRound { get; set; }

        /// <summary>Wire duration when present; 0 if unknown.</summary>
        public int DurationSeconds { get; set; }

        /// <summary>Engine-only action (mute_v2, relaylatency, transport): no chrome, CallLog or toast.</summary>
        public bool IsSignalingControl { get; set; }

        /// <summary>Action call-creator — the call-creator attribute on replies.</summary>
        public string CallCreatorJid { get; set; }

        /// <summary>callKey / relay carried by this stanza; null when it carried none.</summary>
        public CallMediaHints MediaHints { get; set; }

        /// <summary>Mid-call <c>&lt;video state&gt;</c> when <see cref="ActionTag"/> is video.</summary>
        public int VideoState { get; set; }

        /// <summary>Peer orientation from a video stanza (0..3).</summary>
        public int VideoOrientation { get; set; }

        /// <summary>True when the video stanza carried <c>device_orientation</c>.</summary>
        public bool HasVideoOrientation { get; set; }

        /// <summary><c>dec</c> on a mid-call video stanza.</summary>
        public string VideoDec { get; set; }
    }
}
