using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Socket.Abstractions;
using Unison.Socket.Messages;
using Unison.Socket.Session;
using Unison.Socket.UseCases.Calls;
using Unison.Voip.Abstractions;
using AppSessionProvider = Unison.WhatsAppClient.Abstractions.IWhatsAppSessionProvider;

namespace Unison.WhatsAppClient.Calls
{
    /// <summary>
    /// Forwards offer/preaccept/accept/reject/terminate onto the live session connection.
    /// </summary>
    public sealed class SocketCallSignalingChannel : ICallSignalingChannel
    {
        private readonly AppSessionProvider _sessions;
        private readonly Func<MessageModule> _messages;

        public SocketCallSignalingChannel(
            AppSessionProvider sessions,
            Func<MessageModule> messages = null)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _messages = messages;
        }

        public Task<CallOfferWireResult> OfferAudioAsync(
            string peerJid,
            CancellationToken cancellationToken) =>
            OfferCallAsync(peerJid, isVideo: false, cancellationToken);

        public async Task<CallOfferWireResult> OfferCallAsync(
            string peerJid,
            bool isVideo,
            CancellationToken cancellationToken)
        {
            MessageModule module = RequireMessages();
            OfferCallResult result = await module.OfferCall
                .ExecuteAsync(peerJid, isVideo)
                .ConfigureAwait(false);
            return new CallOfferWireResult
            {
                CallId = result.CallId,
                PeerJid = result.PeerJid,
                CallCreatorJid = result.CallCreatorJid,
                CallKey = result.CallKey
            };
        }

        public Task PreacceptAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new PreacceptCallUseCase(connection, log).ExecuteAsync(callId, toJid, callCreatorJid);
        }

        public Task AcceptAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            bool isVideo,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new AcceptCallUseCase(connection, log).ExecuteAsync(
                callId,
                toJid,
                callCreatorJid,
                isVideo);
        }

        public Task RejectAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new RejectCallUseCase(connection, log).ExecuteAsync(callId, toJid, callCreatorJid);
        }

        public Task TerminateAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            string reason,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new TerminateCallUseCase(connection, log).ExecuteAsync(
                callId,
                toJid,
                callCreatorJid,
                reason);
        }

        public Task SendRelayLatencyAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            uint latencyMs,
            string relayName,
            byte[] addressBytes,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new RelayLatencyCallUseCase(connection, log).ExecuteAsync(
                callId,
                toJid,
                callCreatorJid,
                latencyMs,
                relayName,
                addressBytes);
        }

        public Task SendMuteV2Async(
            string callId,
            string toJid,
            string callCreatorJid,
            string muteState,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new MuteV2CallUseCase(connection, log).ExecuteAsync(
                callId,
                toJid,
                callCreatorJid,
                muteState);
        }

        public Task SendTransportAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            string transportMessageType,
            string p2pCandRound,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new TransportCallUseCase(connection, log).ExecuteAsync(
                callId,
                toJid,
                callCreatorJid,
                transportMessageType,
                p2pCandRound);
        }

        public Task SendVideoStateAsync(
            string callId,
            string toJid,
            string callCreatorJid,
            int state,
            string dec,
            int? deviceOrientation,
            CancellationToken cancellationToken)
        {
            ConnectionHandler connection;
            ISocketLog log;
            Require(out connection, out log);
            return new VideoStateCallUseCase(connection, log).ExecuteAsync(
                callId,
                toJid,
                callCreatorJid,
                state,
                dec,
                deviceOrientation);
        }

        private void Require(out ConnectionHandler connection, out ISocketLog log)
        {
            WhatsAppSession session = _sessions.Current;
            if (session == null || session.Connection == null)
            {
                throw new InvalidOperationException("No live WhatsApp session for call signaling.");
            }

            connection = session.Connection;
            log = session.Log ?? NullSocketLog.Instance;
        }

        private MessageModule RequireMessages()
        {
            MessageModule module = _messages != null ? _messages() : null;
            if (module == null || module.OfferCall == null)
            {
                throw new InvalidOperationException("No live message module for call offer.");
            }

            return module;
        }
    }
}
