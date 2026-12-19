using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using Microsoft.Extensions.DependencyInjection;
using global::Unison.Core.Constants;
using global::Unison.Core.Contracts;
using global::Unison.Core.Contracts.WhatsApp;
using global::Unison.Core.Models;
using global::Unison.Core.ViewModels;
using global::Unison.Uwp.UI.Helpers;
using global::Unison.Uwp.UI.Views;

namespace Unison.Uwp.Shell.Unison.Views
{
    /// <summary>Shell content: chat list + detail (direct pane geometry, no VSM hitch).</summary>
    public partial class ChatsView : Page, IConversationShellPage
    {
        private ShellViewModel _shell;
        private bool _hooked;
        private bool _splitterDragging;
        private bool _splitterHover;
        private bool _openingDeepLink;
        private bool _deepLinkRetryRequested;
        private bool _pageLoaded;
        private string _listOpenInFlightJid;
        private double _dragStartX;
        private double _dragStartListWidth;
        private CoreCursor _previousCursor;
        private string _appliedChatPane;
        private ChatDetailView _chatDetailCache;
        private bool _chatDetailMaterialized;
        private bool _chatDetailBackHooked;

        public event EventHandler MenuClicked;

        public ChatsView()
        {
            InitializeComponent();
            ChatListPart.ConfigureScope(ChatListScope.Active);
            NavigationCacheMode = NavigationCacheMode.Disabled;
            PaneSplitter.Width = ChatPaneLayoutConstants.SplitterWidth;
            Column0.MinWidth = ChatPaneLayoutConstants.MinListWidth;
            Column0.MaxWidth = ChatPaneLayoutConstants.MaxListWidth;
            Column1.MinWidth = ChatPaneLayoutConstants.MinDetailWidth;
            Loaded += ChatsView_Loaded;
        }

        /// <summary>x:Load gate for ChatDetailView — false until first open or WideBoth.</summary>
        public bool IsChatDetailMaterialized => _chatDetailMaterialized;

        public bool HasActiveChat => ChatDetailOrNull?.HasActiveChat == true;

        /// <summary>Realized detail or null when still x:Load deferred.</summary>
        private ChatDetailView ChatDetailOrNull => _chatDetailCache ?? ChatDetailPart;

        private void MaterializeChatDetail()
        {
            DeferredXaml.Realize(
                ref _chatDetailMaterialized,
                ChatDetailPart == null && _chatDetailCache == null,
                () => Bindings.Update());
        }

        private ChatDetailView EnsureChatDetail()
        {
            return DeferredXaml.Ensure(
                ref _chatDetailCache,
                _chatDetailMaterialized,
                MaterializeChatDetail,
                () => ChatDetailPart,
                this,
                "ChatDetailPart",
                onFirstRealize: d =>
                {
                    if (_chatDetailBackHooked)
                    {
                        return;
                    }

                    d.BackRequested += ChatDetailPart_BackRequested;
                    _chatDetailBackHooked = true;
                });
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _shell = App.Services?.GetService<ShellViewModel>();
            if (!_hooked)
            {
                if (_shell != null)
                {
                    _shell.PropertyChanged += Shell_PropertyChanged;
                }

                if (ChatListPart != null)
                {
                    ChatListPart.CommunityHubClosed += ChatListPart_CommunityHubClosed;
                }

                _hooked = true;
            }

            ApplyChatPaneState();
            _ = TryOpenPendingDeepLinkAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (_hooked)
            {
                if (_shell != null)
                {
                    _shell.PropertyChanged -= Shell_PropertyChanged;
                }

                if (ChatDetailOrNull != null && _chatDetailBackHooked)
                {
                    ChatDetailOrNull.BackRequested -= ChatDetailPart_BackRequested;
                    _chatDetailBackHooked = false;
                }

                if (ChatListPart != null)
                {
                    ChatListPart.CommunityHubClosed -= ChatListPart_CommunityHubClosed;
                }

                _hooked = false;
            }
        }

        /// <summary>Logout / session wipe — clear detail + selection before shell is torn down.</summary>
        public async Task ResetForLoggedOutAsync()
        {
            try
            {
                NavigationCacheMode = NavigationCacheMode.Disabled;
                ChatListPart?.ClearSelection();
                if (ChatDetailOrNull != null)
                {
                    await ChatDetailOrNull.SetActiveChatAsync(null);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] ResetForLoggedOutAsync: " + ex.Message);
            }

            _shell?.ClearChat();
        }

        /// <summary>Called when local chats are wiped (resync) — leave NarrowDetail empty state.</summary>
        public void NotifyLocalConversationsCleared()
        {
            _ = NotifyLocalConversationsClearedAsync();
        }

        private async Task NotifyLocalConversationsClearedAsync()
        {
            try
            {
                if (ChatDetailOrNull != null)
                {
                    await ChatDetailOrNull.SetActiveChatAsync(null);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] NotifyLocalConversationsCleared: " + ex.Message);
            }

            _shell?.ClearChat();
        }

        private void ChatsView_Loaded(object sender, RoutedEventArgs e)
        {
            _pageLoaded = true;
            _ = TryOpenPendingDeepLinkAsync();
        }

        private void Shell_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ShellViewModel.ChatPane) ||
                e.PropertyName == nameof(ShellViewModel.HasActiveChat) ||
                e.PropertyName == nameof(ShellViewModel.IsNarrowWindow))
            {
                ReconcileMinimalEmptyDetail();
                if (e.PropertyName == nameof(ShellViewModel.ChatPane) ||
                    e.PropertyName == nameof(ShellViewModel.IsNarrowWindow))
                {
                    ApplyChatPaneState();
                }
            }
            else if (e.PropertyName == nameof(ShellViewModel.ChatListPaneWidth) && IsWideBoth())
            {
                ApplyListWidth(_shell.ChatListPaneWidth);
                UpdateSplitterPosition();
            }
            else if (e.PropertyName == nameof(ShellViewModel.PendingOpenChatJid))
            {
                _ = TryOpenPendingDeepLinkAsync();
            }
        }

        /// <summary>
        /// Minimal: if chat space is visible with no open intent / no chat, close it and show the list.
        /// Do not tear down while <see cref="ShellViewModel.PendingChat"/> is set — that means we
        /// deliberately opened NarrowDetail (UI HasActiveChat can lag one frame behind SelectChat).
        /// </summary>
        private void ReconcileMinimalEmptyDetail()
        {
            if (_shell == null || !_shell.IsNarrowWindow)
            {
                return;
            }

            if (!string.Equals(_shell.ChatPane, ShellViewModel.PaneNarrowDetail, StringComparison.Ordinal))
            {
                return;
            }

            // Opening or open: shell still owns a chat — leave NarrowDetail alone.
            if (_shell.PendingChat != null && _shell.HasActiveChat)
            {
                return;
            }

            bool detailEmpty = ChatDetailOrNull == null || !ChatDetailOrNull.HasActiveChat;
            if (!detailEmpty && _shell.HasActiveChat)
            {
                return;
            }

            try
            {
                ChatListPart?.ClearSelection();
            }
            catch
            {
            }

            _shell.ClearChat();
        }

        /// <summary>
        /// Opens a chat queued from secondary tile / toast (<c>chat=</c>), including NarrowDetail.
        /// </summary>
        public void RequestOpenPendingDeepLink()
        {
            _ = TryOpenPendingDeepLinkAsync();
        }

        private async Task TryOpenPendingDeepLinkAsync()
        {
            // Only the page on screen consumes the JID: before Loaded the detail x:Load may not
            // realize, and after OnNavigatedFrom the open would land off-screen.
            if (_shell == null || !_hooked || !_pageLoaded)
            {
                return;
            }

            if (_openingDeepLink)
            {
                // Re-signal (chats loaded, another toast) while waiting: run again afterwards.
                _deepLinkRetryRequested = true;
                return;
            }

            string jid = _shell.PendingOpenChatJid;
            if (string.IsNullOrWhiteSpace(jid))
            {
                return;
            }

            _openingDeepLink = true;
            _deepLinkRetryRequested = false;
            try
            {
                ChatItem chat = await ChatDeepLinkResolve.ResolveAsync(
                    _shell,
                    j => ChatListPart?.FindChatByJid(j),
                    jid);

                if (chat == null || !_hooked || !ChatDeepLinkResolve.IsStillPending(_shell, jid))
                {
                    return;
                }

                ChatOpenHostSequence.ShowConversationPane(_shell, chat, ApplyChatPaneState);
                ChatDetailView detail = EnsureChatDetail();
                if (detail == null)
                {
                    ChatDeepLinkResolve.Write("deep-link-no-detail", jid, "host=unison");
                    _shell.ClearChat();
                    ApplyChatPaneState();
                    return;
                }

                _shell.ClearPendingOpenChatJid();
                ChatListPart?.HighlightChatQuiet(chat);

                await detail.PrepareActiveChatAsync(chat);
                if (detail.HasActiveChat)
                {
                    await ChatOpenHostSequence.CompleteListTapOpenAsync(detail);
                    await TryApplyPendingShareAsync();
                }
                else
                {
                    ChatDeepLinkResolve.Write("deep-link-not-activated", jid, "host=unison");
                    _shell.ClearChat();
                    ApplyChatPaneState();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] Deep-link open failed: " + ex);
                ChatDeepLinkResolve.Write("deep-link-failed", jid, "error=" + ex.GetType().Name);
            }
            finally
            {
                // Conversation first (or give-up): allow chat-list x:Load to materialize.
                _shell?.ReleaseDeepLinkListHold("deep-link-detail-done");
                _openingDeepLink = false;
                if (_deepLinkRetryRequested && !string.IsNullOrWhiteSpace(_shell?.PendingOpenChatJid))
                {
                    _ = TryOpenPendingDeepLinkAsync();
                }
            }
        }

                private async Task TryApplyPendingShareAsync()
        {
            ChatDetailView detail = EnsureChatDetail();
            if (_shell == null || detail?.ViewModel == null)
            {
                return;
            }

            await _shell.ApplyShareToChatDetailAsync(detail.ViewModel);
        }

        private void ApplyChatPaneState()
        {
            if (_shell == null)
            {
                return;
            }

            ReconcileMinimalEmptyDetail();

            string pane = _shell.ChatPane;
            // Layout first: Creators Update may not instantiate x:Load while ChatDetailHost
            // is still Collapsed from NarrowList.
            bool paneChanged = ChatPaneLayoutApply.ApplyIfChanged(
                ref _appliedChatPane,
                pane,
                Column0,
                Column1,
                ChatListPart,
                ChatDetailHost,
                PaneSplitter);

            if (string.Equals(pane, ShellViewModel.PaneWideBoth, StringComparison.Ordinal) ||
                string.Equals(pane, ShellViewModel.PaneNarrowDetail, StringComparison.Ordinal))
            {
                ChatDetailHost?.UpdateLayout();
                EnsureChatDetail();
            }

            ChatPaneWideBothChrome.AfterPaneApplied(
                wideBoth: string.Equals(pane, ShellViewModel.PaneWideBoth, StringComparison.Ordinal),
                paneChanged: paneChanged,
                applyWideChrome: () =>
                {
                    ApplyListWidth(_shell.ChatListPaneWidth);
                    UpdateSplitterPosition();
                    UpdateSplitterChrome();
                },
                resetNarrowSplitter: () =>
                {
                    _splitterDragging = false;
                    _splitterHover = false;
                    UpdateSplitterChrome();
                    RestoreCursor();
                });
        }

        private void RootContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!IsWideBoth())
            {
                return;
            }

            // Keep list within min/max when the window shrinks.
            double current = Column0.ActualWidth > 0 ? Column0.ActualWidth : _shell.ChatListPaneWidth;
            ApplyListWidth(current);
            UpdateSplitterPosition();
        }

        private bool IsWideBoth()
        {
            return _shell != null &&
                   string.Equals(_shell.ChatPane, ShellViewModel.PaneWideBoth, StringComparison.Ordinal) &&
                   PaneSplitter.Visibility == Visibility.Visible;
        }

        private void ApplyListWidth(double desired)
        {
            double max = GetMaxListWidth();
            double width = Math.Max(
                ChatPaneLayoutConstants.MinListWidth,
                Math.Min(max, desired));
            Column0.Width = new GridLength(width);
            Column0.MinWidth = ChatPaneLayoutConstants.MinListWidth;
            Column0.MaxWidth = ChatPaneLayoutConstants.MaxListWidth;
        }

        private double GetMaxListWidth()
        {
            double total = RootContentGrid.ActualWidth;
            if (total <= 0)
            {
                return ChatPaneLayoutConstants.MaxListWidth;
            }

            double maxFromDetail = Math.Max(
                ChatPaneLayoutConstants.MinListWidth,
                total - ChatPaneLayoutConstants.MinDetailWidth);
            return Math.Min(ChatPaneLayoutConstants.MaxListWidth, maxFromDetail);
        }

        private void UpdateSplitterPosition()
        {
            if (PaneSplitter == null || !IsWideBoth())
            {
                return;
            }

            double listWidth = Column0.ActualWidth;
            if (listWidth <= 0 && Column0.Width.IsAbsolute)
            {
                listWidth = Column0.Width.Value;
            }

            double left = Math.Max(0, listWidth - ChatPaneLayoutConstants.SplitterOverlapList);
            PaneSplitter.Margin = new Thickness(left, 0, 0, 0);
        }

        private void UpdateSplitterChrome()
        {
            if (SplitterChrome == null)
            {
                return;
            }

            string state = _splitterDragging
                ? "SplitterDragging"
                : (_splitterHover ? "SplitterHover" : "SplitterIdle");
            VisualStateManager.GoToState(this, state, true);
        }

        private void PaneSplitter_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (!IsWideBoth())
            {
                return;
            }

            _splitterHover = true;
            UpdateSplitterChrome();
            SetResizeCursor();
        }

        private void PaneSplitter_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (_splitterDragging)
            {
                return;
            }

            _splitterHover = false;
            UpdateSplitterChrome();
            RestoreCursor();
        }

        private void PaneSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (!IsWideBoth())
            {
                return;
            }

            _splitterDragging = true;
            _splitterHover = true;
            _dragStartX = e.GetCurrentPoint(RootContentGrid).Position.X;
            _dragStartListWidth = Column0.ActualWidth > 0
                ? Column0.ActualWidth
                : (Column0.Width.IsAbsolute
                    ? Column0.Width.Value
                    : ChatPaneLayoutConstants.DefaultListWidth);

            PaneSplitter.CapturePointer(e.Pointer);
            UpdateSplitterChrome();
            SetResizeCursor();
            e.Handled = true;
        }

        private void PaneSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_splitterDragging)
            {
                return;
            }

            double x = e.GetCurrentPoint(RootContentGrid).Position.X;
            double delta = x - _dragStartX;
            ApplyListWidth(_dragStartListWidth + delta);
            UpdateSplitterPosition();
            e.Handled = true;
        }

        private void PaneSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_splitterDragging)
            {
                return;
            }

            EndSplitterDrag(e.Pointer);
            e.Handled = true;
        }

        private void PaneSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            if (_splitterDragging)
            {
                EndSplitterDrag(null);
            }
        }

        private void EndSplitterDrag(Pointer pointer)
        {
            _splitterDragging = false;
            if (pointer != null)
            {
                try
                {
                    PaneSplitter.ReleasePointerCapture(pointer);
                }
                catch
                {
                }
            }

            double width = Column0.ActualWidth > 0
                ? Column0.ActualWidth
                : (Column0.Width.IsAbsolute
                    ? Column0.Width.Value
                    : ChatPaneLayoutConstants.DefaultListWidth);
            width = Math.Max(
                ChatPaneLayoutConstants.MinListWidth,
                Math.Min(GetMaxListWidth(), width));

            if (_shell != null)
            {
                _shell.ChatListPaneWidth = width;
            }

            UpdateSplitterChrome();
            if (!_splitterHover)
            {
                RestoreCursor();
            }
        }

        private void SetResizeCursor()
        {
            try
            {
                var window = Window.Current;
                if (window?.CoreWindow == null)
                {
                    return;
                }

                if (_previousCursor == null)
                {
                    _previousCursor = window.CoreWindow.PointerCursor;
                }

                window.CoreWindow.PointerCursor = new CoreCursor(CoreCursorType.SizeWestEast, 1);
            }
            catch
            {
            }
        }

        private void RestoreCursor()
        {
            try
            {
                var window = Window.Current;
                if (window?.CoreWindow == null)
                {
                    return;
                }

                window.CoreWindow.PointerCursor = _previousCursor ?? new CoreCursor(CoreCursorType.Arrow, 1);
                _previousCursor = null;
            }
            catch
            {
            }
        }

        private void ChatListPart_CommunityHubClosed(object sender, EventArgs e)
        {
            // Same teardown as detail Back: hub member is no longer selected.
            ChatDetailPart_BackRequested(this, EventArgs.Empty);
        }

        private async void ChatDetailPart_BackRequested(object sender, EventArgs e)
        {
            ChatListPart.ClearSelection();
            try
            {
                if (ChatDetailOrNull != null)
                {
                    await ChatDetailOrNull.SetActiveChatAsync(null);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] Failed to clear chat: " + ex);
            }

            _shell?.ClearChat();
        }

        private async void ChatListPart_ChatSelected(object sender, ChatSelectedEventArgs e)
        {
            // List Moves / dedupe must never tear the open chat down via a null selection.
            if (e?.SelectedChat == null)
            {
                TryRecoverListSelectionFromActiveChat();
                return;
            }

            // A tap supersedes a toast chat still waiting for the catalogue.
            _shell?.ClearPendingOpenChatJid();

            ChatItem selected = e.SelectedChat;
            if (!TryBeginListChatOpen(selected))
            {
                return;
            }

            try
            {
                // Capture before SelectChat: PendingChat becomes the tapped row, so a later
                // IsSameActiveConversation would treat every tap as the already-open chat
                // and skip Complete (messages never load).
                bool alreadyOpen = IsSameActiveConversation(selected) &&
                    ChatDetailOrNull?.HasActiveChat == true;

                // Mobile Minimal: leave the list first. ChatDetailHost is Collapsed until
                // NarrowDetail, so bind/HasActiveChat must not decide whether the pane switches.
                ChatOpenHostSequence.ShowConversationPane(_shell, selected, ApplyChatPaneState);

                ChatDetailView detail = EnsureChatDetail();
                if (detail == null)
                {
                    ChatDeepLinkResolve.Write("list-tap-no-detail", selected.JID, "host=unison");
                    _shell?.ClearChat();
                    ApplyChatPaneState();
                    return;
                }

                if (alreadyOpen)
                {
                    await detail.PrepareActiveChatAsync(selected);
                    return;
                }

                await detail.PrepareActiveChatAsync(selected);
                if (detail.HasActiveChat && IsSameActiveConversation(selected))
                {
                    await ChatOpenHostSequence.CompleteListTapOpenAsync(detail);
                }
                else if (detail.HasActiveChat)
                {
                    TryRecoverListSelectionFromActiveChat();
                }
                else
                {
                    Debug.WriteLine("[ChatsView] Open chat did not activate UI for " + selected.JID);
                    ChatDeepLinkResolve.Write(
                        "list-tap-not-activated",
                        selected.JID,
                        "host=unison; pane=" + _shell?.ChatPane + "; detailActive=" + detail.HasActiveChat);
                    ChatListPart.HighlightChatQuiet(selected);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] Failed to open chat: " + ex);
                ChatDeepLinkResolve.Write(
                    "list-tap-failed",
                    selected.JID,
                    "host=unison; error=" + ex.GetType().Name);
                if (ChatDetailOrNull?.HasActiveChat == true)
                {
                    TryRecoverListSelectionFromActiveChat();
                    return;
                }

                try
                {
                    ChatListPart.ClearSelection();
                    if (ChatDetailOrNull != null)
                    {
                        await ChatDetailOrNull.SetActiveChatAsync(null);
                    }
                }
                catch
                {
                }

                _shell?.ClearChat();
                ApplyChatPaneState();
            }
            finally
            {
                EndListChatOpen(selected);
            }
        }

        private bool TryBeginListChatOpen(ChatItem chat)
        {
            string jid = chat?.JID;
            if (string.IsNullOrWhiteSpace(jid))
            {
                return false;
            }

            if (string.Equals(_listOpenInFlightJid, jid, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _listOpenInFlightJid = jid;
            return true;
        }

        private void EndListChatOpen(ChatItem chat)
        {
            if (string.Equals(_listOpenInFlightJid, chat?.JID, StringComparison.OrdinalIgnoreCase))
            {
                _listOpenInFlightJid = null;
            }
        }

        private bool IsSameActiveConversation(ChatItem chat)
        {
            if (chat == null)
            {
                return false;
            }

            ChatItem active = ChatDetailOrNull?.ActiveChatItem ?? _shell?.PendingChat;
            if (active == null || string.IsNullOrWhiteSpace(active.JID) || string.IsNullOrWhiteSpace(chat.JID))
            {
                return false;
            }

            try
            {
                var jids = App.Services?.GetService<IJidResolver>();
                if (jids != null)
                {
                    return string.Equals(
                        jids.PeekCanonicalJid(active.JID),
                        jids.PeekCanonicalJid(chat.JID),
                        StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
            }

            return string.Equals(active.JID, chat.JID, StringComparison.OrdinalIgnoreCase);
        }

        private void TryRecoverListSelectionFromActiveChat()
        {
            ChatItem active = ChatDetailOrNull?.ActiveChatItem ?? _shell?.PendingChat;
            if (active == null || string.IsNullOrWhiteSpace(active.JID))
            {
                return;
            }

            try
            {
                ChatItem live = ChatListPart?.FindChatByJid(active.JID) ?? active;
                ChatListPart?.HighlightChatQuiet(live);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] Recover selection failed: " + ex.Message);
            }
        }

        private void ChatListPart_MenuClicked(object sender, EventArgs e)
        {
            int handlers = MenuClicked?.GetInvocationList()?.Length ?? 0;
            Debug.WriteLine("[ChatsView] ChatListPart_MenuClicked → shell handlers=" + handlers);
            if (MenuClicked != null)
            {
                MenuClicked.Invoke(this, EventArgs.Empty);
                return;
            }

            // Fallback if MainView missed WireChatsViewMenu after Settings→Chats.
            TryToggleShellPaneFallback();
        }

        private void TryToggleShellPaneFallback()
        {
            try
            {
                var shell = App.Services?.GetService<ShellViewModel>();
                if (shell == null)
                {
                    return;
                }

                Debug.WriteLine("[ChatsView] Menu fallback toggle via ShellViewModel");
                shell.IsPaneOpen = !shell.IsPaneOpen;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatsView] Menu fallback failed: " + ex.Message);
            }
        }

        public bool TryHandleBack()
        {
            if (ChatDetailOrNull != null && ChatDetailOrNull.TryConsumeBack())
            {
                return true;
            }

            if (ChatListPart != null && ChatListPart.TryConsumeCommunityHubBack())
            {
                return true;
            }

            if (_shell != null &&
                ((_shell.IsNarrowWindow && _shell.ChatPane == ShellViewModel.PaneNarrowDetail) ||
                 (!_shell.IsNarrowWindow && _shell.HasActiveChat)))
            {
                ChatDetailPart_BackRequested(this, EventArgs.Empty);
                return true;
            }

            return false;
        }
    }
}
