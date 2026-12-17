// =============================================================================
// StatusContactCatalog
//
// People a Status can be shared with: same list as New chat (no self, groups,
// channels or communities). Shared by the text composer's audience and the
// photo Status quick-publish from the Status list.
// =============================================================================
using System;
using System.Collections.Generic;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;
using Unison.Core.State;

namespace Unison.Core.Helpers.Chats
{
    public static class StatusContactCatalog
    {
        public static IReadOnlyList<ChatItem> Build(
            IChatStateStore chatState,
            IContactService contacts,
            IJidResolver jids,
            IStringResources strings)
        {
            if (chatState == null)
            {
                return Array.Empty<ChatItem>();
            }

            return NewConversationCatalog.Build(
                chatState.Chats,
                jid => (contacts != null && contacts.IsSelf(jid)) || (jids != null && jids.IsSelfLinked(jid)),
                c => c.GetNameResolved(strings) ?? c.Name ?? c.JID ?? string.Empty,
                null,
                contacts?.PhoneContactNamesByJid);
        }

        /// <summary>Every contact JID (trimmed, non-empty), in catalog order.</summary>
        public static List<string> AllJids(
            IChatStateStore chatState,
            IContactService contacts,
            IJidResolver jids,
            IStringResources strings)
        {
            var result = new List<string>();
            foreach (ChatItem contact in Build(chatState, contacts, jids, strings))
            {
                string jid = contact?.JID?.Trim();
                if (!string.IsNullOrEmpty(jid))
                {
                    result.Add(jid);
                }
            }

            return result;
        }
    }
}
