// =============================================================================
// CallScreenPresenter
//
// Full-window popup carrying LegacyCallView while CallScreenViewModel is open.
// Sits above the frame, so every shell theme gets the same screen for now.
// =============================================================================
using System;
using System.ComponentModel;
using Unison.Core.Contracts;
using Unison.Core.ViewModels;
using Unison.Uwp.Shell.WhatsAppLegacy.Controls;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls.Primitives;

namespace Unison.Uwp.Services.Calls
{
    internal sealed class CallScreenPresenter : ICallScreenPresenter
    {
        private readonly CallScreenViewModel _viewModel;
        private readonly Action<string> _openChat;
        private readonly ISystemInfoProvider _systemInfo;
        private Popup _popup;
        private LegacyCallView _view;
        private bool _started;

        public CallScreenPresenter(
            CallScreenViewModel viewModel,
            Action<string> openChat,
            ISystemInfoProvider systemInfo)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _openChat = openChat ?? throw new ArgumentNullException(nameof(openChat));
            _systemInfo = systemInfo ?? throw new ArgumentNullException(nameof(systemInfo));
        }

        public void Start()
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.OpenChatRequested += OnOpenChatRequested;
            Sync();
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.Equals(e.PropertyName, nameof(CallScreenViewModel.IsOpen), StringComparison.Ordinal))
            {
                Sync();
            }
        }

        private void OnOpenChatRequested(object sender, string jid)
        {
            Hide();
            _openChat(jid);
        }

        private void Sync()
        {
            if (_viewModel.IsOpen)
            {
                Show();
            }
            else
            {
                Hide();
            }
        }

        private void Show()
        {
            if (_popup == null)
            {
                _view = new LegacyCallView { DataContext = _viewModel };
                _popup = new Popup { Child = _view };
            }

            if (_popup.IsOpen)
            {
                return;
            }

            Fit();
            Window.Current.SizeChanged += OnWindowSizeChanged;
            _popup.IsOpen = true;

            // Best-effort when the process is still alive; Mobile Start/lock still needs
            // VoipCallCoordinator (see VoipIncomingCallWakeBridge).
            try
            {
                Window.Current.Activate();
            }
            catch
            {
            }
        }

        private void Hide()
        {
            if (_popup == null || !_popup.IsOpen)
            {
                return;
            }

            Window.Current.SizeChanged -= OnWindowSizeChanged;
            _popup.IsOpen = false;
        }

        private void OnWindowSizeChanged(object sender, WindowSizeChangedEventArgs e) => Fit();

        private void Fit()
        {
            if (_popup == null || _view == null)
            {
                return;
            }

            // Handset StatusBar (e.g. Unison brand strip) sits over Window.Bounds;
            // VisibleBounds keeps the call chrome below that chrome. Continuum/desktop
            // keep full-window bleed.
            Rect bounds;
            if (_systemInfo.IsMobile() && !_systemInfo.IsContinuum())
            {
                bounds = ApplicationView.GetForCurrentView().VisibleBounds;
            }
            else
            {
                bounds = Window.Current.Bounds;
            }

            _popup.HorizontalOffset = bounds.X;
            _popup.VerticalOffset = bounds.Y;
            _view.Width = bounds.Width;
            _view.Height = bounds.Height;
        }
    }
}
