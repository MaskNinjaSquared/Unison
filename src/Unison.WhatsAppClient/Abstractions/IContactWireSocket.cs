// =============================================================================
// IContactWireSocket
//
// Contact-level writes on the live socket: block list and the socket's own
// PN/LID alias table (the Signal layer resolves sessions through it).
// =============================================================================
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IContactWireSocket : IWireSocket
    {
        /// <summary>Baileys <c>updateBlockStatus</c> — block or unblock a direct JID.</summary>
        Task UpdateBlockStatusAsync(string jid, bool block);

        void RegisterJidAlias(string jidA, string jidB, string source, bool writeLog = true);

        void RegisterJidAliases(IDictionary<string, string> aliases, string source);
    }
}
