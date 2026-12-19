// =============================================================================
// BridgeChatAccountActions
//
// Forwards IChatAccountActions to the live IChatAccountSocket from the bridge.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Socket.AppState;
using Unison.Socket.UseCases.Messages;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Chats
{
    /// <summary>
    /// Internal: constructor takes the UWP bridge provider (<c>internal</c>), so this type
    /// cannot be public without widening that interface.
    /// </summary>
    public sealed class BridgeChatAccountActions : IChatAccountActions
    {
        private readonly Func<IChatAccountSocket> _socket;

        public BridgeChatAccountActions(Func<IChatAccountSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool IsAvailable => _socket() != null;

        public Task SetPinnedAsync(string jid, bool pinned)
        {
            IChatAccountSocket socket = _socket();
            if (socket == null)
            {
                return Task.CompletedTask;
            }

            return socket.SetChatPinnedAsync(jid, pinned);
        }

        public Task SetFavoritesListAsync(IEnumerable<string> jids, bool add)
        {
            IChatAccountSocket socket = _socket();
            if (socket == null)
            {
                // Do not pretend success — ChatFacade.IsAvailable can race a drop between
                // the check and this call; a completed task left Favourites local-only forever.
                throw new InvalidOperationException(
                    "Cannot send favoritesAction: WhatsApp socket is not connected.");
            }

            return socket.SetFavoritesListAsync(jids, add);
        }

        public Task DeleteChatAsync(string jid, IEnumerable<RangeMessage> lastMessages)
        {
            IChatAccountSocket socket = _socket();
            if (socket == null)
            {
                return Task.CompletedTask;
            }

            return socket.DeleteChatAsync(jid, lastMessages);
        }

        public Task MarkChatReadAsync(string jid, IEnumerable<RangeMessage> lastMessages)
        {
            IChatAccountSocket socket = _socket();
            if (socket == null)
            {
                return Task.CompletedTask;
            }

            return socket.MarkChatReadAsync(jid, lastMessages);
        }

        public Task MarkMessagesReadAsync(IEnumerable<ReceiptTarget> targets)
        {
            IChatAccountSocket socket = _socket();
            if (socket == null)
            {
                return Task.CompletedTask;
            }

            return socket.MarkMessagesReadAsync(targets);
        }
    }
}
