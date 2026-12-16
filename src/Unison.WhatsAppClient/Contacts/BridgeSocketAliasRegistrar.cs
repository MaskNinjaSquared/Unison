// =============================================================================
// BridgeSocketAliasRegistrar
//
// Live-session alias registration + self-identity heal after usync. Socket
// pairs go through the bridge; heal stays on ISelfIdentityHealHost (auth).
// =============================================================================
using System;
using System.Collections.Generic;
using Unison.Core.Contracts.WhatsApp;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Contacts
{
    public sealed class BridgeSocketAliasRegistrar : ISocketAliasRegistrar
    {
        private readonly IWhatsAppSocketProvider _sessions;
        private readonly ISelfIdentityHealHost _heal;

        public BridgeSocketAliasRegistrar(
            IWhatsAppSocketProvider sessions,
            ISelfIdentityHealHost heal)
        {
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _heal = heal ?? throw new ArgumentNullException(nameof(heal));
        }

        public void RegisterPair(string jidA, string jidB, string source)
        {
            IWhatsAppSocket socket = _sessions.Socket;
            socket?.RegisterJidAlias(jidA, jidB, source);
        }

        public void RegisterPairs(
            IReadOnlyDictionary<string, string> aliases,
            string source)
        {
            if (aliases == null || aliases.Count == 0)
            {
                return;
            }

            IWhatsAppSocket socket = _sessions.Socket;
            if (socket == null)
            {
                return;
            }

            socket.RegisterJidAliases(aliases as Dictionary<string, string> ?? Copy(aliases), source);
        }

        private static Dictionary<string, string> Copy(IReadOnlyDictionary<string, string> aliases)
        {
            var copy = new Dictionary<string, string>(aliases.Count, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in aliases)
            {
                copy.Add(pair.Key, pair.Value);
            }

            return copy;
        }

        public void HealOwnIdentityAfterUsync(string normalizedPn, string normalizedLid) =>
            _heal.HealOwnIdentityAfterUsync(normalizedPn, normalizedLid);
    }
}
