// =============================================================================
// VideoStateCallUseCase
//
// Outbound mid-call <video state=…> (meowcaller BuildVideoStateWithParams).
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Messages;
using Unison.Socket.Session;

namespace Unison.Socket.UseCases.Calls
{
    public sealed class VideoStateCallUseCase
    {
        private readonly ConnectionHandler _connection;
        private readonly ISocketLog _log;

        public VideoStateCallUseCase(ConnectionHandler connection, ISocketLog log = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _log = log ?? NullSocketLog.Instance;
        }

        public async Task ExecuteAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            int state,
            string dec = null,
            int? deviceOrientation = null)
        {
            string meJid = _connection.MeId;
            string stanzaId = !string.IsNullOrEmpty(meJid)
                ? MessageContent.GenerateMessageId(meJid)
                : _connection.GenerateMessageTag();

            BinaryNode node = CallStanzaBuilders.BuildVideoState(
                callId,
                toJid,
                callCreatorJid,
                stanzaId,
                state,
                dec,
                deviceOrientation);

            _log.Info(
                "[Call] video send callId=" + callId +
                " to=" + toJid +
                " creator=" + callCreatorJid +
                " state=" + state +
                " dec=" + (dec ?? "-") +
                " id=" + stanzaId);

            try
            {
                await _connection.SendNodeAsync(node).ConfigureAwait(false);
                _log.Info("[Call] video sent callId=" + callId + " state=" + state);
            }
            catch (Exception ex)
            {
                _log.Warn("[Call] Failed to send video state for " + callId, ex);
                throw;
            }
        }
    }
}
