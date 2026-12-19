// =============================================================================
// ChatDeepLinkResolve
//
// Toast / tile chat=: find the ChatItem in the catalogue while the chat list may
// still be held behind its spinner. Two phases: the first releases the list hold
// on timeout (the spinner must not stick), the second keeps waiting for a chat
// that a first sync has not written yet. Shared by every ChatsView copy and the
// Legacy shell so the open path cannot drift.
// =============================================================================
using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Core.ViewModels;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.UI.Helpers
{
    internal static class ChatDeepLinkResolve
    {
        public static async Task<ChatItem> ResolveAsync(
            ShellViewModel shell,
            Func<string, ChatItem> findByJid,
            string jid)
        {
            INotifyCollectionChanged catalogue = App.Services?.GetService<IChatStateStore>()?.Chats;
            ChatItem chat = await ChatListDeepLinkWait.WaitForChatAsync(
                findByJid,
                catalogue,
                jid,
                ChatListDeepLinkWait.HoldTimeout);
            if (chat != null)
            {
                return chat;
            }

            Write("deep-link-chat-pending", jid, "stage=hold-timeout");
            shell?.ReleaseDeepLinkListHold("deep-link-chat-pending");

            chat = await ChatListDeepLinkWait.WaitForChatAsync(
                findByJid,
                catalogue,
                jid,
                ChatListDeepLinkWait.LateTimeout);
            if (chat == null)
            {
                Write("deep-link-chat-missing", jid, "stage=late-timeout");
            }

            return chat;
        }

        /// <summary>
        /// False when the user opened something else (list tap, another toast) while we waited.
        /// </summary>
        public static bool IsStillPending(ShellViewModel shell, string jid) =>
            shell != null &&
            !string.IsNullOrWhiteSpace(jid) &&
            string.Equals(shell.PendingOpenChatJid, jid, StringComparison.OrdinalIgnoreCase);

        public static void Write(string eventName, string jid, string details)
        {
            try
            {
                App.Services?.GetService<IRuntimeDiagnostics>()?.Write(
                    "chat-open",
                    eventName,
                    "chat=" + DiagnosticJidMask.Apply(jid) + "; " + (details ?? string.Empty));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDeepLinkResolve] diagnostics failed: " + ex.Message);
            }
        }
    }
}
