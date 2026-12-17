// =============================================================================
// IChatAccountSocket
//
// Account-wide chat state on the live socket: pin, favourites, delete, read.
// =============================================================================
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Socket.AppState;
using Unison.Socket.UseCases.Messages;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IChatAccountSocket : IWireSocket
    {
        /// <summary>Pins or unpins a conversation for the whole account.</summary>
        Task SetChatPinnedAsync(string jid, bool pinned);

        /// <summary>Replaces the account Favourites list (complete JID set).</summary>
        Task SetFavoritesListAsync(IEnumerable<string> jids, bool add);

        /// <summary>
        /// Deletes a conversation for the whole account. The range names the tail it covers.
        /// </summary>
        Task DeleteChatAsync(string jid, IEnumerable<RangeMessage> lastMessages);

        /// <summary>Clears the conversation's unread state across the account's devices.</summary>
        Task MarkChatReadAsync(string jid, IEnumerable<RangeMessage> lastMessages);

        /// <summary>Tells the senders of those messages that they were read.</summary>
        Task MarkMessagesReadAsync(IEnumerable<ReceiptTarget> targets);
    }
}
