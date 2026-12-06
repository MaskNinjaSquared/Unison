// =============================================================================
// PrivacyTokenNotification
//
// Parses a type=privacy_token <notification> into ChatUpdate rows for the host
// keystore. Baileys/whatsmeow store under sender_lid ?? from — never under the
// token child's jid (that attr, when present, is often our own device).
// =============================================================================
using System.Collections.Generic;
using Unison.Baileys.Protocol;
using Unison.Socket.Models;
using Unison.Socket.WABinary;

namespace Unison.Socket.Notifications
{
    public static class PrivacyTokenNotification
    {
        /// <summary>
        /// Returns one ChatUpdate per trusted_contact token, keyed by the contact
        /// JID (LID preferred). Empty when the stanza is malformed or has no bytes.
        /// </summary>
        public static IReadOnlyList<ChatUpdate> Read(BinaryNode notification)
        {
            var updates = new List<ChatUpdate>();
            if (notification == null)
            {
                return updates;
            }

            BinaryNode tokensNode = notification.GetChild("tokens");
            if (tokensNode == null)
            {
                // Some wires put <tokens> as the sole child already selected by the dispatcher.
                if (string.Equals(notification.Tag, "tokens", System.StringComparison.Ordinal))
                {
                    tokensNode = notification;
                }
                else
                {
                    return updates;
                }
            }

            string from = JidUtils.NormalizedUser(notification.GetAttribute("from"));
            string senderLid = JidUtils.NormalizedUser(notification.GetAttribute("sender_lid"));
            string preferred = !string.IsNullOrEmpty(senderLid) ? senderLid : from;
            if (string.IsNullOrEmpty(preferred))
            {
                return updates;
            }

            foreach (BinaryNode token in tokensNode.GetChildren("token"))
            {
                if (token == null)
                {
                    continue;
                }

                string type = token.GetAttribute("type");
                if (!string.IsNullOrEmpty(type) &&
                    !string.Equals(type, "trusted_contact", System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                byte[] bytes = token.GetContentBytes();
                if (bytes == null || bytes.Length == 0)
                {
                    continue;
                }

                long timestamp = ParseLong(token.GetAttribute("t"));
                if (timestamp <= 0)
                {
                    timestamp = ParseLong(notification.GetAttribute("t"));
                }

                if (timestamp <= 0)
                {
                    continue;
                }

                long senderTs = ParseLong(token.GetAttribute("sender_t"));
                updates.Add(new ChatUpdate(preferred)
                {
                    TcToken = bytes,
                    TcTokenTimestamp = timestamp,
                    TcTokenSenderTimestamp = senderTs > 0 ? (long?)senderTs : null
                });

                // Mirror SocketClient: also store under PN when LID was preferred.
                if (!string.IsNullOrEmpty(from) &&
                    !string.Equals(from, preferred, System.StringComparison.OrdinalIgnoreCase))
                {
                    updates.Add(new ChatUpdate(from)
                    {
                        TcToken = bytes,
                        TcTokenTimestamp = timestamp,
                        TcTokenSenderTimestamp = senderTs > 0 ? (long?)senderTs : null
                    });
                }
            }

            return updates;
        }

        /// <summary>
        /// Baileys <c>storeTcTokensFromIqResult</c>: IQ set/get responses (and some
        /// notifications) key storage by <paramref name="fallbackJid"/>, never by the
        /// token child's jid attr (often our own device).
        /// </summary>
        public static IReadOnlyList<ChatUpdate> ReadFromTokensResult(
            BinaryNode result,
            string fallbackJid)
        {
            var updates = new List<ChatUpdate>();
            string preferred = JidUtils.NormalizedUser(fallbackJid);
            if (result == null || string.IsNullOrEmpty(preferred))
            {
                return updates;
            }

            BinaryNode tokensNode = result.GetChild("tokens");
            if (tokensNode == null &&
                string.Equals(result.Tag, "tokens", System.StringComparison.Ordinal))
            {
                tokensNode = result;
            }

            if (tokensNode == null)
            {
                return updates;
            }

            foreach (BinaryNode token in tokensNode.GetChildren("token"))
            {
                if (token == null)
                {
                    continue;
                }

                string type = token.GetAttribute("type");
                if (!string.IsNullOrEmpty(type) &&
                    !string.Equals(type, "trusted_contact", System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                byte[] bytes = token.GetContentBytes();
                if (bytes == null || bytes.Length == 0)
                {
                    continue;
                }

                long timestamp = ParseLong(token.GetAttribute("t"));
                if (timestamp <= 0)
                {
                    timestamp = ParseLong(result.GetAttribute("t"));
                }

                if (timestamp <= 0)
                {
                    continue;
                }

                long senderTs = ParseLong(token.GetAttribute("sender_t"));
                updates.Add(new ChatUpdate(preferred)
                {
                    TcToken = bytes,
                    TcTokenTimestamp = timestamp,
                    TcTokenSenderTimestamp = senderTs > 0 ? (long?)senderTs : null
                });
            }

            return updates;
        }

        private static long ParseLong(string value)
        {
            long parsed;
            return long.TryParse(value, out parsed) ? parsed : 0;
        }
    }
}
