// =============================================================================
// MessageEditEligibility
//
// WhatsApp edit rules: only your own messages, only within 15 minutes of
// sending. Unison sends text edits only; media captions are not offered until
// the caption edit payload is confirmed against an official client.
// =============================================================================
using System;
using Unison.Core.Models;

namespace Unison.Core.Helpers
{
    /// <summary>Pure eligibility for editing a sent message. Clock is passed in so the rules stay testable.</summary>
    public static class MessageEditEligibility
    {
        public static readonly TimeSpan EditWindow = TimeSpan.FromMinutes(15);

        private const string StatusBroadcastJid = "status@broadcast";

        public static bool CanEdit(ChatMessage message, DateTime utcNow)
        {
            if (message == null ||
                string.IsNullOrWhiteSpace(message.Id) ||
                !message.IsFromMe ||
                message.IsRevoked ||
                message.Kind != ChatMessageKind.Text ||
                string.IsNullOrEmpty(message.Content))
            {
                return false;
            }

            // The server has to hold the original before an edit can name it.
            if (string.Equals(message.Status, ChatMessage.StatusPending, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(message.Status, ChatMessage.StatusFailed, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.Equals(message.RemoteJid, StatusBroadcastJid, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return IsWithinEditWindow(message.Timestamp, utcNow);
        }

        public static bool IsWithinEditWindow(DateTime messageTimestamp, DateTime utcNow)
        {
            if (messageTimestamp == DateTime.MinValue)
            {
                return false;
            }

            DateTime sent = ChatMessageOrder.ToComparableUtc(messageTimestamp);
            DateTime now = ChatMessageOrder.ToComparableUtc(utcNow);
            if (sent > now)
            {
                return (sent - now) <= EditWindow;
            }

            return (now - sent) <= EditWindow;
        }
    }
}
