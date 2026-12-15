using System;
using Unison.Core.ViewModels;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Unison.Uwp.UI.Helpers
{
    /// <summary>
    /// Composer paste on an open chat (Ctrl+V or the context menu): when the clipboard has
    /// media, cancel the RichEditBox paste and paste-send instead; plain text is left to the box.
    /// </summary>
    /// <remarks>
    /// Both hooks are needed. RichEditBox raises Paste only when the clipboard holds something
    /// it can paste itself (text, rich text, a picture), so files copied in File Explorer only
    /// reach us through Ctrl+V in KeyDown. Handling KeyDown does not stop the box's own paste of
    /// a picture, which embeds an object the plain-text composer never clears; only the Paste
    /// event can cancel that. When both fire for one Ctrl+V, the second only cancels.
    /// </remarks>
    internal static class ChatDetailClipboardPaste
    {
        private const int DuplicateWindowMs = 1000;
        private static int _lastBeginTick;
        private static bool _hasLastBegin;

        public static bool OnKeyDown(ChatDetailViewModel viewModel, KeyRoutedEventArgs e)
        {
            if (viewModel == null || e == null || e.Handled || e.Key != VirtualKey.V)
            {
                return false;
            }

            CoreVirtualKeyStates ctrl = WindowKeyState(VirtualKey.Control);
            if ((ctrl & CoreVirtualKeyStates.Down) != CoreVirtualKeyStates.Down)
            {
                return false;
            }

            if (!BeginOnce(viewModel))
            {
                return false;
            }

            e.Handled = true;
            return true;
        }

        public static void OnPaste(ChatDetailViewModel viewModel, TextControlPasteEventArgs e)
        {
            if (viewModel == null || e == null || e.Handled)
            {
                return;
            }

            if (BeginOnce(viewModel))
            {
                e.Handled = true;
            }
        }

        private static bool BeginOnce(ChatDetailViewModel viewModel)
        {
            int now = Environment.TickCount;
            if (_hasLastBegin && unchecked(now - _lastBeginTick) < DuplicateWindowMs)
            {
                return true;
            }

            if (!viewModel.TryBeginPasteClipboardMedia())
            {
                return false;
            }

            _lastBeginTick = now;
            _hasLastBegin = true;
            return true;
        }

        private static CoreVirtualKeyStates WindowKeyState(VirtualKey key)
        {
            Windows.UI.Xaml.Window window = Windows.UI.Xaml.Window.Current;
            if (window?.CoreWindow == null)
            {
                return CoreVirtualKeyStates.None;
            }

            return window.CoreWindow.GetKeyState(key);
        }
    }
}