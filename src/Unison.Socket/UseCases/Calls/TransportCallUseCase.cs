// =============================================================================
// TransportCallUseCase
//
// Outbound <transport> (meowcaller BuildTransport / WACRG SIG-05). Callee replies
// to peer ICE candidate type "3" with keepalive/reply type "9".
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Messages;
using Unison.Socket.Session;

namespace Unison.Socket.UseCases.Calls
{
    public sealed class TransportCallUseCase
    {
        private readonly ConnectionHandler _connection;
        private readonly ISocketLog _log;

        public TransportCallUseCase(ConnectionHandler connection, ISocketLog log = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _log = log ?? NullSocketLog.Instance;
        }

        public async Task ExecuteAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            string transportMessageType = null,
            string p2pCandRound = null,
            byte[] relayTe = null)
        {
            string meJid = _connection.MeId;
            string stanzaId = !string.IsNullOrEmpty(meJid)
                ? MessageContent.GenerateMessageId(meJid)
                : _connection.GenerateMessageTag();

            BinaryNode node = CallStanzaBuilders.BuildTransport(
                callId,
                toJid,
                callCreatorJid,
                transportMessageType,
                p2pCandRound,
                relayTe,
                stanzaId: stanzaId,
                meJid: null);

            _log.Info(
                "[Call] transport send callId=" + callId +
                " to=" + toJid +
                " creator=" + callCreatorJid +
                " type=" + (transportMessageType ?? "-") +
                " round=" + (p2pCandRound ?? "-") +
                " id=" + stanzaId);

            try
            {
                await _connection.SendNodeAsync(node).ConfigureAwait(false);
                _log.Info(
                    "[Call] transport sent callId=" + callId +
                    " type=" + (transportMessageType ?? "-"));
            }
            catch (Exception ex)
            {
                _log.Warn("[Call] Failed to send transport for " + callId, ex);
                throw;
            }
        }
    }
}
