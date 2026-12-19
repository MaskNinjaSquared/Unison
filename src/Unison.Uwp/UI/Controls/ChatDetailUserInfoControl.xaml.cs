using System.ComponentModel;
using Unison.Core.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Unison.Uwp.UI.Controls
{
    public sealed partial class ChatDetailUserInfoControl : UserControl
    {
        public static readonly DependencyProperty InfoViewModelProperty =
            DependencyProperty.Register(
                nameof(InfoViewModel),
                typeof(ChatDetailInfoViewModel),
                typeof(ChatDetailUserInfoControl),
                new PropertyMetadata(null, OnInfoViewModelChanged));

        private ChatDetailInfoViewModel _boundInfo;
        private bool _infoHooked;
        private bool _isLoaded;
        private bool _notificationsToggleQuiet;

        public ChatDetailUserInfoControl()
        {
            InitializeComponent();
            Loaded += OnControlLoaded;
            Unloaded += OnControlUnloaded;
        }

        public ChatDetailInfoViewModel InfoViewModel
        {
            get { return (ChatDetailInfoViewModel)GetValue(InfoViewModelProperty); }
            set { SetValue(InfoViewModelProperty, value); }
        }

        private static void OnInfoViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = d as ChatDetailUserInfoControl;
            control?.OnInfoViewModelChanged(e.OldValue as ChatDetailInfoViewModel, e.NewValue as ChatDetailInfoViewModel);
        }

        private void OnInfoViewModelChanged(ChatDetailInfoViewModel oldVm, ChatDetailInfoViewModel newVm)
        {
            UnhookInfo();
            _boundInfo = newVm;
            HookInfo();

            if (newVm != null)
            {
                ChatDetailInfoPivotHelper.ResetToRoot(InfoPivot);
            }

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

        /// <summary>
        /// Listens only while on screen. The view model outlives this control, so a subscription
        /// left behind at unload keeps the whole visual tree alive and goes on laying out a pane
        /// nobody is looking at.
        /// </summary>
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
            if (ChatDetailInfoPivotHelper.IsMediaPaneProperty(e.PropertyName))
            {
                BindMediaPanes();
                return;
            }

            ApplyInfoViewModel();
        }

        private void InfoPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ChatDetailInfoPivotHelper.RequestMediaIndexIfSelected(
                InfoPivot,
                InfoViewModel,
                MediaPivotItem,
                FilesPivotItem,
                LinksPivotItem);
        }

        private void NotificationsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            ChatDetailInfoPivotHelper.ExecuteNotificationsToggle(
                NotificationsToggle,
                InfoViewModel,
                _notificationsToggleQuiet);
        }

        private void ApplyInfoViewModel()
        {
            var vm = InfoViewModel;
            if (vm == null || ProfilePivotItem == null)
            {
                return;
            }

            MediaPane?.AttachPaging(vm, isFilesPane: false);
            FilesPane?.AttachPaging(vm);
            LinksPane?.AttachPaging(vm, isLinksPane: true);
            BindMediaPanes();

            if (InfoAvatar != null)
            {
                InfoAvatar.AvatarUrl = vm.AvatarUrl;
                InfoAvatar.IsGroup = false;
            }

            if (NameValue != null)
            {
                NameValue.Text = vm.DisplayName ?? string.Empty;
            }

            if (PhoneSection != null)
            {
                PhoneSection.Visibility = (vm.HasPhone || vm.CanAddToAddressBook)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            string phoneText = string.IsNullOrWhiteSpace(vm.PhoneValue) ? "—" : vm.PhoneValue;
            bool canCall = vm.CanCallPhone;

            if (PhoneCallButton != null)
            {
                PhoneCallButton.Command = vm.CallPhoneCommand;
                PhoneCallButton.Visibility = canCall ? Visibility.Visible : Visibility.Collapsed;
            }

            if (PhoneValue != null)
            {
                PhoneValue.Text = phoneText;
            }

            if (PhoneValueFallback != null)
            {
                PhoneValueFallback.Text = phoneText;
                PhoneValueFallback.Visibility = (!canCall && vm.HasPhone) || (!vm.HasPhone && vm.CanAddToAddressBook)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (!vm.HasPhone)
                {
                    PhoneValueFallback.Text = "—";
                }
            }

            if (AddContactButton != null)
            {
                AddContactButton.Command = vm.AddContactCommand;
                AddContactButton.Visibility = vm.CanAddToAddressBook
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (StatusValue != null)
            {
                StatusValue.Text = vm.HasStatusOrDescription ? vm.StatusOrDescription : "—";
            }

            ChatDetailInfoPivotHelper.ApplyNotificationsToggle(
                NotificationsToggle,
                vm,
                ref _notificationsToggleQuiet);

            BindCallHistory();
        }

        /// <summary>
        /// CALLS pivot: latest row, HISTORY, older rows — same split as CallDetailsControl.
        /// </summary>
        private void BindCallHistory()
        {
            var vm = InfoViewModel;
            bool hasHistory = vm != null && vm.HasCallHistory;

            if (CallsEmptyHost != null)
            {
                CallsEmptyHost.Visibility = hasHistory ? Visibility.Collapsed : Visibility.Visible;
            }

            if (CallsHistoryScroll != null)
            {
                CallsHistoryScroll.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
            }

            if (!hasHistory)
            {
                if (CallsLatestHost != null)
                {
                    CallsLatestHost.Content = null;
                    CallsLatestHost.Visibility = Visibility.Collapsed;
                }

                if (CallsHistoryHeaderText != null)
                {
                    CallsHistoryHeaderText.Visibility = Visibility.Collapsed;
                }

                if (CallsHistoryList != null)
                {
                    CallsHistoryList.ItemsSource = null;
                }

                return;
            }

            if (CallsLatestHost != null)
            {
                CallsLatestHost.Content = vm.CallHistoryLatest;
                CallsLatestHost.Visibility = vm.CallHistoryLatest != null
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (CallsHistoryHeaderText != null)
            {
                CallsHistoryHeaderText.Text = string.IsNullOrWhiteSpace(vm.CallHistorySectionTitle)
                    ? "HISTORY"
                    : vm.CallHistorySectionTitle;
                CallsHistoryHeaderText.Visibility = vm.HasCallHistoryRest
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (CallsHistoryList != null)
            {
                CallsHistoryList.ItemsSource = vm.HasCallHistoryRest ? vm.CallHistoryRest : null;
            }
        }

        private void BindMediaPanes()
        {
            var vm = InfoViewModel;
            if (vm == null)
            {
                return;
            }

            bool loading = vm.IsMediaIndexLoading;
            MediaPane?.Bind(vm.MediaItems, vm.HasMedia, loading);
            FilesPane?.Bind(vm.FileItems, vm.HasFiles, loading);
            LinksPane?.Bind(vm.LinkItems, vm.HasLinks, loading);
        }
    }
}
