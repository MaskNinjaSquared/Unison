using Unison.Core.ViewModels;
using Windows.UI.Xaml.Controls;

namespace Unison.Uwp.UI.Helpers
{
    /// <summary>
    /// Composer paste on an open chat (Ctrl+V or the context menu): when the clipboard has
    /// media, cancel the RichEditBox paste and paste-send instead; plain text is left to the box.
    /// </summary>
    /// <remarks>
    /// Handling KeyDown does not stop RichEditBox's own paste, which embeds a picture as an
    /// object that the plain-text composer never clears. The Paste event can cancel it.
    /// </remarks>
    internal static class ChatDetailClipboardPaste
    {
        public static void OnPaste(ChatDetailViewModel viewModel, TextControlPasteEventArgs e)
        {
            if (viewModel == null || e == null || e.Handled)
            {
                return;
            }

            if (viewModel.TryBeginPasteClipboardMedia())
            {
                e.Handled = true;
            }
        }
    }
}
