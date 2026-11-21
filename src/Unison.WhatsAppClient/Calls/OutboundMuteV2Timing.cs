// =============================================================================
// OutboundMuteV2Timing
//
// When the dialer may send the first mute_v2 mute-state=0. meowcaller notes that
// the callee's first mute_v2 arrives right after relaylatency/transport — sending
// ours before the peer has preaccepted races the relay election (live dump:
// mute before preaccept → peer transport loop).
// =============================================================================
namespace Unison.WhatsAppClient.Calls
{
    public static class OutboundMuteV2Timing
    {
        public static bool ShouldSend(bool mediaLoopStarted, bool peerPrepared, bool alreadySent) =>
            mediaLoopStarted && peerPrepared && !alreadySent;
    }
}
