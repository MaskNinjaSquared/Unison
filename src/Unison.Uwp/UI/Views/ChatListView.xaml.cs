using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Core.ViewModels;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Unison.Uwp.Services;
using Unison.Uwp.UI.Helpers;
using Unison.Uwp.UI.Templates;

namespace Unison.Uwp.UI.Views
{
    public class ChatSelectedEventArgs : EventArgs
    {
        public ChatItem SelectedChat { get; }
        public ChatSelectedEventArgs(ChatItem chat) => SelectedChat = chat;
    }

    /// <summary>
    /// The chat list control.
    /// </summary>
    /// <remarks>
    /// Which conversations are shown, in what order, and what the header says while syncing all
    /// belong to <see cref="ChatListViewModel"/> and are bound from the markup. What is left here
    /// is the part a view model cannot do:
    /// <list type="bullet">
    /// <item>the ListView selection, which has to be written to the control and which reports
    /// transient nulls while the list is being rebuilt - never a real deselection;</item>
    /// <item>row realization, so avatars are only fetched for rows that reached the screen;</item>
    /// <item>clipping the header text to its column;</item>
    /// <item>reaching the surrounding <see cref="ChatsView"/>, which lives in the visual tree.</item>
    /// </list>
    /// </remarks>
    public sealed partial class ChatListView : UserControl, IChatRowActions
    {
        public ChatListViewModel ViewModel { get; private set; }

        /// <summary>A conversation is open. Raised for re-binds too: after a PN/LID merge the same
        /// conversation is a different <see cref="ChatItem"/> instance.</summary>
        public event EventHandler<ChatSelectedEventArgs> ChatSelected;

        public event EventHandler MenuClicked;

        /// <summary>
        /// Hub back (header or system): selection was cleared with the hub — detail must close too.
        /// </summary>
        public event EventHandler CommunityHubClosed;

        private bool _hooked;

        /// <summary>
        /// Parent page must call <see cref="ConfigureScope"/> before we subscribe/attach.
        /// On phone, Loaded can run synchronously inside InitializeComponent — Attach before
        /// scope is set used to throw and tear down navigation (Archived on Creators Update).
        /// </summary>
        private bool _scopeReady;

        /// <summary>
        /// Set while we are the ones writing the selection. Without it, every programmatic
        /// selection would come back through <see cref="ChatList_SelectionChanged"/> and be
        /// reported to the shell as if the user had clicked.
        /// </summary>
        private bool _suppressSelectionChanged;
        private int _containerChangingCount;

        private ChatListScope _scope = ChatListScope.Active;
        private ShellViewModel _shellForBack;
        private bool _shellBackHooked;

        public ChatListView()
        {
            if (App.Services != null)
            {
                ViewModel = App.Services.GetRequiredService<ChatListViewModel>();
                DataContext = ViewModel;
            }

            this.InitializeComponent();
            this.Loaded += ChatListView_Loaded;
            this.Unloaded += ChatListView_Unloaded;
        }

        public void ConfigureScope(ChatListScope scope)
        {
            ViewModel?.ConfigureScope(scope);
            ApplyScopeChrome(scope);
            _scopeReady = true;
            TryAttach();
        }

        private void ApplyScopeChrome(ChatListScope scope)
        {
            _scope = scope;
            if (HeaderTitle == null || FilterButton == null)
            {
                return;
            }

            UpdateScopeBackButtonVisibility();

            var strings = App.Services?.GetService<IStringResources>();
            if (scope == ChatListScope.Archived)
            {
                HeaderTitle.Text = strings?.Get("Shell_Archived.Text", "Archived chats") ?? "Archived chats";
                FilterButton.Visibility = Visibility.Collapsed;
                return;
            }

            if (scope == ChatListScope.Channels)
            {
                HeaderTitle.Text = strings?.Get("Shell_Channels.Text", "Channels") ?? "Channels";
                FilterButton.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateScopeBackButtonVisibility()
        {
            if (ScopeBackButton == null)
            {
                return;
            }

            // Archived/Channels pages always show section back.
            if (_scope == ChatListScope.Archived || _scope == ChatListScope.Channels)
            {
                ScopeBackButton.Visibility = Visibility.Visible;
                return;
            }

            // Active Chats (Unison/WhatsApp only): back when shell Frame can return
            // (e.g. Favorites → chat → close → list still under Favorites).
            bool show = false;
            try
            {
                var shell = _shellForBack ?? App.Services?.GetService<ShellViewModel>();
                show = shell != null && shell.ShowChatListBackButton;
            }
            catch
            {
            }

            ScopeBackButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AttachShellBackVisibility()
        {
            if (_shellBackHooked)
            {
                return;
            }

            try
            {
                _shellForBack = App.Services?.GetService<ShellViewModel>();
            }
            catch
            {
                _shellForBack = null;
            }

            if (_shellForBack == null)
            {
                UpdateScopeBackButtonVisibility();
                return;
            }

            _shellForBack.PropertyChanged += Shell_PropertyChangedForBack;
            _shellBackHooked = true;
            UpdateScopeBackButtonVisibility();
        }

        private void DetachShellBackVisibility()
        {
            if (!_shellBackHooked)
            {
                return;
            }

            if (_shellForBack != null)
            {
                _shellForBack.PropertyChanged -= Shell_PropertyChangedForBack;
            }

            _shellForBack = null;
            _shellBackHooked = false;
        }

        private void Shell_PropertyChangedForBack(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                e.PropertyName == nameof(ShellViewModel.ShowChatListBackButton) ||
                e.PropertyName == nameof(ShellViewModel.ShowSystemBackButton) ||
                e.PropertyName == nameof(ShellViewModel.ActiveSection))
            {
                UpdateScopeBackButtonVisibility();
            }
        }

        private void ScopeBackButton_Click(object sender, RoutedEventArgs e)
        {
            var shell = App.Services?.GetService<ShellViewModel>();
            if (shell != null && shell.TryHandleShellBack())
            {
                return;
            }

            shell?.NavigateToSectionCommand?.Execute(NavigationRoutes.Chats);
        }

        private void ChatListView_Loaded(object sender, RoutedEventArgs e)
        {
            AttachShellBackVisibility();
            TryAttach();
        }

        private void TryAttach()
        {
            if (!_scopeReady || _hooked || ViewModel == null)
            {
                return;
            }

            _hooked = true;
            ViewModel.MenuRequested += ViewModel_MenuRequested;
            ViewModel.OpenChatRequested += ViewModel_OpenChatRequested;
            ViewModel.BeforeLocalConversationsCleared += ViewModel_BeforeLocalConversationsCleared;
            ViewModel.SelectionRestored += ViewModel_SelectionRestored;
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            AttachShellBackVisibility();

            if (ViewModel.DefersLoadingOverlayForFirstPaint)
            {
                _ = AttachAfterFirstPaintAsync();
                return;
            }

            ViewModel.Attach();
        }

        /// <summary>
        /// Mobile Low/Unsupported: paint header chrome, then show preparing overlay, then Attach.
        /// </summary>
        private async Task AttachAfterFirstPaintAsync()
        {
            try
            {
                await SurfacePaintSchedule.YieldForSurfacePaintAsync(Dispatcher);
                if (!_hooked || ViewModel == null)
                {
                    return;
                }

                ViewModel.RevealLoadingOverlayAfterFirstPaint();
                await SurfacePaintSchedule.YieldForSurfacePaintAsync(Dispatcher);
                if (!_hooked || ViewModel == null)
                {
                    return;
                }

                ViewModel.Attach();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatListView] AttachAfterFirstPaintAsync: " + ex.Message);
                try
                {
                    ViewModel?.RevealLoadingOverlayAfterFirstPaint();
                    ViewModel?.Attach();
                }
                catch
                {
                }
            }
        }

        private void ChatListView_Unloaded(object sender, RoutedEventArgs e)
        {
            DetachShellBackVisibility();
            if (ViewModel == null || !_hooked)
            {
                return;
            }

            _hooked = false;
            _scopeReady = false;
            ViewModel.MenuRequested -= ViewModel_MenuRequested;
            ViewModel.OpenChatRequested -= ViewModel_OpenChatRequested;
            ViewModel.BeforeLocalConversationsCleared -= ViewModel_BeforeLocalConversationsCleared;
            ViewModel.SelectionRestored -= ViewModel_SelectionRestored;
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            ViewModel.Detach();
        }

        private void ViewModel_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e == null)
            {
                return;
            }

            if (e.PropertyName == nameof(ChatListViewModel.ActiveCommunity) ||
                e.PropertyName == nameof(ChatListViewModel.IsCommunityHubOpen) ||
                e.PropertyName == nameof(ChatListViewModel.SelectedChat))
            {
                SyncCommunityHubSelection();
            }
        }

        // ---------------------------------------------------------------------
        // Selection
        // ---------------------------------------------------------------------

        private void ChatList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionChanged || ViewModel == null || ViewModel.IsRefreshing)
            {
                return;
            }

            var chat = ChatList.SelectedItem as ChatItem;
            if (chat == null)
            {
                // A rebuild, a Move or a dedupe can leave the ListView pointing at nothing for an
                // instant. Closing the open conversation on that would be wrong, so put the
                // selection back where it was instead of reporting a deselection.
                var restored = ViewModel.ResolveLastSelection();
                if (restored != null)
                {
                    SetSelectionQuiet(restored);
                }

                return;
            }

            if (ViewModel.TryOpenCommunityHub(chat))
            {
                SetSelectionQuiet(null);
                SyncCommunityHubSelection();
                return;
            }

            ViewModel.OnChatSelected(chat);
            if (ViewModel.IsCommunityHubOpen)
            {
                SetSelectionQuiet(null);
                SyncCommunityHubSelection();
            }

            ChatSelected?.Invoke(this, new ChatSelectedEventArgs(chat));
        }

        /// <summary>
        /// Re-tap of the already selected row does not raise SelectionChanged. After a
        /// failed Mobile open the row stays highlighted, so the next tap must still open.
        /// Also fires when SelectionChanged was skipped because the list was refreshing.
        /// </summary>
        private void ChatList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var chat = e?.ClickedItem as ChatItem;
            if (chat == null || ViewModel == null)
            {
                return;
            }

            if (ViewModel.TryOpenCommunityHub(chat))
            {
                SetSelectionQuiet(null);
                SyncCommunityHubSelection();
                return;
            }

            ViewModel.OnChatSelected(chat);
            ChatSelected?.Invoke(this, new ChatSelectedEventArgs(chat));
        }

        private void CommunityHubList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionChanged || ViewModel == null)
            {
                return;
            }

            var list = sender as ListView;
            var group = list?.SelectedItem as ChatItem;
            if (group == null)
            {
                return;
            }

            ViewModel.SelectCommunityGroup(group);
            // Keep hub open and this row selected (do not clear SelectedItem).
            ChatSelected?.Invoke(this, new ChatSelectedEventArgs(group));
        }

        private void CommunityJoinableList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionChanged || ViewModel == null)
            {
                return;
            }

            var list = sender as ListView;
            var group = list?.SelectedItem as ChatItem;
            if (group == null)
            {
                return;
            }

            ViewModel.SelectCommunityGroup(group);
            try
            {
                _suppressSelectionChanged = true;
                list.SelectedItem = null;
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
        }

        private void ViewModel_SelectionRestored(object sender, ChatItem chat)
        {
            if (chat != null &&
                !string.IsNullOrWhiteSpace(chat.LinkedParentJid) &&
                ViewModel?.EnsureCommunityContext(chat) == true)
            {
                SetSelectionQuiet(null);
                SyncCommunityHubSelection();
            }
            else
            {
                SetSelectionQuiet(chat);
            }

            ChatSelected?.Invoke(this, new ChatSelectedEventArgs(chat));
        }

        private void SyncCommunityHubSelection()
        {
            if (CommunityHubList == null || ViewModel == null || !ViewModel.IsCommunityHubOpen)
            {
                return;
            }

            ChatItem wanted = ViewModel.SelectedChat;
            ChatItem match = null;
            if (wanted != null && ViewModel.ActiveCommunity?.CommunityMembers != null)
            {
                string jid = wanted.JID ?? string.Empty;
                foreach (ChatItem member in ViewModel.ActiveCommunity.CommunityMembers)
                {
                    if (member == null)
                    {
                        continue;
                    }

                    if (ReferenceEquals(member, wanted) ||
                        string.Equals(member.JID, jid, StringComparison.OrdinalIgnoreCase))
                    {
                        match = member;
                        break;
                    }
                }
            }

            if (ReferenceEquals(CommunityHubList.SelectedItem, match))
            {
                return;
            }

            bool previous = _suppressSelectionChanged;
            _suppressSelectionChanged = true;
            try
            {
                CommunityHubList.SelectedItem = match;
            }
            finally
            {
                _suppressSelectionChanged = previous;
            }
        }

        private void SetSelectionQuiet(ChatItem chat)
        {
            if (ChatList == null || ReferenceEquals(ChatList.SelectedItem, chat))
            {
                return;
            }

            bool previous = _suppressSelectionChanged;
            _suppressSelectionChanged = true;
            try
            {
                ChatList.SelectedItem = chat;
            }
            finally
            {
                _suppressSelectionChanged = previous;
            }
        }

        /// <summary>Selects a chat without raising <see cref="ChatSelected"/> (the caller opens the detail itself).</summary>
        internal void HighlightChatQuiet(ChatItem chat)
        {
            if (chat == null)
            {
                return;
            }

            if (ViewModel != null &&
                !string.IsNullOrWhiteSpace(chat.LinkedParentJid) &&
                ViewModel.EnsureCommunityContext(chat))
            {
                ViewModel.OnChatSelected(chat);
                SetSelectionQuiet(null);
                SyncCommunityHubSelection();
                return;
            }

            ViewModel?.EnsureVisible(chat);
            SetSelectionQuiet(chat);
        }

        /// <summary>Drops the selection on purpose - back navigation, or a wipe.</summary>
        public void ClearSelection()
        {
            ViewModel?.ClearSelection();
            SetSelectionQuiet(null);
        }

        /// <summary>Closes the community hub when open; used by system Back before leaving the list.</summary>
        public bool TryConsumeCommunityHubBack()
        {
            if (ViewModel?.IsCommunityHubOpen != true)
            {
                return false;
            }

            CloseCommunityHubFromUi();
            return true;
        }

        private void CommunityHubBackButton_Click(object sender, RoutedEventArgs e)
        {
            TryConsumeCommunityHubBack();
        }

        /// <summary>Leaves the hub, clears the member highlight, and asks the shell to close detail.</summary>
        private void CloseCommunityHubFromUi()
        {
            ViewModel?.CloseCommunityHub();
            SetSelectionQuiet(null);
            CommunityHubClosed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Finds a chat by JID or canonical id, for callers holding a stale instance.</summary>
        internal ChatItem FindChatByJid(string jid) => ViewModel?.FindChatByJid(jid);

        // ---------------------------------------------------------------------
        // Rows
        // ---------------------------------------------------------------------

        /// <summary>x:Load just created the ListView after first-sync hold released.</summary>
        private void ChatList_Loaded(object sender, RoutedEventArgs e)
        {
            int items = 0;
            try
            {
                items = ChatList?.Items?.Count ?? 0;
            }
            catch
            {
            }

            TraceListUi(
                "listview-loaded",
                "items=" + items +
                "; visibleVm=" + (ViewModel?.VisibleChats?.Count ?? 0) +
                "; materialized=" + (ViewModel?.IsChatListMaterialized ?? false),
                flush: true);
        }

        private void ChatList_Unloaded(object sender, RoutedEventArgs e)
        {
            // Clear before teardown finishes — child Unloaded runs ahead of page Detach.
            try
            {
                ViewModel?.PrepareListUnload();
            }
            catch
            {
            }

            TraceListUi(
                "listview-unloaded",
                "visibleVm=" + (ViewModel?.VisibleChats?.Count ?? 0) +
                "; memoryBytes=" + Windows.System.MemoryManager.AppMemoryUsage,
                flush: true);
        }

        private void ChatList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            HandleRowContainerChanging(args, trace: true);
        }

        private void CommunityHubList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            HandleRowContainerChanging(args, trace: false);
        }

        private void HandleRowContainerChanging(ContainerContentChangingEventArgs args, bool trace)
        {
            if (args == null || args.InRecycleQueue || args.Item == null)
            {
                return;
            }

            // ListViewItem must not own a flyout; the row Grid keeps ContextFlyout (feature/2.1).
            // Do not also ShowAt from ListView Holding/RightTapped — that drew the menu twice.
            var container = args.ItemContainer as ListViewItem;
            if (container != null)
            {
                container.ContextFlyout = null;
            }

            if (trace)
            {
                _containerChangingCount++;
                if (_containerChangingCount <= 5 || (_containerChangingCount % 25) == 0)
                {
                    TraceListUi(
                        "container-changing",
                        "n=" + _containerChangingCount +
                        "; phase=" + args.Phase +
                        "; visibleVm=" + (ViewModel?.VisibleChats?.Count ?? 0),
                        flush: _containerChangingCount <= 3);
                }
            }

            // On demand, and only for rows that actually reached the screen. Fetching every
            // avatar up front cost hundreds of requests for rows nobody scrolled to.
            try
            {
                ViewModel?.OnRowRealized(args.Item as ChatItem);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "chat-list-ui",
                    "row-realized-failed",
                    ex,
                    "n=" + _containerChangingCount);
                _ = RuntimeDiagnosticsService.Instance.FlushAsync("chat-list-ui:row-realized-failed");
            }
        }

        private static void TraceListUi(string eventName, string details, bool flush)
        {
            try
            {
                string mem = "gcMb=" + (GC.GetTotalMemory(false) / (1024 * 1024));
                RuntimeDiagnosticsService.Instance.Write(
                    "chat-list-ui",
                    eventName,
                    string.IsNullOrWhiteSpace(details) ? mem : details + "; " + mem);
                if (flush)
                {
                    _ = RuntimeDiagnosticsService.Instance.FlushAsync("chat-list-ui:" + eventName);
                }
            }
            catch
            {
            }
        }

        /// <summary>Context flyout on a row: pin the conversation as a Start tile.</summary>
        public void PinChatToStart(ChatItem chat)
        {
            if (chat == null || ViewModel?.PinChatToStartCommand == null)
            {
                return;
            }

            if (ViewModel.PinChatToStartCommand.CanExecute(chat))
            {
                ViewModel.PinChatToStartCommand.Execute(chat);
            }
        }

        /// <summary>Context flyout on a row: open the contact Profile page.</summary>
        public void ViewProfile(ChatItem chat)
        {
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            try
            {
                App.Services?.GetService<ShellViewModel>()?.QueueOpenProfile(chat.JID);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatListView] ViewProfile failed: " + ex.Message);
            }
        }

        /// <summary>Context flyout on a row: pin the conversation for the whole account.</summary>
        public void SetChatPinned(ChatItem chat, bool pinned)
        {
            if (chat == null || ViewModel?.SetChatPinnedCommand == null)
            {
                return;
            }

            var request = new ChatPinRequest { Chat = chat, Pinned = pinned };
            if (ViewModel.SetChatPinnedCommand.CanExecute(request))
            {
                ViewModel.SetChatPinnedCommand.Execute(request);
            }
        }

        /// <summary>Context flyout on a row: delete the conversation (asks first).</summary>
        public void DeleteChat(ChatItem chat)
        {
            if (chat == null || ViewModel?.DeleteChatCommand == null)
            {
                return;
            }

            if (ViewModel.DeleteChatCommand.CanExecute(chat))
            {
                ViewModel.DeleteChatCommand.Execute(chat);
            }
        }

        public void ArchiveChat(ChatItem chat)
        {
            if (chat == null || ViewModel?.ArchiveChatCommand == null)
            {
                return;
            }

            if (ViewModel.ArchiveChatCommand.CanExecute(chat))
            {
                ViewModel.ArchiveChatCommand.Execute(chat);
            }
        }

        public void UnarchiveChat(ChatItem chat)
        {
            if (chat == null || ViewModel?.UnarchiveChatCommand == null)
            {
                return;
            }

            if (ViewModel.UnarchiveChatCommand.CanExecute(chat))
            {
                ViewModel.UnarchiveChatCommand.Execute(chat);
            }
        }

        /// <summary>Context flyout on a row: mute until a moment, or unmute with null.</summary>
        public void SetLocalMute(ChatItem chat, long? mutedUntilUnixSeconds)
        {
            if (chat == null || ViewModel?.SetLocalMuteCommand == null)
            {
                return;
            }

            var request = mutedUntilUnixSeconds.HasValue
                ? ChatMuteRequest.Mute(chat, mutedUntilUnixSeconds.Value)
                : ChatMuteRequest.Unmute(chat);

            if (ViewModel.SetLocalMuteCommand.CanExecute(request))
            {
                ViewModel.SetLocalMuteCommand.Execute(request);
            }
        }

        // ---------------------------------------------------------------------
        // Header
        // ---------------------------------------------------------------------

        private void ViewModel_MenuRequested(object sender, EventArgs e)
        {
            Debug.WriteLine("[ChatListView] MenuRequested → MenuClicked");
            MenuClicked?.Invoke(this, EventArgs.Empty);
        }

        private void MenuButton_Click(object sender, RoutedEventArgs e)
        {
            // Direct path so the shell hamburger still opens if Command/MenuRequested was unhooked
            // after Settings navigation (UWP Unloaded/Loaded races).
            Debug.WriteLine("[ChatListView] MenuButton_Click");
            MenuClicked?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// UWP TextBlock does not clip overflow into adjacent Grid columns; long sync strings
        /// painted over header icons. Clip to arranged bounds + CharacterEllipsis.
        /// Clear Clip when collapsed so a stale zero-rect does not stick across refresh.
        /// </summary>
        private void SyncStatusPanel_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (SyncStatusPanel == null)
            {
                return;
            }

            if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0 ||
                SyncStatusPanel.Visibility != Visibility.Visible)
            {
                SyncStatusPanel.Clip = null;
                return;
            }

            SyncStatusPanel.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
            };
        }

        // ---------------------------------------------------------------------
        // Shell coordination
        // ---------------------------------------------------------------------

        // Raised by the view model rather than by XAML, so async void here has nothing above it to
        // catch an escape. It also waits up to a quarter second before touching the list, and the
        // view can be unloaded by then — unsubscribing does not recall a call already in flight.
        private async void ViewModel_OpenChatRequested(object sender, string jid)
        {
            try
            {
                if (string.IsNullOrEmpty(jid) || ViewModel == null)
                {
                    return;
                }

                // A new chat may still be materializing in the store; give it a short chance.
                ChatItem chat = null;
                for (int i = 0; i < 5 && chat == null; i++)
                {
                    chat = ViewModel.FindChatByJid(jid);
                    if (chat == null)
                    {
                        await Task.Delay(50);
                    }
                }

                if (chat == null || ChatList == null || ViewModel == null)
                {
                    return;
                }

                // Deliberately not quiet: opening a new chat should behave like picking it.
                ViewModel.EnsureVisible(chat);
                ChatList.SelectedItem = chat;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format("[ChatListView] Opening a chat on request failed: {0}", ex.Message));
            }
        }

        private void ViewModel_BeforeLocalConversationsCleared(object sender, EventArgs e)
        {
            SetSelectionQuiet(null);

            // Leave NarrowDetail empty-state; restore list pane during wipe/resync.
            try
            {
                FindAncestorConversationShellPage()?.NotifyLocalConversationsCleared();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatListView] NotifyLocalConversationsCleared: " + ex.Message);
            }
        }

        private IConversationShellPage FindAncestorConversationShellPage()
        {
            DependencyObject current = this;
            while (current != null)
            {
                var match = current as IConversationShellPage;
                if (match != null)
                {
                    return match;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return Window.Current?.Content != null
                ? FindInSubtree<IConversationShellPage>(Window.Current.Content as DependencyObject)
                : null;
        }

        private static T FindInSubtree<T>(DependencyObject root) where T : class
        {
            if (root == null)
            {
                return null;
            }

            var match = root as T;
            if (match != null)
            {
                return match;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindInSubtree<T>(VisualTreeHelper.GetChild(root, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private void HeaderTitle_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState != Windows.UI.Input.HoldingState.Started)
            {
                return;
            }

            e.Handled = true;
            _ = OpenRuntimeDiagnosticsAsync();
        }

        private void HeaderTitle_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            _ = OpenRuntimeDiagnosticsAsync();
        }

        private async Task OpenRuntimeDiagnosticsAsync()
        {
            try
            {
                IDialogService dialogs = App.Services?.GetService<IDialogService>();
                if (dialogs == null)
                {
                    return;
                }

                await dialogs.ShowRuntimeDiagnosticsAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatListView] Runtime diagnostics dialog failed: " + ex.Message);
            }
        }
    }
}
