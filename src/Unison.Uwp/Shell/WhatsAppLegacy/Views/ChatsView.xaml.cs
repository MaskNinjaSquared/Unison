using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Unison.Uwp.UI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;
using Unison.Core.ViewModels;

namespace Unison.Uwp.Shell.WhatsAppLegacy.Views
{
    /// <summary>
    /// Legacy chats list page. Detail opens on <see cref="ShellView"/>'s detail host.
    /// </summary>
    public sealed partial class ChatsView : Page, UI.Views.IConversationShellPage
    {
        private ShellViewModel _shell;
        private bool _hooked;
        private bool _openingDeepLink;
        private bool _deepLinkRetryRequested;

        public event EventHandler MenuClicked;

        /// <summary>Shell opens the shared detail host for this chat.</summary>
        public event EventHandler<ChatSelectedEventArgs> ChatOpenRequested;

        public ChatListViewModel ChatListViewModel => ChatListPart?.ViewModel;

        public ChatListView ListChrome => ChatListPart;

        public bool HasActiveChat => _shell?.HasActiveChat == true;

        public ChatsView()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Disabled;
            Loaded += ChatsView_Loaded;
            Unloaded += ChatsView_Unloaded;
        }

        public Task InitAsync(ShellViewModel shell)
        {
            _shell = shell ?? App.Services?.GetService<ShellViewModel>();
            if (!_hooked)
            {
                ChatListPart.ConfigureScope(ChatListScope.Active);
                ChatListPart.CommunityHubClosed += ChatListPart_CommunityHubClosed;
                if (_shell != null)
                {
                    _shell.PropertyChanged += Shell_PropertyChanged;
                }

                _hooked = true;
            }

            return Task.CompletedTask;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _ = InitAsync(App.Services?.GetService<ShellViewModel>());
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            UnhookShell();
        }

        private void ChatsView_Unloaded(object sender, RoutedEventArgs e)
        {
            UnhookShell();
        }

        private void UnhookShell()
        {
            if (_hooked)
            {
                if (ChatListPart != null)
                {
                    ChatListPart.CommunityHubClosed -= ChatListPart_CommunityHubClosed;
                }

                if (_shell != null)
                {
                    _shell.PropertyChanged -= Shell_PropertyChanged;
                }

                _hooked = false;
            }
        }

        private void ChatListPart_CommunityHubClosed(object sender, EventArgs e)
        {
            ChatListPart?.ClearSelection();
            ChatOpenRequested?.Invoke(this, new ChatSelectedEventArgs(null));
            _shell?.ClearChat();
        }

        public void NotifyLocalConversationsCleared()
        {
            _ = NotifyLocalConversationsClearedAsync();
        }

        private async Task NotifyLocalConversationsClearedAsync()
        {
            ChatListPart?.ClearSelection();
            ChatOpenRequested?.Invoke(this, new ChatSelectedEventArgs(null));
            _shell?.ClearChat();
            await Task.CompletedTask;
        }

        private void ChatsView_Loaded(object sender, RoutedEventArgs e)
        {
            _ = TryOpenPendingDeepLinkAsync();
        }

        private void Shell_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ShellViewModel.PendingOpenChatJid))
            {
                _ = TryOpenPendingDeepLinkAsync();
            }
        }

        public void RequestOpenPendingDeepLink()
        {
            _ = TryOpenPendingDeepLinkAsync();
        }

        private async Task TryOpenPendingDeepLinkAsync()
        {
            if (_shell == null)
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

                if (chat == null || !ChatDeepLinkResolve.IsStillPending(_shell, jid))
                {
                    // OpenDetailAsync never runs — release list hold here.
                    _shell?.ReleaseDeepLinkListHold("deep-link-not-found");
                    return;
                }

                _shell.ClearPendingOpenChatJid();
                ChatListPart?.HighlightChatQuiet(chat);
                ChatOpenRequested?.Invoke(this, new ChatSelectedEventArgs(chat));
                // Release after ShellView OpenDetailAsync completes the conversation load.
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[LegacyChats] Deep-link open failed: " + ex);
                ChatDeepLinkResolve.Write("deep-link-failed", jid, "error=" + ex.GetType().Name);
                _shell?.ReleaseDeepLinkListHold("deep-link-failed");
            }
            finally
            {
                _openingDeepLink = false;
                if (_deepLinkRetryRequested && !string.IsNullOrWhiteSpace(_shell?.PendingOpenChatJid))
                {
                    _ = TryOpenPendingDeepLinkAsync();
                }
            }
        }

        private void ChatListPart_ChatSelected(object sender, ChatSelectedEventArgs e)
        {
            if (e?.SelectedChat == null)
            {
                return;
            }

            // A tap supersedes a toast chat still waiting for the catalogue.
            _shell?.ClearPendingOpenChatJid();

            ChatOpenRequested?.Invoke(this, e);
        }

        private void ChatListPart_MenuClicked(object sender, EventArgs e)
        {
            MenuClicked?.Invoke(this, EventArgs.Empty);
        }

        public bool TryHandleBack()
        {
            // Hub back clears selection and raises CommunityHubClosed (closes detail).
            if (ChatListPart != null && ChatListPart.TryConsumeCommunityHubBack())
            {
                return true;
            }

            if (_shell == null || !_shell.HasActiveChat)
            {
                return false;
            }

            ChatListPart?.ClearSelection();
            ChatOpenRequested?.Invoke(this, new ChatSelectedEventArgs(null));
            _shell.ClearChat();
            return true;
        }

        public Task ResetForLoggedOutAsync()
        {
            ChatListPart?.ClearSelection();
            return Task.CompletedTask;
        }
    }
}
