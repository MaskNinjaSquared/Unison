// =============================================================================
// ChatListDeepLinkWait
//
// Waits for a JID to appear without a Task.Delay poll loop: one CollectionChanged
// subscription + a single timeout Task.Delay. Callers pass the chat catalogue
// (IChatStateStore.Chats), never VisibleChats — while the list is held behind its
// spinner VisibleChats does not move, so a toast chat that lands in the catalogue
// would never be seen.
// =============================================================================
using System;
using System.Collections.Specialized;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Helpers
{
    public static class ChatListDeepLinkWait
    {
        /// <summary>First wait: after this the list hold is released so the spinner cannot stick.</summary>
        public static readonly TimeSpan HoldTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Second wait (list already free): a first-sync on Mobile can take this long.</summary>
        public static readonly TimeSpan LateTimeout = TimeSpan.FromSeconds(60);

        public static async Task<ChatItem> WaitForChatAsync(
            Func<string, ChatItem> findByJid,
            INotifyCollectionChanged catalogue,
            string jid,
            TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(jid) || findByJid == null)
            {
                return null;
            }

            ChatItem hit = findByJid(jid);
            if (hit != null || catalogue == null || timeout <= TimeSpan.Zero)
            {
                return hit;
            }

            var tcs = new TaskCompletionSource<ChatItem>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            NotifyCollectionChangedEventHandler onChanged = (s, e) =>
            {
                ChatItem found = findByJid(jid);
                if (found != null)
                {
                    tcs.TrySetResult(found);
                }
            };

            catalogue.CollectionChanged += onChanged;
            try
            {
                hit = findByJid(jid);
                if (hit != null)
                {
                    return hit;
                }

                Task winner = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(true);
                if (winner == tcs.Task)
                {
                    return await tcs.Task.ConfigureAwait(true);
                }

                return findByJid(jid);
            }
            finally
            {
                catalogue.CollectionChanged -= onChanged;
            }
        }
    }
}
