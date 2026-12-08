// =============================================================================
// IssueTrustedContactTokenUseCase
//
// Asks the server to issue a trusted-contact privacy token for one or more
// peers (Baileys issuePrivacyTokens / whatsmeow issuePrivacyToken).
//
// The IQ result often carries <tokens><token>…</token></tokens> bytes that the
// host must persist under the peer JID and echo on later 1:1 messages / call
// offers. Without that store, placeCall goes out with privacy=0 and the
// peer/server rejects within ~1–2s.
//
// Ports: rc14 issuePrivacyTokens in src/Socket/messages-send.ts
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.Models;
using Unison.Socket.Notifications;
using Unison.Socket.Session;
using Unison.Socket.WABinary;

namespace Unison.Socket.UseCases.Chats
{
    public sealed class IssueTrustedContactTokenUseCase
    {
        private readonly ConnectionHandler _connection;

        public IssueTrustedContactTokenUseCase(ConnectionHandler connection)
        {
            if (connection == null)
            {
                throw new ArgumentNullException(nameof(connection));
            }

            _connection = connection;
        }

        /// <summary>
        /// Issues trusted-contact tokens for <paramref name="jids"/> and returns
        /// the raw IQ result (may be an empty result node).
        /// </summary>
        public Task<BinaryNode> ExecuteAsync(
            IEnumerable<string> jids,
            long? timestampUnixSeconds = null,
            TimeSpan? timeout = null)
        {
            BinaryNode iq = BuildQuery(jids, timestampUnixSeconds);
            if (iq == null)
            {
                return Task.FromResult<BinaryNode>(null);
            }

            return _connection.QueryAsync(iq, timeout);
        }

        /// <summary>
        /// Builds the privacy xmlns=set IQ. Null when no usable JIDs remain.
        /// </summary>
        public static BinaryNode BuildQuery(IEnumerable<string> jids, long? timestampUnixSeconds = null)
        {
            if (jids == null)
            {
                return null;
            }

            long t = timestampUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var tokenNodes = new List<BinaryNode>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string raw in jids)
            {
                string jid = JidUtils.NormalizedUser(raw);
                if (string.IsNullOrEmpty(jid) ||
                    (!JidUtils.IsAnyPn(jid) && !JidUtils.IsAnyLid(jid)) ||
                    !seen.Add(jid))
                {
                    continue;
                }

                tokenNodes.Add(new BinaryNode(
                    "token",
                    new Dictionary<string, string>
                    {
                        { "jid", jid },
                        { "t", t.ToString() },
                        { "type", "trusted_contact" }
                    }));
            }

            if (tokenNodes.Count == 0)
            {
                return null;
            }

            return new BinaryNode(
                "iq",
                new Dictionary<string, string>
                {
                    { "to", WA.S_WHATSAPP_NET },
                    { "type", "set" },
                    { "xmlns", "privacy" }
                },
                new List<BinaryNode>
                {
                    new BinaryNode("tokens", null, tokenNodes)
                });
        }

        /// <summary>
        /// Parses token bytes out of an IQ result (or notification-shaped node),
        /// keyed by <paramref name="fallbackJid"/> — never by token@jid.
        /// </summary>
        public static IReadOnlyList<ChatUpdate> ParseResult(BinaryNode result, string fallbackJid)
        {
            return PrivacyTokenNotification.ReadFromTokensResult(result, fallbackJid);
        }
    }
}
