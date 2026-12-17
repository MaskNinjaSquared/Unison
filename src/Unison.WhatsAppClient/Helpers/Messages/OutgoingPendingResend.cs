// =============================================================================
// OutgoingPendingResend
//
// After the socket is open again, drain from-me text rows that stayed pending
// (soft park while offline). One drain at a time; oldest first; same message id.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.WhatsAppClient.Io.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class OutgoingPendingResend
    {
        public const int DefaultLimit = 200;

        private readonly ChatStateStore _chatState;
        private readonly IHistoryMessageStore _history;
        private readonly OutgoingTextSend _textSend;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IJidResolver _jids;
        private int _drainRunning;

        public OutgoingPendingResend(
            ChatStateStore chatState,
            IHistoryMessageStore history,
            OutgoingTextSend textSend,
            IJidResolver jids,
            IRuntimeDiagnostics diagnostics = null)
        {
            _chatState = chatState ?? throw new ArgumentNullException(nameof(chatState));
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _textSend = textSend ?? throw new ArgumentNullException(nameof(textSend));
            _jids = jids ?? throw new ArgumentNullException(nameof(jids));
            _diagnostics = diagnostics;
        }

        /// <summary>Fire-and-forget entry used from the open / offline-release path.</summary>
        public void Schedule(string reason)
        {
            _ = DrainAsync(reason);
        }

        public async Task<int> DrainAsync(string reason)
        {
            if (Interlocked.CompareExchange(ref _drainRunning, 1, 0) != 0)
            {
                return 0;
            }

            try
            {
                IReadOnlyList<PendingOutgoingText> pending =
                    await _history.ListPendingOutgoingTextsAsync(DefaultLimit).ConfigureAwait(true);
                if (pending == null || pending.Count == 0)
                {
                    pending = CollectFromMemory();
                }

                if (pending.Count == 0)
                {
                    return 0;
                }

                _diagnostics?.Write(
                    "send",
                    "pending-resend-begin",
                    "count=" + pending.Count + "; reason=" + (reason ?? string.Empty));

                int sent = 0;
                for (int i = 0; i < pending.Count; i++)
                {
                    PendingOutgoingText item = pending[i];
                    if (item == null ||
                        string.IsNullOrWhiteSpace(item.ChatJid) ||
                        string.IsNullOrWhiteSpace(item.MessageId) ||
                        string.IsNullOrWhiteSpace(item.Body))
                    {
                        continue;
                    }

                    try
                    {
                        ChatMessage bubble = FindInMemory(item.ChatJid, item.MessageId)
                            ?? ToBubble(item);
                        if (!string.Equals(bubble.Status, ChatMessage.StatusPending, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(bubble.Status, ChatMessage.StatusFailed, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        bubble.Status = ChatMessage.StatusPending;
                        ChatMessageDto result = await _textSend
                            .RetryPendingAsync(item.ChatJid, bubble)
                            .ConfigureAwait(true);
                        if (result != null &&
                            !string.Equals(result.Status, ChatMessage.StatusPending, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(result.Status, ChatMessage.StatusFailed, StringComparison.OrdinalIgnoreCase))
                        {
                            sent++;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            "[OutgoingPendingResend] id=" + item.MessageId + " failed: " + ex.Message);
                        _diagnostics?.RecordException(
                            "send",
                            "pending-resend-item-failed",
                            ex,
                            "messageId=" + item.MessageId);
                    }
                }

                _diagnostics?.Write(
                    "send",
                    "pending-resend-end",
                    "attempted=" + pending.Count + "; settled=" + sent +
                    "; reason=" + (reason ?? string.Empty));
                return sent;
            }
            finally
            {
                Interlocked.Exchange(ref _drainRunning, 0);
            }
        }

        private IReadOnlyList<PendingOutgoingText> CollectFromMemory()
        {
            var list = new List<PendingOutgoingText>();
            foreach (ChatItem chat in _chatState.Chats)
            {
                if (chat == null || string.IsNullOrEmpty(chat.JID))
                {
                    continue;
                }

                IReadOnlyList<ChatMessage> messages = _chatState.GetMessages(chat.JID);
                for (int i = 0; i < messages.Count; i++)
                {
                    ChatMessage message = messages[i];
                    if (message == null ||
                        !message.IsFromMe ||
                        message.Kind != ChatMessageKind.Text ||
                        !string.Equals(message.Status, ChatMessage.StatusPending, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(message.Content))
                    {
                        continue;
                    }

                    list.Add(new PendingOutgoingText
                    {
                        ChatJid = chat.JID,
                        MessageId = message.Id,
                        Body = message.Content,
                        TimestampUtc = message.Timestamp,
                        IsForwarded = message.IsForwarded
                    });
                }
            }

            list.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
            if (list.Count > DefaultLimit)
            {
                list.RemoveRange(DefaultLimit, list.Count - DefaultLimit);
            }

            return list;
        }

        private ChatMessage FindInMemory(string chatJid, string messageId)
        {
            string canonical = _jids.GetCanonicalJid(JidHelper.Normalize(chatJid));
            IReadOnlyList<ChatMessage> messages = _chatState.GetMessages(canonical);
            if (messages.Count == 0 &&
                !string.Equals(canonical, chatJid, StringComparison.OrdinalIgnoreCase))
            {
                messages = _chatState.GetMessages(chatJid);
            }

            for (int i = 0; i < messages.Count; i++)
            {
                ChatMessage message = messages[i];
                if (message != null &&
                    string.Equals(message.Id, messageId, StringComparison.Ordinal))
                {
                    return message;
                }
            }

            return null;
        }

        private static ChatMessage ToBubble(PendingOutgoingText item)
        {
            var bubble = new ChatMessage
            {
                Id = item.MessageId,
                Content = item.Body,
                Status = ChatMessage.StatusPending,
                IsFromMe = true,
                Kind = ChatMessageKind.Text,
                Timestamp = item.TimestampUtc,
                IsForwarded = item.IsForwarded,
                QuotedMessageId = item.QuotedMessageId,
                QuotedParticipantJid = item.QuotedParticipantJid,
                QuotedText = item.QuotedBody
            };

            if (!string.IsNullOrWhiteSpace(item.MentionedJidsCsv))
            {
                string[] parts = item.MentionedJidsCsv.Split(
                    new[] { ',' },
                    StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0)
                {
                    bubble.MentionedJids = new List<string>(parts);
                }
            }

            return bubble;
        }
    }
}
