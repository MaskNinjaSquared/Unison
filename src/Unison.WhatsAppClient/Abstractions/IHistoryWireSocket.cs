// =============================================================================
// IHistoryWireSocket
//
// Peer requests to the phone on the live socket: on-demand history and
// placeholder resend.
// =============================================================================
using System.Threading.Tasks;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IHistoryWireSocket : IWireSocket
    {
        Task<string> RequestHistorySyncOnDemandAsync(
            string jid,
            string lastMsgId,
            bool lastMsgFromMe,
            long lastMsgTimestamp,
            int count,
            string explicitStanzaId = null);

        /// <param name="requestId">
        /// Identifies the request inside the chunks that answer it, which is what lets a caller
        /// tell its own history from whatever else the phone is sending. Different from the
        /// stanza id: that one only names the ack.
        /// </param>
        Task<string> RequestFullHistorySyncOnDemandAsync(string explicitStanzaId = null, string requestId = null);

        Task<string> RequestPlaceholderResendAsync(
            global::Proto.MessageKey messageKey,
            string explicitStanzaId = null);
    }
}
