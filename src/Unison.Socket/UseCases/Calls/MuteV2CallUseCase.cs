// =============================================================================
// MuteV2CallUseCase
//
// Outbound mute_v2 (meowcaller BuildMuteV2). First mute-state=0 after media
// unlocks the callee's deferred accept; later sends toggle in-call mute.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Messages;
using Unison.Socket.Session;

namespace Unison.Socket.UseCases.Calls
{
    public sealed class MuteV2CallUseCase
    {
        private readonly ConnectionHandler _connection;
        private readonly ISocketLog _log;

        public MuteV2CallUseCase(ConnectionHandler connection, ISocketLog log = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _log = log ?? NullSocketLog.Instance;
        }

        public async Task ExecuteAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            string muteState)
        {
            string meJid = _connection.MeId;
            string stanzaId = !string.IsNullOrEmpty(meJid)
                ? MessageContent.GenerateMessageId(meJid)
                : _connection.GenerateMessageTag();

            BinaryNode node = CallStanzaBuilders.BuildMuteV2(
                callId,
                toJid,
                callCreatorJid,
                muteState,
                stanzaId: stanzaId,
                meJid: null);

            _log.Info(
                "[Call] mute_v2 send callId=" + callId +
                " to=" + toJid +
                " creator=" + callCreatorJid +
                " mute-state=" + muteState +
                " id=" + stanzaId);

            try
            {
                await _connection.SendNodeAsync(node).ConfigureAwait(false);
                _log.Info("[Call] mute_v2 sent callId=" + callId + " mute-state=" + muteState);
            }
            catch (Exception ex)
            {
                _log.Warn("[Call] Failed to send mute_v2 for " + callId, ex);
                throw;
            }
        }
    }
}
