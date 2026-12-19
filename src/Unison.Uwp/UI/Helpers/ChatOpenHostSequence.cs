// =============================================================================
// ChatOpenHostSequence
//
// List / archived tap → PreferFast + Complete. Keeps Unison / WhatsApp / UI
// ChatsView copies from drifting on the open finish path.
//
// Host contract (Mobile hang avoidance):
//   1) ShowConversationPane — SelectChat + ApplyChatPaneState so NarrowDetail is on
//      screen before any bind (Mobile Minimal keeps ChatDetailHost Collapsed on the list)
//   2) PrepareActiveChatAsync — chrome only (BindActiveChatForOpen; no roster/avatar IQ)
//   3) CompleteListTapOpenAsync — ProgressBar → yield paint → enrich → LoadMessages
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Core.ViewModels;
using Unison.Uwp.UI.Views;

namespace Unison.Uwp.UI.Helpers
{
    internal static class ChatOpenHostSequence
    {
        /// <summary>
        /// Puts the conversation pane on screen. On Mobile Minimal the list tap must do
        /// this even when a later bind fails — otherwise the user stays on the list.
        /// </summary>
        public static void ShowConversationPane(
            ShellViewModel shell,
            ChatItem chat,
            Action applyPane)
        {
            if (shell == null || chat == null)
            {
                return;
            }

            shell.SelectChat(chat);
            shell.ReportActiveChat(true);
            applyPane?.Invoke();
        }

        /// <summary>
        /// After Prepare + SelectChat + pane apply: ProgressBar, paint yield, enrich, bubbles.
        /// PreferFast skips the Mobile 2s materialize delay on list taps.
        /// </summary>
        public static Task CompleteListTapOpenAsync(IChatDetailSurface detail)
        {
            if (detail == null)
            {
                return Task.CompletedTask;
            }

            detail.PreferFastTimelineLoad = true;
            return detail.CompleteActiveChatLoadAsync();
        }
    }
}
