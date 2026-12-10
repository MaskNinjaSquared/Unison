using System;
using System.ComponentModel;
using Unison.Core.ViewModels;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Unison.Uwp.Shell.WhatsAppLegacy.Controls
{
    /// <summary>
    /// Call screen body. PiP / ringing chrome lives in XAML VisualStates; code-behind
    /// only GoToStates, sizes the square dock keys, and forwards in-app PiP drag deltas.
    /// </summary>
    public sealed partial class LegacyCallView : UserControl
    {
        private const int KeyColumns = 3;
        /// <summary>Shorter than a full square key — Answer / Decline / Reply stay compact.</summary>
        private const double KeyHeightRatio = 0.48;
        /// <summary>
        /// Floor for glyph 26 + label gap 8 + label 13 (line heights) so keys never clip.
        /// Photo yields first when the window shrinks.
        /// </summary>
        private const double MinKeyHeight = 72;
        /// <summary>Wide windows: keys stop growing so no tall empty dark band appears.</summary>
        private const double MaxKeyHeight = 96;

        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private CallScreenViewModel _viewModel;
        private Size _size;

        /// <summary>Raised while the in-app PiP surface is dragged (Imgur CompactPip-style).</summary>
        public event EventHandler<Point> PipDragDelta;

        public LegacyCallView()
        {
            InitializeComponent();
            _clock.Tick += (s, e) => _viewModel?.RefreshClock();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            DataContextChanged += OnDataContextChanged;
        }

        private void RootLayout_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (_viewModel == null || !_viewModel.IsPip)
            {
                return;
            }

            Point delta = e.Delta.Translation;
            if (delta.X == 0 && delta.Y == 0)
            {
                return;
            }

            PipDragDelta?.Invoke(this, delta);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _clock.Start();
            ApplyVisualStates();
            ApplyDockLayout();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => _clock.Stop();

        private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            _viewModel = args.NewValue as CallScreenViewModel;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }

            ApplyVisualStates();
            ApplyDockLayout();
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CallScreenViewModel.IsPip) ||
                e.PropertyName == nameof(CallScreenViewModel.IsRinging) ||
                e.PropertyName == nameof(CallScreenViewModel.CanUsePip) ||
                string.IsNullOrEmpty(e.PropertyName))
            {
                ApplyVisualStates();
                ApplyDockLayout();
            }
        }

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            _size = e.NewSize;
            ApplyDockLayout();
        }

        private void ApplyVisualStates()
        {
            bool pip = _viewModel != null && _viewModel.IsPip;
            bool ringing = _viewModel != null && _viewModel.IsRinging;
            bool canPip = _viewModel != null && _viewModel.CanUsePip;

            VisualStateManager.GoToState(this, pip ? "PipCall" : "FullCall", false);
            VisualStateManager.GoToState(this, ringing ? "Ringing" : "Connected", false);
            VisualStateManager.GoToState(this, canPip && !pip ? "PipEntryAvailable" : "PipEntryHidden", false);
        }

        /// <summary>Sizes key rows + photo only in FullCall; PipCall fills via VisualState star row.</summary>
        private void ApplyDockLayout()
        {
            if (_viewModel != null && _viewModel.IsPip)
            {
                return;
            }

            double width = _size.Width;
            double height = _size.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            double padV = KeyDock.Margin.Top + KeyDock.Margin.Bottom;
            double keyWidth = Math.Floor((width - KeyDock.Margin.Left - KeyDock.Margin.Right) / KeyColumns);
            double keyHeight = Math.Floor(keyWidth * KeyHeightRatio);
            keyHeight = Math.Min(MaxKeyHeight, Math.Max(MinKeyHeight, keyHeight));

            KeyRowTop.Height = new GridLength(keyHeight);
            KeyRowBottom.Height = new GridLength(keyHeight);
            RingKeyRowTop.Height = new GridLength(keyHeight);
            RingKeyRowBottom.Height = new GridLength(keyHeight);

            double dock = (2 * keyHeight) + padV;
            PhotoArea.Height = Math.Max(0, Math.Min(width, height - dock));
        }
    }
}
