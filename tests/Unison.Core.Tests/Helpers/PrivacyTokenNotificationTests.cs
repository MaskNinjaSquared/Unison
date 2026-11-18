using System.Collections.Generic;
using Unison.Baileys.Protocol;
using Unison.Socket.Models;
using Unison.Socket.Notifications;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class PrivacyTokenNotificationTests
    {
        [Fact]
        public void Read_uses_sender_lid_not_token_jid()
        {
            var token = new BinaryNode(
                "token",
                new Dictionary<string, string>
                {
                    { "type", "trusted_contact" },
                    { "t", "1700000000" },
                    { "jid", "me:4@lid" }
                },
                new byte[] { 0xAA, 0xBB });

            var tokens = new BinaryNode("tokens", null, new List<BinaryNode> { token });
            var notification = new BinaryNode(
                "notification",
                new Dictionary<string, string>
                {
                    { "type", "privacy_token" },
                    { "from", "554599352975@s.whatsapp.net" },
                    { "sender_lid", "103264016146665@lid" },
                    { "t", "1700000000" }
                },
                new List<BinaryNode> { tokens });

            IReadOnlyList<ChatUpdate> updates = PrivacyTokenNotification.Read(notification);

            Assert.Equal(2, updates.Count);
            Assert.Equal("103264016146665@lid", updates[0].Id);
            Assert.Equal(new byte[] { 0xAA, 0xBB }, updates[0].TcToken);
            Assert.Equal(1700000000L, updates[0].TcTokenTimestamp);
            Assert.Equal("554599352975@s.whatsapp.net", updates[1].Id);
        }

        [Fact]
        public void Read_skips_when_jid_attrs_missing_on_token_but_from_present()
        {
            // Live privacy_token notifications omit jid on <token>; old Unison code skipped them.
            var token = new BinaryNode(
                "token",
                new Dictionary<string, string>
                {
                    { "type", "trusted_contact" },
                    { "t", "1700000001" }
                },
                new byte[] { 1, 2, 3 });

            var tokens = new BinaryNode("tokens", null, new List<BinaryNode> { token });
            var notification = new BinaryNode(
                "notification",
                new Dictionary<string, string>
                {
                    { "type", "privacy_token" },
                    { "from", "15551234567@s.whatsapp.net" }
                },
                new List<BinaryNode> { tokens });

            IReadOnlyList<ChatUpdate> updates = PrivacyTokenNotification.Read(notification);

            Assert.Single(updates);
            Assert.Equal("15551234567@s.whatsapp.net", updates[0].Id);
            Assert.Equal(3, updates[0].TcToken.Length);
        }

        [Fact]
        public void Read_ignores_non_trusted_contact_type()
        {
            var token = new BinaryNode(
                "token",
                new Dictionary<string, string>
                {
                    { "type", "other" },
                    { "t", "1700000000" }
                },
                new byte[] { 9 });

            var tokens = new BinaryNode("tokens", null, new List<BinaryNode> { token });
            var notification = new BinaryNode(
                "notification",
                new Dictionary<string, string>
                {
                    { "from", "15551234567@s.whatsapp.net" }
                },
                new List<BinaryNode> { tokens });

            Assert.Empty(PrivacyTokenNotification.Read(notification));
        }
    }
}
