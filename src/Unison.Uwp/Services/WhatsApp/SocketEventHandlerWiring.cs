// =============================================================================
// SocketEventHandlerWiring
//
// Event wiring body. Called from UwpConnectionSocketSessionFactory so portable
// ConnectionConnectOpen never names SocketBridge; UWP-only. The wire owners
// (DI singletons) own the dispatches; this class only gates stale sockets.
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.State;
using Unison.Uwp.Client;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.Services.WhatsApp
{
    public sealed class SocketEventHandlerWiring
    {
        private readonly ConnectionSlot<IWireConnection> _socketSlot;
        private readonly JidAliasTable _jidAlias;
        private readonly QrCodeWireOwner _qrCode;
        private readonly SocketFacadeWireOwner _socketFacade;
        private readonly InboundWireNodeOwner _inboundWireNode;
        private readonly DecryptedMessageWireOwner _decryptedMessage;
        private readonly ConnectionSessionHost _session;
        private readonly OfflineReplayWireHost _offlineReplay;
        private readonly Action<string> _pairingTrace;

        public SocketEventHandlerWiring(
            ConnectionSlot<IWireConnection> socketSlot,
            JidAliasTable jidAlias,
            QrCodeWireOwner qrCode,
            SocketFacadeWireOwner socketFacade,
            InboundWireNodeOwner inboundWireNode,
            DecryptedMessageWireOwner decryptedMessage,
            ConnectionSessionHost session,
            OfflineReplayWireHost offlineReplay,
            Action<string> pairingTrace)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _jidAlias = jidAlias ?? throw new ArgumentNullException(nameof(jidAlias));
            _qrCode = qrCode ?? throw new ArgumentNullException(nameof(qrCode));
            _socketFacade = socketFacade ?? throw new ArgumentNullException(nameof(socketFacade));
            _inboundWireNode = inboundWireNode ?? throw new ArgumentNullException(nameof(inboundWireNode));
            _decryptedMessage = decryptedMessage ?? throw new ArgumentNullException(nameof(decryptedMessage));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _offlineReplay = offlineReplay ?? throw new ArgumentNullException(nameof(offlineReplay));
            _pairingTrace = pairingTrace ?? throw new ArgumentNullException(nameof(pairingTrace));
        }

        private bool IsCurrentSocket(object sender) =>
            sender != null && ReferenceEquals(_socketSlot.Current, sender);

        public void Attach(SocketBridge socket)
        {
            if (socket == null)
            {
                throw new ArgumentNullException(nameof(socket));
            }

            socket.OnQRCodeReceived += (s, qr) =>
                _qrCode.Handle(qr, IsCurrentSocket(s));

            socket.OnPresenceUpdate += (s, e) =>
            {
                if (!IsCurrentSocket(s))
                {
                    return;
                }

                _socketFacade.HandlePresence(e);
            };

            // Goes to the socket in the slot, which is still the previous one while a new
            // socket is being wired.
            (_socketSlot.Current as SocketBridge)?.RegisterJidAliases(_jidAlias.Snapshot(), "service-known-aliases");

            socket.OnAuthStateUpdate += async (s, e) =>
            {
                if (!IsCurrentSocket(s))
                {
                    return;
                }

                await _session.AuthStateWire.RunAsync().ConfigureAwait(false);
            };

            socket.OnConnectionUpdate += (s, status) =>
            {
                if (!IsCurrentSocket(s))
                {
                    Debug.WriteLine("[WhatsAppService] Ignoring stale socket status: " + status);
                    return;
                }

                _session.ConnectionUpdateWire.Handle(status);
            };

            socket.OnSessionInitialized += async (s, e) =>
            {
                if (!IsCurrentSocket(s))
                {
                    _pairingTrace("OnSessionInitialized IGNORED (stale socket)");
                    return;
                }

                await _session.SessionInitializedWire.RunAsync().ConfigureAwait(false);
            };

            socket.OnStreamError += (s, code) =>
                _session.SocketErrorWire.HandleStreamError(code, IsCurrentSocket(s));

            socket.OnError += async (s, ex) =>
                await _session.SocketErrorWire.HandleErrorAsync(
                    ex,
                    IsCurrentSocket(s),
                    socket.IsConnected,
                    socket.IsHandshakeComplete).ConfigureAwait(false);

            socket.OnMessage += (s, node) =>
            {
                if (!IsCurrentSocket(s))
                {
                    return;
                }

                _inboundWireNode.Handle(node);
            };

            // Not gated on current socket — see HistorySyncWireApply header.
            socket.OnHistorySyncReceived += (s, sync) =>
                _offlineReplay.HistorySyncWire.Run(sync);

            socket.OnDecryptedMessageReceived += (s, e) =>
            {
                if (!IsCurrentSocket(s) || e == null)
                {
                    return Task.CompletedTask;
                }

                _decryptedMessage.Handle(
                    e.FromJid,
                    e.Participant,
                    e.ParticipantAlt,
                    e.AddressingMode,
                    e.MessageId,
                    e.Message,
                    e.Timestamp,
                    e.IsFromMe,
                    e.PushName,
                    e.VerifiedName,
                    e.SenderLid,
                    e.PeerRecipientPn,
                    e.PeerRecipientLid,
                    e.RecipientJid,
                    e.IsOffline);
                return Task.CompletedTask;
            };

            socket.OnMissingMessageDetected += (s, e) =>
            {
                if (!IsCurrentSocket(s) || e == null)
                {
                    return;
                }

                _socketFacade.HandleMissingMessage(
                    e.ChatJid,
                    e.Participant,
                    e.MessageId,
                    e.IsFromMe,
                    e.Timestamp,
                    e.Reason);
            };

            socket.OnOutgoingMessageStatusChanged += (s, e) =>
            {
                if (!IsCurrentSocket(s))
                {
                    return;
                }

                _ = _socketFacade.HandleOutgoingStatusAsync(
                    e?.MessageId,
                    e?.Status,
                    e?.Error);
            };

            socket.OnReceiptReceived += (s, node) =>
            {
                if (!IsCurrentSocket(s))
                {
                    return;
                }

                _ = _socketFacade.HandleReceiptAsync(node);
            };

            socket.OnReceivedPendingNotifications += async (s, offlineCount) =>
            {
                if (!IsCurrentSocket(s))
                {
                    return;
                }

                await _offlineReplay.OfflineReplayRelease.RunAsync(offlineCount).ConfigureAwait(false);
            };

            // Dirty bits and server_sync are answered inside the session now: the socket layer
            // clears the flag and its own app state module runs the resync, so there is nothing
            // for the service to coordinate.
        }
    }
}
