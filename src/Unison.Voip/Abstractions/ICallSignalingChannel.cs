using System.Threading;
using System.Threading.Tasks;

namespace Unison.Voip.Abstractions
{
    /// <summary>
    /// Sends outbound call stanzas on the chat socket (Socket UseCases behind the host).
    /// </summary>
    public interface ICallSignalingChannel
    {
        /// <summary>Places a 1:1 audio offer (meowcaller placeCall).</summary>
        Task<CallOfferWireResult> OfferAudioAsync(
            string peerJid,
            CancellationToken cancellationToken);

        /// <summary>Places a 1:1 offer; <paramref name="isVideo"/> adds the offer <c>&lt;video&gt;</c> child.</summary>
        Task<CallOfferWireResult> OfferCallAsync(
            string peerJid,
            bool isVideo,
            CancellationToken cancellationToken);

        /// <summary>Eager prep when an inbound offer rings (meowcaller sendPreaccept).</summary>
        Task PreacceptAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            CancellationToken cancellationToken);

        /// <summary>Answer on the wire (meowcaller BuildAccept). No media yet.</summary>
        Task AcceptAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            bool isVideo,
            CancellationToken cancellationToken);

        Task RejectAsync(string callId, string toJid, string callCreatorJid, CancellationToken cancellationToken);

        Task TerminateAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            string reason,
            CancellationToken cancellationToken);

        /// <summary>Callee echo of one caller relaylatency probe (meowcaller onRelayLatency).</summary>
        Task SendRelayLatencyAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            uint latencyMs,
            string relayName,
            byte[] addressBytes,
            CancellationToken cancellationToken);

        /// <summary>
        /// Outbound mute_v2 (meowcaller BuildMuteV2). First <c>mute-state=0</c> after
        /// media unlocks the callee's deferred accept.
        /// </summary>
        Task SendMuteV2Async(
            string callId,
            string toJid,
            string callCreatorJid,
            string muteState,
            CancellationToken cancellationToken);

        /// <summary>
        /// Outbound transport (meowcaller BuildTransport / WACRG SIG-05). Callee replies
        /// to peer ICE type "3" with keepalive/reply type "9".
        /// </summary>
        Task SendTransportAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            string transportMessageType,
            string p2pCandRound,
            CancellationToken cancellationToken);

        /// <summary>
        /// Mid-call <c>&lt;video state&gt;</c> (meowcaller BuildVideoState). Used for
        /// audio→video upgrade, accept/reject, stop, and camera on/off.
        /// </summary>
        Task SendVideoStateAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            int state,
            string dec,
            int? deviceOrientation,
            CancellationToken cancellationToken);
    }
}
