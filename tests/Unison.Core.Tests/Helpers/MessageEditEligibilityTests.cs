// =============================================================================
// Tests for MessageEditEligibility (own text, 15-minute window).
// =============================================================================
using System;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class MessageEditEligibilityTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Own_sent_text_inside_the_window_can_be_edited()
        {
            Assert.True(MessageEditEligibility.CanEdit(Text(sentAt: Now.AddMinutes(-14)), Now));
        }

        [Fact]
        public void Text_older_than_fifteen_minutes_cannot_be_edited()
        {
            Assert.False(MessageEditEligibility.CanEdit(Text(sentAt: Now.AddMinutes(-16)), Now));
        }

        [Fact]
        public void Received_revoked_media_or_status_messages_cannot_be_edited()
        {
            ChatMessage received = Text();
            received.IsFromMe = false;
            ChatMessage revoked = Text();
            revoked.IsRevoked = true;
            ChatMessage image = Text();
            image.Kind = ChatMessageKind.Image;
            ChatMessage status = Text();
            status.RemoteJid = "status@broadcast";

            Assert.False(MessageEditEligibility.CanEdit(received, Now));
            Assert.False(MessageEditEligibility.CanEdit(revoked, Now));
            Assert.False(MessageEditEligibility.CanEdit(image, Now));
            Assert.False(MessageEditEligibility.CanEdit(status, Now));
            Assert.False(MessageEditEligibility.CanEdit(null, Now));
        }

        [Theory]
        [InlineData(ChatMessage.StatusPending)]
        [InlineData(ChatMessage.StatusFailed)]
        public void Messages_the_server_has_not_accepted_cannot_be_edited(string status)
        {
            ChatMessage mine = Text();
            mine.Status = status;

            Assert.False(MessageEditEligibility.CanEdit(mine, Now));
        }

        private static ChatMessage Text(DateTime? sentAt = null) =>
            new ChatMessage
            {
                Id = "3EB0EDIT",
                IsFromMe = true,
                Kind = ChatMessageKind.Text,
                Content = "hello",
                RemoteJid = "15550001111@s.whatsapp.net",
                Status = ChatMessage.StatusSent,
                Timestamp = sentAt ?? Now.AddMinutes(-1)
            };
    }
}
