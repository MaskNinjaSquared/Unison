using System.ComponentModel;
using System.Windows.Input;
using Unison.Core.ViewModels;
using Unison.Uwp.Helpers;
using Unison.Uwp.UI.Controls;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.Shell.WhatsAppLegacy.Views
{
    /// <summary>
    /// Legacy info pane. Same body as <c>ChatDetailInfoControl</c>; the bottom bar is a real
    /// CommandBar in the legacy accent so overflow (…) can show commands that do not fit.
    /// </summary>
    public sealed partial class LegacyChatDetailInfoControl : UserControl
    {
        public static readonly DependencyProperty InfoViewModelProperty =
            DependencyProperty.Register(
                nameof(InfoViewModel),
                typeof(ChatDetailInfoViewModel),
                typeof(LegacyChatDetailInfoControl),
                new PropertyMetadata(null, OnInfoViewModelChanged));

        public static readonly DependencyProperty CloseCommandProperty =
            DependencyProperty.Register(
                nameof(CloseCommand),
                typeof(ICommand),
                typeof(LegacyChatDetailInfoControl),
                new PropertyMetadata(null));

        private ChatDetailInfoViewModel _boundInfo;
        private bool _infoHooked;
        private bool _isLoaded;
        private ChatDetailUserInfoControl _userInfoHost;
        private ChatDetailGroupInfoControl _groupInfoHost;

        public LegacyChatDetailInfoControl()
        {
            InitializeComponent();
            EnsureHosts();
            Loaded += OnControlLoaded;
            Unloaded += OnControlUnloaded;
        }

        public ChatDetailInfoViewModel InfoViewModel
        {
            get { return (ChatDetailInfoViewModel)GetValue(InfoViewModelProperty); }
            set { SetValue(InfoViewModelProperty, value); }
        }

        public ICommand CloseCommand
        {
            get { return (ICommand)GetValue(CloseCommandProperty); }
            set { SetValue(CloseCommandProperty, value); }
        }

        private static void OnInfoViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = d as LegacyChatDetailInfoControl;
            control?.OnInfoViewModelChanged(e.OldValue as ChatDetailInfoViewModel, e.NewValue as ChatDetailInfoViewModel);
        }

        private void OnInfoViewModelChanged(ChatDetailInfoViewModel oldVm, ChatDetailInfoViewModel newVm)
        {
            UnhookInfo();
            _boundInfo = newVm;
            HookInfo();
            ApplyInfoViewModel();
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = true;
            HookInfo();
            ApplyInfoViewModel();
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;
            UnhookInfo();
        }

        private void HookInfo()
        {
            if (_boundInfo == null || _infoHooked || !_isLoaded)
            {
                return;
            }

            _boundInfo.PropertyChanged += Info_PropertyChanged;
            _infoHooked = true;
        }

        private void UnhookInfo()
        {
            if (_boundInfo == null || !_infoHooked)
            {
                return;
            }

            _boundInfo.PropertyChanged -= Info_PropertyChanged;
            _infoHooked = false;
        }

        private void Info_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            ApplyInfoViewModel();
        }

        private void EnsureHosts()
        {
            if (_userInfoHost != null && _groupInfoHost != null)
            {
                return;
            }

            if (InfoBodyHost == null)
            {
                return;
            }

            foreach (var child in InfoBodyHost.Children)
            {
                if (_userInfoHost == null)
                {
                    _userInfoHost = child as ChatDetailUserInfoControl;
                }

                if (_groupInfoHost == null)
                {
                    _groupInfoHost = child as ChatDetailGroupInfoControl;
                }
            }

            ApplyAccentToggle(_userInfoHost);
            ApplyAccentToggle(_groupInfoHost);
        }

        /// <summary>
        /// The shared info body paints the switch track white. On this pane the on-state is the legacy accent.
        /// </summary>
        private static void ApplyAccentToggle(FrameworkElement host)
        {
            if (host == null)
            {
                return;
            }

            var on = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x65, 0x6A));
            var hover = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x7A, 0x80));
            var pressed = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x52, 0x56));
            host.Resources["ToggleSwitchFillOn"] = on;
            host.Resources["ToggleSwitchFillOnPointerOver"] = hover;
            host.Resources["ToggleSwitchFillOnPressed"] = pressed;
            host.Resources["ToggleSwitchStrokeOn"] = on;
            host.Resources["ToggleSwitchStrokeOnPointerOver"] = hover;
            host.Resources["ToggleSwitchStrokeOnPressed"] = pressed;
        }

        private void ApplyInfoViewModel()
        {
            EnsureHosts();
            var vm = InfoViewModel;

            if (_userInfoHost != null)
            {
                _userInfoHost.InfoViewModel = vm != null && vm.IsUser ? vm : null;
                _userInfoHost.Visibility = vm != null && vm.IsUser ? Visibility.Visible : Visibility.Collapsed;
            }

            if (_groupInfoHost != null)
            {
                _groupInfoHost.InfoViewModel = vm != null && vm.IsGroup ? vm : null;
                _groupInfoHost.Visibility = vm != null && vm.IsGroup ? Visibility.Visible : Visibility.Collapsed;
            }

            if (vm == null)
            {
                return;
            }

            if (AddContactButton != null)
            {
                bool canAdd = vm.CanAddToAddressBook;
                AddContactButton.Visibility = canAdd ? Visibility.Visible : Visibility.Collapsed;
                AddContactButton.IsEnabled = canAdd && vm.AddContactCommand?.CanExecute(null) == true;
                AddContactButton.Label = BarLabel("ChatDetailInfo_AddContactAppBarLabel.Text", "Add contact");
            }

            if (ChatPinButton != null)
            {
                ChatPinButton.Label = vm.IsChatPinned
                    ? BarLabel("ChatDetailInfo_UnpinChatAppBarLabel.Text", "Unpin chat")
                    : BarLabel("ChatDetailInfo_PinChatAppBarLabel.Text", "Pin chat");

                ChatPinButton.IsEnabled = vm.PinChatCommand?.CanExecute(null) == true;
            }

            bool liveTiles = vm.AreLiveTilesAvailable;

            if (PinButton != null)
            {
                PinButton.Visibility = liveTiles ? Visibility.Visible : Visibility.Collapsed;
                PinButton.Label = vm.IsWidgetPinned
                    ? BarLabel("ChatDetailInfo_UnpinAppBarLabel.Text", "Unpin from Start")
                    : BarLabel("ChatDetailInfo_PinAppBarLabel.Text", "Pin to Start");

                PinButton.IsEnabled = liveTiles && vm.PinToStartCommand?.CanExecute(null) == true;
            }

            if (LeaveGroupButton != null)
            {
                LeaveGroupButton.Visibility = vm.CanLeaveGroup
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                LeaveGroupButton.IsEnabled = vm.LeaveGroupCommand?.CanExecute(null) == true;
                LeaveGroupButton.Label = BarLabel("ChatDetailInfo_LeaveGroupBar.Text", "Leave group");
            }

            if (BlockContactButton != null)
            {
                BlockContactButton.Visibility = vm.CanBlockContact
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                BlockContactButton.IsEnabled = vm.BlockContactCommand?.CanExecute(null) == true;
                BlockContactButton.Label = BarLabel("ChatDetailInfo_BlockContactBar.Text", "Block contact");
                string blockTip = string.IsNullOrWhiteSpace(vm.BlockContactLabel)
                    ? "Block contact"
                    : vm.BlockContactLabel;
                ToolTipService.SetToolTip(BlockContactButton, blockTip);
            }

            if (DeleteChatButton != null)
            {
                DeleteChatButton.Visibility = vm.DeleteChatCommand?.CanExecute(null) == true
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                DeleteChatButton.Label = BarLabel("ChatDetailInfo_DeleteChatBar.Text", "Delete chat");
            }
        }

        private void InfoCommandBar_Loaded(object sender, RoutedEventArgs e)
        {
            LegacyCommandBarLayout.CenterPrimaryCommands(sender as CommandBar);
        }

        private static string BarLabel(string key, string fallback)
        {
            string value = LocalizedStrings.Get(key, fallback);
            return string.IsNullOrEmpty(value) ? fallback : value.Replace('\n', ' ');
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (CloseCommand?.CanExecute(null) == true)
            {
                CloseCommand.Execute(null);
            }
        }

        private void AddContactButton_Click(object sender, RoutedEventArgs e)
        {
            var cmd = InfoViewModel?.AddContactCommand;
            if (cmd?.CanExecute(null) == true)
            {
                cmd.Execute(null);
            }
        }

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            var cmd = InfoViewModel?.PinToStartCommand;
            if (cmd?.CanExecute(null) == true)
            {
                cmd.Execute(null);
            }
        }

        private void ChatPinButton_Click(object sender, RoutedEventArgs e)
        {
            var cmd = InfoViewModel?.PinChatCommand;
            if (cmd?.CanExecute(null) == true)
            {
                cmd.Execute(null);
            }
        }

        private void LeaveGroupButton_Click(object sender, RoutedEventArgs e)
        {
            var cmd = InfoViewModel?.LeaveGroupCommand;
            if (cmd?.CanExecute(null) == true)
            {
                cmd.Execute(null);
            }
        }

        private void BlockContactButton_Click(object sender, RoutedEventArgs e)
        {
            var cmd = InfoViewModel?.BlockContactCommand;
            if (cmd?.CanExecute(null) == true)
            {
                cmd.Execute(null);
            }
        }

        private void DeleteChatButton_Click(object sender, RoutedEventArgs e)
        {
            var cmd = InfoViewModel?.DeleteChatCommand;
            if (cmd?.CanExecute(null) == true)
            {
                cmd.Execute(null);
            }
        }
    }
}
