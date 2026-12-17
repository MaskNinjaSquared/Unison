// =============================================================================
// CallVideoChromeOverlay
//
// Fullscreen video-call chrome: brand bar + call info + key dock sit over the
// video. Tap shows them for 5s; tap again hides immediately. Inactive for
// ring / audio / PiP — chrome stays visible.
// =============================================================================
using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;

namespace Unison.Uwp.Shell.WhatsAppLegacy.Controls
{
    public sealed class CallVideoChromeOverlay
    {
        private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(5);

        private readonly DispatcherTimer _hideTimer;
        private UIElement _stage;
        private UIElement[] _parts = Array.Empty<UIElement>();
        private bool _stageActive;
        private bool _chromeVisible = true;

        public CallVideoChromeOverlay()
        {
            _hideTimer = new DispatcherTimer { Interval = HideAfter };
            _hideTimer.Tick += OnHideTick;
        }

        /// <summary>Raised when chrome opacity / hit-test should refresh.</summary>
        public event EventHandler Changed;

        public bool IsChromeVisible => !_stageActive || _chromeVisible;

        /// <summary>
        /// Hit-test surface (usually the photo / video area) and the chrome parts
        /// that fade (brand, call info, key dock).
        /// </summary>
        public void Bind(UIElement stage, params UIElement[] chromeParts)
        {
            DetachHandlers();

            _stage = stage;
            _parts = chromeParts ?? Array.Empty<UIElement>();
            if (_stage == null)
            {
                return;
            }

            _stage.Tapped += OnTapped;
            ApplyChromeVisuals();
        }

        /// <summary>
        /// True when the call shows fullscreen video (camera and/or remote) and
        /// chrome should auto-hide. False keeps brand + dock always on.
        /// </summary>
        public void SetStageActive(bool active)
        {
            if (_stageActive == active)
            {
                return;
            }

            _stageActive = active;
            _hideTimer.Stop();
            _chromeVisible = true;
            ApplyChromeVisuals();
            if (_stageActive)
            {
                ArmHide();
            }
        }

        public void Dispose()
        {
            _hideTimer.Stop();
            _hideTimer.Tick -= OnHideTick;
            DetachHandlers();
            _stage = null;
            _parts = Array.Empty<UIElement>();
        }

        private void DetachHandlers()
        {
            if (_stage != null)
            {
                _stage.Tapped -= OnTapped;
            }
        }

        private void OnTapped(object sender, TappedRoutedEventArgs e)
        {
            if (!_stageActive)
            {
                return;
            }

            if (_chromeVisible)
            {
                // Second tap: hide immediately.
                _hideTimer.Stop();
                _chromeVisible = false;
                ApplyChromeVisuals();
            }
            else
            {
                // First tap: show for 5s (timer starts on release / tap complete).
                _chromeVisible = true;
                ApplyChromeVisuals();
                ArmHide();
            }

            e.Handled = true;
        }

        private void OnHideTick(object sender, object e)
        {
            _hideTimer.Stop();
            if (!_stageActive || !_chromeVisible)
            {
                return;
            }

            _chromeVisible = false;
            ApplyChromeVisuals();
        }

        private void ArmHide()
        {
            _hideTimer.Stop();
            if (!_stageActive || !_chromeVisible)
            {
                return;
            }

            _hideTimer.Interval = HideAfter;
            _hideTimer.Start();
        }

        private void ApplyChromeVisuals()
        {
            bool show = IsChromeVisible;
            double opacity = show ? 1.0 : 0.0;
            foreach (UIElement part in _parts)
            {
                if (part == null)
                {
                    continue;
                }

                part.Opacity = opacity;
                part.IsHitTestVisible = show;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
