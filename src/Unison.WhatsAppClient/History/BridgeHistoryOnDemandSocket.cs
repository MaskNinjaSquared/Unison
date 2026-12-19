// =============================================================================
// BridgeHistoryOnDemandSocket
//
// Forwards IHistoryOnDemandSocket to the live IHistoryWireSocket from the bridge.
// HistoryFacade reaches the wire through this port — not WhatsAppService.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Core.Contracts.WhatsApp;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.History
{
    public sealed class BridgeHistoryOnDemandSocket : IHistoryOnDemandSocket
    {
        private readonly Func<IHistoryWireSocket> _socket;

        public BridgeHistoryOnDemandSocket(Func<IHistoryWireSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool IsReady
        {
            get
            {
                IHistoryWireSocket socket = _socket();
                return socket != null && socket.IsHandshakeComplete;
            }
        }

        public string GenerateMessageId()
        {
            IHistoryWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: no message id for on-demand history.");
            }

            return socket.GenerateMessageId();
        }

        public Task<string> RequestChatHistoryAsync(
            string chatJid,
            string oldestMessageId,
            bool oldestFromMe,
            long oldestTimestampMs,
            int count,
            string stanzaId)
        {
            IHistoryWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: chat history on-demand was not sent.");
            }

            return socket.RequestHistorySyncOnDemandAsync(
                chatJid,
                oldestMessageId,
                oldestFromMe,
                oldestTimestampMs,
                count,
                stanzaId);
        }

        public Task<string> RequestFullHistoryAsync(string stanzaId, string requestId = null)
        {
            IHistoryWireSocket socket = _socket();
            if (socket == null)
            {
                throw new InvalidOperationException("Not connected: full history on-demand was not sent.");
            }

            return socket.RequestFullHistorySyncOnDemandAsync(stanzaId, requestId);
        }
    }
}
