// =============================================================================
// OutgoingTextSend
//
// Sending a text, start to finish: the bubble goes on screen and into the
// outbox before the transport is touched, then one bounded reconnect-and-retry
// with the same id. A refused message settles failed; a socket/transport miss
// stays pending for the reconnect drain. A send never throws for a transport
// problem. The I/O boundary returns ChatMessageDto; the timeline still holds
// Core ChatMessage until a later Phase E cut.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Crypto;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Io.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class OutgoingTextSend
    {
        private readonly IOutgoingMessageHost _host;
        private readonly IJidResolver _jids;
        private readonly Action<string> _notifyChatChanged;
        private readonly Action<string, ChatMessage> _acceptOutgoing;
        private readonly Func<string, ChatMessage, ChatPreviewKind, Task> _showLocalPreview;
        private readonly Func<string> _newMessageId;
        private readonly Func<DateTime> _utcNow;
        private readonly Func<TimeSpan, Task> _delay;

        public OutgoingTextSend(
            IOutgoingMessageHost host,
            IJidResolver jids,
            Action<string> notifyChatChanged,
            Action<string, ChatMessage> acceptOutgoing,
            Func<string, ChatMessage, ChatPreviewKind, Task> showLocalPreview,
            Func<string> newMessageId = null,
            Func<DateTime> utcNow = null,
            Func<TimeSpan, Task> delay = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _jids = jids ?? throw new ArgumentNullException(nameof(jids));
            _notifyChatChanged = notifyChatChanged
                ?? throw new ArgumentNullException(nameof(notifyChatChanged));
            _acceptOutgoing = acceptOutgoing
                ?? throw new ArgumentNullException(nameof(acceptOutgoing));
            _showLocalPreview = showLocalPreview
                ?? throw new ArgumentNullException(nameof(showLocalPreview));
            _newMessageId = newMessageId ?? NewRandomMessageId;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _delay = delay ?? Task.Delay;
        }

        // No ConfigureAwait(false) anywhere below: the host mutates the in-memory timeline,
        // which is only safe from the thread the caller (the UI) started on.
        public async Task<ChatMessageDto> SendAsync(SendTextRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            string jid = request.ChatJid;
            string text = request.Text;
            if (string.IsNullOrWhiteSpace(jid))
            {
                throw new ArgumentException("A destination JID is required", nameof(request));
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException("Message text is empty", nameof(request));
            }

            OutgoingQuote quote = SendTextRequestMapper.ToCoreQuote(request.Quote);
            string chatJid = _jids.GetCanonicalJid(JidHelper.Normalize(jid));
            string messageId = _newMessageId();
            _host.RecordSendAttempt(messageId);

            ChatMessage bubble = OutgoingChatMessage.Text(
                new OutgoingMessageStamp
                {
                    Id = messageId,
                    ChatJid = chatJid,
                    ParticipantJid = _jids.Self?.Id,
                    TimestampUtc = _utcNow(),
                    Status = ChatMessage.StatusPending
                },
                text,
                request.Mentions,
                request.MentionAll,
                quote);
            if (request.MarkAsForwarded)
            {
                bubble.IsForwarded = true;
            }

            _acceptOutgoing(chatJid, bubble);
            await _showLocalPreview(chatJid, bubble, ChatPreviewKind.Text);
            _notifyChatChanged(chatJid);
            await _host.PersistLiveAsync(chatJid, bubble);

            await SettleAfterTransportAsync(
                chatJid,
                bubble,
                await SendWithRetryAsync(
                    chatJid,
                    request.Text,
                    request.Mentions,
                    request.MentionAll,
                    quote,
                    request.MarkAsForwarded,
                    request.ForwardingScore,
                    messageId));
            return ChatMessageDtoMapper.FromBubble(bubble);
        }

        /// <summary>
        /// Re-attempts a bubble that stayed pending after a soft transport miss.
        /// Does not mint a new id or re-accept the timeline row.
        /// </summary>
        public async Task<ChatMessageDto> RetryPendingAsync(string chatJid, ChatMessage bubble)
        {
            if (bubble == null)
            {
                throw new ArgumentNullException(nameof(bubble));
            }

            if (string.IsNullOrWhiteSpace(chatJid))
            {
                throw new ArgumentException("A destination JID is required", nameof(chatJid));
            }

            if (string.IsNullOrWhiteSpace(bubble.Id))
            {
                throw new ArgumentException("Pending bubble needs an id", nameof(bubble));
            }

            string text = bubble.Content;
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException("Pending bubble has no text", nameof(bubble));
            }

            string canonical = _jids.GetCanonicalJid(JidHelper.Normalize(chatJid));
            OutgoingQuote quote = null;
            if (!string.IsNullOrWhiteSpace(bubble.QuotedMessageId) ||
                !string.IsNullOrWhiteSpace(bubble.QuotedText))
            {
                quote = new OutgoingQuote
                {
                    MessageId = bubble.QuotedMessageId,
                    ParticipantJid = bubble.QuotedParticipantJid,
                    Text = bubble.QuotedText
                };
            }

            await SettleAfterTransportAsync(
                canonical,
                bubble,
                await SendWithRetryAsync(
                    canonical,
                    text,
                    bubble.MentionedJids,
                    mentionAll: false,
                    quote,
                    markAsForwarded: bubble.IsForwarded,
                    forwardingScore: 0,
                    bubble.Id));
            return ChatMessageDtoMapper.FromBubble(bubble);
        }

        private async Task SettleAfterTransportAsync(
            string chatJid,
            ChatMessage bubble,
            SendRetryResult result)
        {
            if (result.Failure == null)
            {
                if (OutgoingSendSettlement.ShouldPromoteAfterTransportAccept(bubble.Status))
                {
                    bubble.Status = SelfChatStatusPolicy.Resolve(
                        ChatMessage.StatusSent,
                        _jids.IsSelfLinked(chatJid));
                }

                _host.RecordSendSuccess(bubble.Id);
            }
            else if (OutgoingSendSettlement.ShouldMarkFailed(result.LastOutcome))
            {
                bubble.Status = ChatMessage.StatusFailed;
                _host.RecordSendFailure(bubble.Id, result.Failure);
                _host.ReportError(result.Failure);
            }
            else
            {
                bubble.Status = ChatMessage.StatusPending;
                _host.RecordSendParked(bubble.Id, result.Failure);
            }

            await _host.PersistLiveAsync(chatJid, bubble);
            _host.QueueForPersist(chatJid, bubble);
            _notifyChatChanged(chatJid);
        }

        /// <summary>Null failure when the server took the message.</summary>
        private async Task<SendRetryResult> SendWithRetryAsync(
            string chatJid,
            string text,
            IList<string> mentions,
            bool mentionAll,
            OutgoingQuote quote,
            bool markAsForwarded,
            uint forwardingScore,
            string messageId)
        {
            Exception lastError = null;
            OutgoingSendAttemptOutcome lastOutcome = OutgoingSendAttemptOutcome.SocketNotReady;
            for (int attempt = 1; attempt <= OutgoingTextSendRetry.MaxAttempts; attempt++)
            {
                OutgoingSendAttempt result = await _host.TrySendTextOnceAsync(new OutgoingTextAttempt
                {
                    ChatJid = chatJid,
                    Text = text,
                    Mentions = mentions,
                    MentionAll = mentionAll,
                    Quote = quote,
                    MarkAsForwarded = markAsForwarded,
                    ForwardingScore = forwardingScore,
                    MessageId = messageId,
                    Attempt = attempt,
                    ConnectTimeout = OutgoingTextSendRetry.ConnectTimeout(attempt),
                    WriteTimeout = OutgoingTextSendRetry.WriteTimeout
                });

                if (result.Outcome == OutgoingSendAttemptOutcome.Accepted)
                {
                    return SendRetryResult.Accepted();
                }

                lastOutcome = result.Outcome;
                lastError = result.Error ?? lastError;
                OutgoingTextSendStep step = OutgoingTextSendRetry.After(attempt, result.Outcome);
                if (step.InvalidateSocket)
                {
                    _host.InvalidateTransport(result, "send-attempt-" + attempt);
                }

                if (!step.Retry)
                {
                    break;
                }

                await _delay(step.RetryDelay);
            }

            return SendRetryResult.Failed(
                lastError ?? new InvalidOperationException("Unable to send the message"),
                lastOutcome);
        }

        private sealed class SendRetryResult
        {
            public Exception Failure { get; private set; }

            public OutgoingSendAttemptOutcome LastOutcome { get; private set; }

            public static SendRetryResult Accepted() => new SendRetryResult();

            public static SendRetryResult Failed(Exception failure, OutgoingSendAttemptOutcome lastOutcome)
            {
                return new SendRetryResult
                {
                    Failure = failure,
                    LastOutcome = lastOutcome
                };
            }
        }

        private static string NewRandomMessageId()
        {
            return OutgoingMessageId.FromRandomBytes(CryptoUtils.RandomBytes(OutgoingMessageId.RandomByteCount));
        }
    }
}
