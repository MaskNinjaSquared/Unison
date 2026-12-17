using System;
using System.ComponentModel;
using Unison.Core.ViewModels;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.Shell.WhatsAppLegacy.Controls
{
    /// <summary>
    /// Call screen body. PiP / ringing / fullscreen-video chrome lives in XAML
    /// VisualStates; code-behind GoToStates, sizes dock keys, and drives
    /// <see cref="CallVideoChromeOverlay"/> for tap/hover auto-hide.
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
        private readonly CallVideoChromeOverlay _videoChrome = new CallVideoChromeOverlay();
        private CallScreenViewModel _viewModel;
        private Size _size;
        private bool _chromeBound;

        /// <summary>Raised while the in-app PiP surface is dragged (Imgur CompactPip-style).</summary>
        public event EventHandler<Point> PipDragDelta;

        /// <summary>Peer H.264 surface for <see cref="UwpCallVideoRenderer.Attach"/>.</summary>
        public MediaElement RemoteVideoElement => RemoteVideo;

        /// <summary>Local camera preview for <see cref="UwpCallVideoCapture"/>.</summary>
        public CaptureElement LocalPreviewElement => LocalPreview;

        public LegacyCallView()
        {
            InitializeComponent();
            _clock.Tick += (s, e) => _viewModel?.RefreshClock();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            DataContextChanged += OnDataContextChanged;
            if (RemoteVideoHost != null)
            {
                RemoteVideoHost.SizeChanged += (s, e) => ApplyRemoteVideoOrientation();
            }

            if (PhotoArea != null)
            {
                PhotoArea.SizeChanged += (s, e) => ApplyRemoteVideoOrientation();
            }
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
            EnsureChromeBound();
            _clock.Start();
            ApplyVisualStates();
            ApplyDockLayout();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _clock.Stop();
            _videoChrome.SetStageActive(false);
        }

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
                e.PropertyName == nameof(CallScreenViewModel.ShowRingVideoToggle) ||
                e.PropertyName == nameof(CallScreenViewModel.UsesFullscreenVideoChrome) ||
                e.PropertyName == nameof(CallScreenViewModel.IsSendingVideo) ||
                e.PropertyName == nameof(CallScreenViewModel.ShowsRemoteVideo) ||
                string.IsNullOrEmpty(e.PropertyName))
            {
                ApplyVisualStates();
                ApplyDockLayout();
            }

            if (e.PropertyName == nameof(CallScreenViewModel.PeerVideoOrientation) ||
                e.PropertyName == nameof(CallScreenViewModel.HasExplicitPeerVideoOrientation) ||
                e.PropertyName == nameof(CallScreenViewModel.ShowsRemoteVideo) ||
                string.IsNullOrEmpty(e.PropertyName))
            {
                ApplyRemoteVideoOrientation();
            }
        }

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            _size = e.NewSize;
            ApplyDockLayout();
        }

        private void EnsureChromeBound()
        {
            if (_chromeBound)
            {
                return;
            }

            _chromeBound = true;
            // Brand + call info + key dock fade together over the video stage.
            _videoChrome.Bind(PhotoArea, BrandBar, CallInfoBand, KeyDock);
        }

        private void ApplyVisualStates()
        {
            EnsureChromeBound();

            bool pip = _viewModel != null && _viewModel.IsPip;
            bool ringing = _viewModel != null && _viewModel.IsRinging;
            bool canPip = _viewModel != null && _viewModel.CanUsePip;
            bool videoStage = !pip &&
                _viewModel != null &&
                _viewModel.UsesFullscreenVideoChrome;

            string display = pip
                ? "PipCall"
                : (videoStage ? "FullCallVideo" : "FullCall");
            VisualStateManager.GoToState(this, display, false);
            VisualStateManager.GoToState(this, ringing ? "Ringing" : "Connected", false);
            VisualStateManager.GoToState(this, canPip && !pip ? "PipEntryAvailable" : "PipEntryHidden", false);

            _videoChrome.SetStageActive(videoStage);
            ApplyLocalPreviewLayout(videoStage);
            ApplyRemoteVideoOrientation();
        }

        /// <summary>
        /// Solo outbound camera fills the stage; with peer video the local feed stays a corner PiP.
        /// </summary>
        private void ApplyLocalPreviewLayout(bool videoStage)
        {
            if (LocalPreview == null)
            {
                return;
            }

            bool peer = _viewModel != null && _viewModel.ShowsRemoteVideo;
            if (videoStage && !peer)
            {
                LocalPreview.Width = double.NaN;
                LocalPreview.Height = double.NaN;
                LocalPreview.Margin = new Thickness(0);
                LocalPreview.HorizontalAlignment = HorizontalAlignment.Stretch;
                LocalPreview.VerticalAlignment = VerticalAlignment.Stretch;
            }
            else
            {
                LocalPreview.Width = 96;
                LocalPreview.Height = 128;
                LocalPreview.Margin = new Thickness(12);
                LocalPreview.HorizontalAlignment = HorizontalAlignment.Right;
                LocalPreview.VerticalAlignment = VerticalAlignment.Bottom;
            }
        }

        /// <summary>
        /// Unigram-style cover: peer RTP CVO / <c>device_orientation</c> (0..3 CW turns).
        /// Rotation must NOT depend on host aspect — that undid the turn past square.
        /// Until an explicit pose arrives, assume WA landscape buffers need −90°.
        /// </summary>
        private void ApplyRemoteVideoOrientation()
        {
            if (RemoteVideoRotate == null || RemoteVideo == null || RemoteVideoHost == null)
            {
                return;
            }

            int turns = _viewModel != null ? _viewModel.PeerVideoOrientation : 0;
            if (turns < 0 || turns > 3)
            {
                turns = 0;
            }

            bool explicitPose = _viewModel != null && _viewModel.HasExplicitPeerVideoOrientation;
            if (!explicitPose)
            {
                // Landscape-encoded portrait until RTP/stanza says otherwise.
                turns = 3;
            }

            // Prefer the full stage (PhotoArea / window). RemoteVideoHost can still report
            // the old square height for a frame after switching into FullCallVideo.
            double hostW = PhotoArea != null && PhotoArea.ActualWidth > 0
                ? PhotoArea.ActualWidth
                : RemoteVideoHost.ActualWidth;
            double hostH = PhotoArea != null && PhotoArea.ActualHeight > 0
                ? PhotoArea.ActualHeight
                : RemoteVideoHost.ActualHeight;
            if (_size.Width > 0 && _size.Height > 0 &&
                (_viewModel != null && _viewModel.UsesFullscreenVideoChrome))
            {
                hostW = _size.Width;
                hostH = _size.Height;
            }

            if (hostW <= 0 || hostH <= 0)
            {
                return;
            }

            bool swap = turns == 1 || turns == 3;
            RemoteVideoRotate.Angle = turns * 90;
            // Fill the pre-rotate box so after 0/90/180/270 the stage is covered edge-to-edge
            // (crop OK). UniformToFill alone was leaving letterbox on MSS/MediaElement.
            RemoteVideo.Stretch = Stretch.Fill;
            RemoteVideo.HorizontalAlignment = HorizontalAlignment.Center;
            RemoteVideo.VerticalAlignment = VerticalAlignment.Center;
            // Pre-rotate layout: after 90/270 the visual AABB is (Height, Width).
            RemoteVideo.Width = swap ? hostH : hostW;
            RemoteVideo.Height = swap ? hostW : hostH;
            RemoteVideoHost.Width = hostW;
            RemoteVideoHost.Height = hostH;
            RemoteVideoHost.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, hostW, hostH)
            };

            try
            {
                RemoteVideo.Play();
            }
            catch
            {
            }
        }

        /// <summary>Sizes key rows + photo; video stage pins PhotoArea to the window.</summary>
        private void ApplyDockLayout()
        {
            if (_viewModel != null && _viewModel.IsPip)
            {
                // FullCall / FullCallVideo pin PhotoArea to the big window; PiP must fill its own box.
                PhotoArea.Width = double.NaN;
                PhotoArea.Height = double.NaN;
                PhotoArea.HorizontalAlignment = HorizontalAlignment.Stretch;
                PhotoArea.VerticalAlignment = VerticalAlignment.Stretch;
                ApplyRemoteVideoOrientation();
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

            bool videoToggle = _viewModel != null && _viewModel.ShowRingVideoToggle;
            if (RingReplyButton != null)
            {
                if (videoToggle)
                {
                    Grid.SetColumn(RingReplyButton, 1);
                    Grid.SetColumnSpan(RingReplyButton, 1);
                }
                else
                {
                    Grid.SetColumn(RingReplyButton, 0);
                    Grid.SetColumnSpan(RingReplyButton, 2);
                }
            }

            bool videoStage = _viewModel != null && _viewModel.UsesFullscreenVideoChrome;
            if (videoStage)
            {
                // Pin to the window — Auto PhotoRow + NaN height was collapsing to a square band.
                PhotoArea.Width = width;
                PhotoArea.Height = height;
                PhotoArea.HorizontalAlignment = HorizontalAlignment.Stretch;
                PhotoArea.VerticalAlignment = VerticalAlignment.Stretch;
                ApplyRemoteVideoOrientation();
                return;
            }

            PhotoArea.Width = double.NaN;
            if (RemoteVideoHost != null)
            {
                RemoteVideoHost.Width = double.NaN;
                RemoteVideoHost.Height = double.NaN;
            }

            // Connected dock is always 2 rows; ringing keeps 2 rows (video | reply side by side).
            int dockRows = 2;
            double dock = (dockRows * keyHeight) + padV;
            PhotoArea.Height = Math.Max(0, Math.Min(width, height - dock));
        }
    }
}
