// =============================================================================
// OutgoingReceiptHost
//
// IOutgoingReceiptHost for MessageFacade: self-link check, the group recipient
// count cache, and the group metadata query on the live socket.
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Core.State;
using Unison.Uwp.Client;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.Services.WhatsApp
{
    internal sealed class OutgoingReceiptHost : IOutgoingReceiptHost
    {
        private readonly JidAliasTable _aliases;
        private readonly ConnectionSlot<IWhatsAppSocket> _socketSlot;
        private readonly GroupRecipientCountCache _groupRecipientCounts = new GroupRecipientCountCache();

        public OutgoingReceiptHost(JidAliasTable aliases, ConnectionSlot<IWhatsAppSocket> socketSlot)
        {
            _aliases = aliases ?? throw new ArgumentNullException(nameof(aliases));
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
        }

        public bool IsSelfLinked(string jid) => _aliases.IsSelfLinked(jid);

        public bool TryGetFreshGroupRecipientCount(string groupJid, out int recipientCount)
        {
            string canonical = _aliases.GetCanonicalJid(groupJid);
            if (string.IsNullOrWhiteSpace(canonical))
            {
                recipientCount = 0;
                return false;
            }

            return _groupRecipientCounts.TryGetFresh(canonical, DateTime.UtcNow, out recipientCount);
        }

        public void RememberGroupRecipientCount(string groupJid, int recipientCount)
        {
            string canonical = _aliases.GetCanonicalJid(groupJid);
            if (string.IsNullOrWhiteSpace(canonical) || recipientCount <= 0)
            {
                return;
            }

            _groupRecipientCounts.Store(canonical, recipientCount, DateTime.UtcNow);
        }

        public async Task<BinaryNode> QueryGroupMetadataAsync(string groupJid)
        {
            string canonical = _aliases.GetCanonicalJid(groupJid);
            IWhatsAppSocket socket = _socketSlot.Current;
            if (string.IsNullOrWhiteSpace(canonical) || socket == null)
            {
                return null;
            }

            try
            {
                return await socket.QueryGroupMetadataAsync(canonical).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    "[OutgoingReceiptHost] Group metadata query failed for " +
                    canonical + ": " + ex.Message);
                return null;
            }
        }
    }
}
