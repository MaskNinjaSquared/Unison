using System.Collections.Generic;
using Unison.Baileys.Protocol;
using Unison.Socket.Models;
using Unison.Socket.Notifications;
using Unison.Socket.UseCases.Chats;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class IssueTrustedContactTokenUseCaseTests
    {
        [Fact]
        public void BuildQuery_sets_privacy_tokens_iq()
        {
            BinaryNode iq = IssueTrustedContactTokenUseCase.BuildQuery(
                new[] { "103264016146665@lid" },
                timestampUnixSeconds: 1700000000);

            Assert.NotNull(iq);
            Assert.Equal("iq", iq.Tag);
            Assert.Equal("set", iq.GetAttribute("type"));
            Assert.Equal("privacy", iq.GetAttribute("xmlns"));

            BinaryNode tokens = iq.GetChild("tokens");
            Assert.NotNull(tokens);
            BinaryNode token = tokens.GetChild("token");
            Assert.NotNull(token);
            Assert.Equal("103264016146665@lid", token.GetAttribute("jid"));
            Assert.Equal("trusted_contact", token.GetAttribute("type"));
            Assert.Equal("1700000000", token.GetAttribute("t"));
        }

        [Fact]
        public void BuildQuery_returns_null_for_empty_jids()
        {
            Assert.Null(IssueTrustedContactTokenUseCase.BuildQuery(new string[0]));
            Assert.Null(IssueTrustedContactTokenUseCase.BuildQuery(null));
        }

        [Fact]
        public void ParseResult_keys_by_fallback_not_token_jid()
        {
            var token = new BinaryNode(
                "token",
                new Dictionary<string, string>
                {
                    { "type", "trusted_contact" },
                    { "t", "1700000000" },
                    { "jid", "me:4@lid" }
                },
                new byte[] { 0xDE, 0xAD });

            var result = new BinaryNode(
                "iq",
                new Dictionary<string, string> { { "type", "result" } },
                new List<BinaryNode>
                {
                    new BinaryNode("tokens", null, new List<BinaryNode> { token })
                });

            IReadOnlyList<ChatUpdate> updates =
                IssueTrustedContactTokenUseCase.ParseResult(result, "103264016146665@lid");

            Assert.Single(updates);
            Assert.Equal("103264016146665@lid", updates[0].Id);
            Assert.Equal(new byte[] { 0xDE, 0xAD }, updates[0].TcToken);
            Assert.Equal(1700000000L, updates[0].TcTokenTimestamp);
        }

        [Fact]
        public void ReadFromTokensResult_ignores_empty_bytes()
        {
            var token = new BinaryNode(
                "token",
                new Dictionary<string, string>
                {
                    { "type", "trusted_contact" },
                    { "t", "1700000000" }
                });

            var tokens = new BinaryNode("tokens", null, new List<BinaryNode> { token });
            Assert.Empty(PrivacyTokenNotification.ReadFromTokensResult(tokens, "1@lid"));
        }
    }
}
