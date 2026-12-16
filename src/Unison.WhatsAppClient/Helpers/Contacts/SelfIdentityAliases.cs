// =============================================================================
// SelfIdentityAliases
//
// Files our own phone address <-> LID pair in the alias table and on the live
// socket, read off the auth slot.
// =============================================================================
using System;
using System.Diagnostics;
using Unison.Baileys.Client;
using Unison.Core.Helpers;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class SelfIdentityAliases
    {
        private readonly ConnectionSlot<AuthState> _auth;
        private readonly ConnectionSlot<IWhatsAppSocket> _socket;
        private readonly JidAliasTable _aliases;

        public SelfIdentityAliases(
            ConnectionSlot<AuthState> auth,
            ConnectionSlot<IWhatsAppSocket> socket,
            JidAliasTable aliases)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _aliases = aliases ?? throw new ArgumentNullException(nameof(aliases));
        }

        private bool TryGetPair(out string id, out string lid)
        {
            id = null;
            lid = null;
            UserInfo me = _auth.Current?.Me;
            return me != null && SelfIdentityAliasPair.TryCreate(me.Id, me.Lid, JidHelper.Normalize, out id, out lid);
        }

        /// <summary>Writes the pair both ways into the alias table. False before login or without a LID.</summary>
        public bool FileInTable()
        {
            string id;
            string lid;
            if (!TryGetPair(out id, out lid))
            {
                return false;
            }

            _aliases[id] = lid;
            _aliases[lid] = id;
            return true;
        }

        /// <summary>Tells the live socket about the pair, if there is a socket and a pair.</summary>
        public void RegisterOnSocket(string source)
        {
            string id;
            string lid;
            if (TryGetPair(out id, out lid))
            {
                _socket.Current?.RegisterJidAlias(id, lid, source);
            }
        }

        /// <summary>Table and socket together.</summary>
        public void File(string source)
        {
            string id;
            string lid;
            if (!TryGetPair(out id, out lid))
            {
                return;
            }

            _aliases[id] = lid;
            _aliases[lid] = id;
            _socket.Current?.RegisterJidAlias(id, lid, source);
            Debug.WriteLine("[WhatsAppService] Self identity alias: " + id + " <-> " + lid + " (" + source + ")");
        }
    }
}
