// =============================================================================
// OutgoingMessageOwner
//
// Owns IOutgoingMessageHost: the socket writes, persistence and counters the
// send flow on MessageFacade reaches. Each member is one step the old send
// methods took inline; the order is decided by OutgoingTextSend and
// OutgoingMediaSend. Reconnect stays with the connection host (ensure only).
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class OutgoingMessageOwner : IOutgoingMessageHost
    {
        private readonly Func<IConnectionEnsureHost> _ensure;
        private readonly ConnectionSlot<IWhatsAppSocket> _socket;
        private readonly LiveMessagePersist _liveMessages;
        private readonly ChatCatalogPersistenceHost _catalogPersistence;
        private readonly ConnectionSessionHost _connectionSession;
        private readonly ConnectionEventHub _events;
        private readonly SendDiagnosticsCounters _counters;
        private readonly IRuntimeDiagnostics _diagnostics;

        public OutgoingMessageOwner(
            Func<IConnectionEnsureHost> ensure,
            ConnectionSlot<IWhatsAppSocket> socket,
            LiveMessagePersist liveMessages,
            ChatCatalogPersistenceHost catalogPersistence,
            ConnectionSessionHost connectionSession,
            ConnectionEventHub events,
            SendDiagnosticsCounters counters,
            IRuntimeDiagnostics diagnostics)
        {
            _ensure = ensure ?? throw new ArgumentNullException(nameof(ensure));
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _liveMessages = liveMessages ?? throw new ArgumentNullException(nameof(liveMessages));
            _catalogPersistence = catalogPersistence ?? throw new ArgumentNullException(nameof(catalogPersistence));
            _connectionSession = connectionSession ?? throw new ArgumentNullException(nameof(connectionSession));
            _events = events ?? throw new ArgumentNullException(nameof(events));
            _counters = counters ?? throw new ArgumentNullException(nameof(counters));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        private bool IsConnected
        {
            get
            {
                IWhatsAppSocket socket = _socket.Current;
                return socket != null && socket.IsConnected && socket.IsHandshakeComplete;
            }
        }

        public Task EnsureConnectedAsync() => _ensure().EnsureConnectedAsync();

        public Task SendImageAsync(string jid, byte[] imageBytes, string caption, string messageId) =>
            Task.Run(async () => await _socket.Current.SendImageMessageAsync(jid, imageBytes, caption, messageId));

        public Task SendAudioAsync(string jid, OutgoingAudio audio, string messageId) =>
            _socket.Current.SendAudioMessageAsync(
                jid,
                audio.Bytes,
                audio.MimeType,
                audio.DurationSeconds,
                audio.IsVoiceMessage,
                messageId,
                audio.ViewOnce);

        public Task SendDocumentAsync(string jid, OutgoingDocument document, string messageId) =>
            _socket.Current.SendDocumentMessageAsync(
                jid,
                document.Bytes,
                document.MimeType,
                document.FileName,
                document.Caption,
                messageId);

        public Task PersistLiveAsync(string chatJid, ChatMessage message) =>
            _liveMessages.PersistLiveAsync(chatJid, message);

        public void QueueForPersist(string chatJid, ChatMessage message)
        {
            if (message != null && !string.IsNullOrWhiteSpace(chatJid))
            {
                _catalogPersistence.OfflineReplayFlush.Enqueue(chatJid, new[] { message }, DateTime.UtcNow, true);
            }

            _catalogPersistence.SchedulePersist();
        }

        public async Task<OutgoingSendAttempt> TrySendTextOnceAsync(OutgoingTextAttempt request)
        {
            IWhatsAppSocket socket = null;
            try
            {
                // EnsureConnected must live in the same try as the write: a reconnect timeout
                // is a transport failure (StatusFailed), not an uncaught throw that leaves
                // the bubble pending (1.8.3 SendTextMessageAsync catch behaviour).
                await _ensure().EnsureConnectedAsync((int)request.ConnectTimeout.TotalMilliseconds);
                socket = _socket.Current;
                if (socket == null || !socket.IsConnected || !socket.IsHandshakeComplete)
                {
                    return new OutgoingSendAttempt
                    {
                        Outcome = OutgoingSendAttemptOutcome.SocketNotReady,
                        Error = new InvalidOperationException("WhatsApp socket is not ready"),
                        TransportToken = socket
                    };
                }

                Task<string> sendTask = socket.SendTextMessageAsync(
                    request.ChatJid,
                    request.Text,
                    request.MessageId,
                    request.Mentions,
                    request.MentionAll,
                    request.Quote,
                    request.MarkAsForwarded,
                    request.ForwardingScore);
                Task completed = await Task.WhenAny(sendTask, Task.Delay(request.WriteTimeout));
                if (completed != sendTask)
                {
                    throw new TimeoutException("Timed out writing the message to the WhatsApp transport");
                }

                await sendTask;
                return new OutgoingSendAttempt
                {
                    Outcome = OutgoingSendAttemptOutcome.Accepted,
                    TransportToken = socket
                };
            }
            catch (Exception ex)
            {
                _diagnostics.RecordException(
                    "send",
                    "text-transport-attempt-failed",
                    ex,
                    "messageId=" + request.MessageId + "; attempt=" + request.Attempt);

                bool socketUsable = socket != null && socket.IsConnected && socket.IsHandshakeComplete;
                return new OutgoingSendAttempt
                {
                    Outcome = OutgoingFailureClassification.IsTransportFailure(ex, socketUsable)
                        ? OutgoingSendAttemptOutcome.TransportFailure
                        : OutgoingSendAttemptOutcome.MessageRefused,
                    Error = ex,
                    TransportToken = socket
                };
            }
        }

        public void InvalidateTransport(OutgoingSendAttempt attempt, string reason) =>
            _connectionSession.InvalidateSocket.Run(attempt?.TransportToken as IWhatsAppSocket, reason);

        public void RecordSendAttempt(string messageId)
        {
            _counters.RecordAttempt();
            _diagnostics.Write(
                "send",
                "text-attempt",
                "messageId=" + messageId + "; connected=" + IsConnected);
        }

        public void RecordSendSuccess(string messageId)
        {
            _counters.RecordSuccess();
            _diagnostics.Write("send", "text-accepted", "messageId=" + messageId);
        }

        public void RecordSendFailure(string messageId, Exception error)
        {
            _counters.RecordFailure();
            _diagnostics.RecordException(
                "send",
                "text-failed",
                error,
                "messageId=" + messageId + "; connected=" + IsConnected);
            Debug.WriteLine($"[WhatsAppService] Message {messageId} failed before/while leaving client: {error?.Message}");
        }

        public void RecordSendParked(string messageId, Exception error)
        {
            _diagnostics.Write(
                "send",
                "text-parked",
                "messageId=" + messageId +
                "; connected=" + IsConnected +
                "; error=" + (error != null ? error.Message : string.Empty));
            Debug.WriteLine(
                "[OutgoingMessageOwner] Message " + messageId +
                " parked pending reconnect: " + (error != null ? error.Message : string.Empty));
        }

        public void ReportError(Exception error) => _events.RaiseError(error);
    }
}
