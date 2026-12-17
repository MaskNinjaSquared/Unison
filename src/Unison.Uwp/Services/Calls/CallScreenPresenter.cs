// =============================================================================
// CallScreenPresenter
//
// Handset: full-window Popup over the shell (VisibleBounds under StatusBar).
// Desktop / Continuum: dedicated ApplicationView (CreateNewView) so a resized
// main window does not hide or clip the call chrome.
// =============================================================================
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.ViewModels;
using Unison.Uwp.Shell.WhatsAppLegacy.Controls;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls.Primitives;

namespace Unison.Uwp.Services.Calls
{
    internal sealed class CallScreenPresenter : ICallScreenPresenter
    {
        private static readonly Size SecondaryCallSize = new Size(360, 640);
        private static readonly Size SystemPipSize = new Size(180, 320);
        /// <summary>
        /// In-app PiP floor (audio + video). Handset PiP grows with the screen but never
        /// below this; desktop secondary view resizes to exactly this.
        /// </summary>
        private static readonly Size InAppPipSize = new Size(168, 280);
        /// <summary>Handset PiP width as a share of the visible width (aspect kept from InAppPipSize).</summary>
        private const double InAppPipWidthShare = 0.45;
        private const double InAppPipMargin = 8;
        private static readonly TimeSpan ConsolidateTimeout = TimeSpan.FromSeconds(2);

        private readonly CallScreenViewModel _viewModel;
        private readonly Action<string> _openChat;
        private readonly ISystemInfoProvider _systemInfo;
        private readonly ICallService _calls;
        private readonly CallScreenUiHop _uiHop;
        private readonly UwpCallVideoRenderer _videoRenderer;
        private readonly IRuntimeDiagnostics _diagnostics;
        private int _sentVideoFrames;
        private int _droppedVideoFrames;

        private Popup _popup;
        private LegacyCallView _popupView;
        private UwpCallVideoCapture _videoCapture;
        private LegacyCallView _videoHost;
        private int _captureBusy;
        private bool _started;
        private int _mainViewId;
        private CoreDispatcher _mainDispatcher;
        private int _syncGeneration;

        private CoreApplicationView _callCoreView;
        private CoreDispatcher _callDispatcher;
        private LegacyCallView _secondaryView;
        private ApplicationView _callAppView;
        private int _callViewId;
        private bool _secondaryShown;
        /// <summary>True while we consolidate ourselves (call ended / fallback Popup).</summary>
        private bool _closingOurselves;
        private TaskCompletionSource<bool> _consolidatedTcs;
        private bool _inAppPip;
        private bool _systemPip;
        /// <summary>True after the user dragged the in-app PiP away from the default corner.</summary>
        private bool _inAppPipDragged;
        private double _inAppPipX;
        private double _inAppPipY;

        public CallScreenPresenter(
            CallScreenViewModel viewModel,
            Action<string> openChat,
            ISystemInfoProvider systemInfo,
            ICallService calls,
            CallScreenUiHop uiHop,
            UwpCallVideoRenderer videoRenderer = null,
            IRuntimeDiagnostics diagnostics = null)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _openChat = openChat ?? throw new ArgumentNullException(nameof(openChat));
            _systemInfo = systemInfo ?? throw new ArgumentNullException(nameof(systemInfo));
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
            _uiHop = uiHop ?? throw new ArgumentNullException(nameof(uiHop));
            _videoRenderer = videoRenderer;
            _diagnostics = diagnostics;
            if (_videoRenderer != null)
            {
                _videoRenderer.Log = NoteVideo;
            }
        }

        private void NoteVideo(string line) =>
            _diagnostics?.Write("call", "video", line);

        private bool UseSecondaryCallWindow =>
            !_systemInfo.IsMobile() || _systemInfo.IsContinuum();

        public void Start()
        {
            if (_started)
            {
                return;
            }

            _started = true;
            try
            {
                _mainDispatcher = Window.Current.Dispatcher;
                _mainViewId = ApplicationView.GetForCurrentView().Id;
            }
            catch
            {
                _mainViewId = 0;
            }

            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.OpenChatRequested += OnOpenChatRequested;
            _viewModel.PipToggleRequested += OnPipToggleRequested;
            Sync();
        }

        private void OnPipToggleRequested(object sender, EventArgs e) =>
            _ = TogglePipAsync();

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.Equals(e.PropertyName, nameof(CallScreenViewModel.IsSendingVideo), StringComparison.Ordinal) ||
                string.Equals(e.PropertyName, nameof(CallScreenViewModel.IsRinging), StringComparison.Ordinal) ||
                string.Equals(e.PropertyName, nameof(CallScreenViewModel.IsConnected), StringComparison.Ordinal) ||
                string.Equals(e.PropertyName, nameof(CallScreenViewModel.CanUseMediaControls), StringComparison.Ordinal) ||
                string.IsNullOrEmpty(e.PropertyName))
            {
                _ = SyncLocalVideoCaptureAsync();
            }

            if (!string.Equals(e.PropertyName, nameof(CallScreenViewModel.IsOpen), StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(e.PropertyName))
            {
                return;
            }

            // Apply may hop onto the secondary dispatcher; shell work stays on main.
            if (_mainDispatcher != null && !_mainDispatcher.HasThreadAccess)
            {
                _ = _mainDispatcher.RunAsync(CoreDispatcherPriority.Normal, Sync);
                return;
            }

            Sync();
        }

        private void OnOpenChatRequested(object sender, string jid)
        {
            _ = OpenChatOnMainAsync(jid);
        }

        private async Task OpenChatOnMainAsync(string jid)
        {
            await DismissSecondaryAsync().ConfigureAwait(true);
            await RunOnMainAsync(HidePopup).ConfigureAwait(true);

            if (_mainViewId != 0)
            {
                try
                {
                    await ApplicationViewSwitcher.SwitchAsync(_mainViewId).AsTask().ConfigureAwait(true);
                }
                catch
                {
                }
            }

            await RunOnMainAsync(() => _openChat(jid)).ConfigureAwait(true);
        }

        private void Sync()
        {
            int generation = ++_syncGeneration;
            if (_viewModel.IsOpen)
            {
                _ = ShowAsync(generation);
            }
            else
            {
                _ = HideAllAsync();
            }
        }

        private async Task ShowAsync(int generation)
        {
            if (UseSecondaryCallWindow)
            {
                bool shown = await TryShowSecondaryAsync().ConfigureAwait(true);
                if (generation != _syncGeneration || !_viewModel.IsOpen)
                {
                    return;
                }

                if (shown)
                {
                    await RunOnMainAsync(DetachPopupHost).ConfigureAwait(true);
                    return;
                }

                // Standalone failed — never leave a zombie call view when falling back.
                await DismissSecondaryAsync().ConfigureAwait(true);
            }

            if (generation != _syncGeneration || !_viewModel.IsOpen)
            {
                return;
            }

            await RunOnMainAsync(ShowPopup).ConfigureAwait(true);
        }

        private Task RunOnMainAsync(Action action)
        {
            if (action == null)
            {
                return Task.CompletedTask;
            }

            if (_mainDispatcher == null || _mainDispatcher.HasThreadAccess)
            {
                action();
                return Task.CompletedTask;
            }

            return _mainDispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action()).AsTask();
        }

        private async Task<bool> TryShowSecondaryAsync()
        {
            if (_secondaryShown && _callViewId != 0)
            {
                try
                {
                    return await ShowStandalonePreservingMainAsync(_callViewId).ConfigureAwait(true);
                }
                catch
                {
                    return false;
                }
            }

            try
            {
                // Clear Popup bindings on the main view before the secondary binds the VM.
                await RunOnMainAsync(DetachPopupHost).ConfigureAwait(true);

                if (_callCoreView == null)
                {
                    _callCoreView = CoreApplication.CreateNewView();
                }

                await _callCoreView.Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    PrepareSecondaryView).AsTask().ConfigureAwait(true);

                if (_callViewId == 0)
                {
                    return false;
                }

                bool shown = await ShowStandalonePreservingMainAsync(_callViewId).ConfigureAwait(true);
                _secondaryShown = shown;
                if (!shown)
                {
                    _uiHop.UseMain();
                }

                return shown;
            }
            catch
            {
                _uiHop.UseMain();
                return false;
            }
        }

        /// <summary>
        /// Show the call view without letting the shell shrink the main window.
        /// UseNone on both prefs (UseMinimum on the new view made fullscreen Unison
        /// collapse toward the call min size). Resize the call window only after it
        /// is shown, then restore the main bounds if the shell still touched them.
        /// </summary>
        private async Task<bool> ShowStandalonePreservingMainAsync(int callViewId)
        {
            Size mainSize = default(Size);
            bool haveMainSize = false;
            await RunOnMainAsync(() =>
            {
                try
                {
                    Rect bounds = Window.Current.Bounds;
                    mainSize = new Size(bounds.Width, bounds.Height);
                    haveMainSize = mainSize.Width > 0 && mainSize.Height > 0;
                }
                catch
                {
                }
            }).ConfigureAwait(true);

            bool shown;
            if (_mainViewId != 0)
            {
                // Must run from an ASTA; prefer main so the shell treats it as the anchor.
                shown = await ShowStandaloneOnMainAsync(
                    callViewId,
                    ViewSizePreference.UseNone,
                    _mainViewId,
                    ViewSizePreference.UseNone).ConfigureAwait(true);
            }
            else
            {
                shown = await ApplicationViewSwitcher
                    .TryShowAsStandaloneAsync(callViewId)
                    .AsTask()
                    .ConfigureAwait(true);
            }

            if (!shown)
            {
                return false;
            }

            await ResizeSecondaryCallWindowAsync().ConfigureAwait(true);

            if (haveMainSize)
            {
                await RunOnMainAsync(() => RestoreMainSizeIfShrunk(mainSize)).ConfigureAwait(true);
            }

            return true;
        }

        private Task<bool> ShowStandaloneOnMainAsync(
            int callViewId,
            ViewSizePreference callPref,
            int mainViewId,
            ViewSizePreference mainPref)
        {
            if (_mainDispatcher == null || _mainDispatcher.HasThreadAccess)
            {
                return ApplicationViewSwitcher
                    .TryShowAsStandaloneAsync(callViewId, callPref, mainViewId, mainPref)
                    .AsTask();
            }

            var tcs = new TaskCompletionSource<bool>();
            _ = _mainDispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    _ = ApplicationViewSwitcher
                        .TryShowAsStandaloneAsync(callViewId, callPref, mainViewId, mainPref)
                        .AsTask()
                        .ContinueWith(task =>
                        {
                            if (task.IsFaulted)
                            {
                                tcs.TrySetException(
                                    task.Exception != null
                                        ? task.Exception.GetBaseException()
                                        : new InvalidOperationException("standalone show failed"));
                            }
                            else
                            {
                                tcs.TrySetResult(task.Status == TaskStatus.RanToCompletion && task.Result);
                            }
                        });
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        private async Task ResizeSecondaryCallWindowAsync()
        {
            CoreDispatcher dispatcher = _callDispatcher;
            if (dispatcher == null)
            {
                return;
            }

            try
            {
                await dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () =>
                    {
                        try
                        {
                            ApplicationView view = ApplicationView.GetForCurrentView();
                            view.SetPreferredMinSize(new Size(320, 480));
                            view.TryResizeView(SecondaryCallSize);
                        }
                        catch
                        {
                        }
                    }).AsTask().ConfigureAwait(true);
            }
            catch
            {
            }
        }

        private static void RestoreMainSizeIfShrunk(Size previous)
        {
            try
            {
                Rect bounds = Window.Current.Bounds;
                if (Math.Abs(bounds.Width - previous.Width) < 2 &&
                    Math.Abs(bounds.Height - previous.Height) < 2)
                {
                    return;
                }

                ApplicationView.GetForCurrentView().TryResizeView(previous);
            }
            catch
            {
            }
        }

        private void PrepareSecondaryView()
        {
            _callDispatcher = Window.Current.Dispatcher;
            // Popup was detached on the main dispatcher before CreateNewView work.

            if (_secondaryView == null)
            {
                _secondaryView = new LegacyCallView { DataContext = _viewModel };
            }
            else
            {
                _secondaryView.DataContext = _viewModel;
            }

            AttachVideoHost(_secondaryView);
            Window.Current.Content = _secondaryView;
            Window.Current.Activate();
            // Apply/PropertyChanged must hop here or secondary Binding COM handlers throw.
            _uiHop.UseHost(_callDispatcher);

            ApplicationView appView = ApplicationView.GetForCurrentView();
            _callAppView = appView;
            appView.Title = "Call";
            appView.Consolidated -= OnCallViewConsolidated;
            appView.Consolidated += OnCallViewConsolidated;
            // Do not SetPreferredMinSize / TryResizeView here — before Standalone that
            // preference leaks into how the shell sizes the anchor (main) window.
            _callViewId = appView.Id;
        }

        private async void OnCallViewConsolidated(ApplicationView sender, ApplicationViewConsolidatedEventArgs args)
        {
            sender.Consolidated -= OnCallViewConsolidated;
            bool selfClose = _closingOurselves;
            TaskCompletionSource<bool> tcs = _consolidatedTcs;
            ClearSecondaryState();
            tcs?.TrySetResult(true);

            // User closed the call window (X) — hang up so ActiveCall does not block new rings.
            if (selfClose)
            {
                return;
            }

            if (_viewModel.IsOpen)
            {
                try
                {
                    await _calls.EndActiveCallAsync().ConfigureAwait(true);
                }
                catch
                {
                }
            }
        }

        private async Task HideAllAsync()
        {
            await ExitPipAsync().ConfigureAwait(true);
            await DismissSecondaryAsync().ConfigureAwait(true);
            await RunOnMainAsync(HidePopup).ConfigureAwait(true);
        }

        private async Task TogglePipAsync()
        {
            if (!_viewModel.IsOpen)
            {
                return;
            }

            // PC / Continuum secondary view: real CompactOverlay when the shell supports it.
            if (_secondaryShown && await TryToggleSystemPipAsync().ConfigureAwait(true))
            {
                return;
            }

            // Mobile (and Popup fallback): in-app floating mini call over the shell.
            ToggleInAppPip();
        }

        private async Task<bool> TryToggleSystemPipAsync()
        {
            CoreDispatcher dispatcher = _callDispatcher;
            if (dispatcher == null)
            {
                return false;
            }

            bool entered = false;
            bool supported = false;
            try
            {
                await dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () =>
                    {
                        try
                        {
                            ApplicationView view = ApplicationView.GetForCurrentView();
                            supported = view.IsViewModeSupported(ApplicationViewMode.CompactOverlay);
                        }
                        catch
                        {
                            supported = false;
                        }
                    }).AsTask().ConfigureAwait(true);
            }
            catch
            {
                return false;
            }

            if (!supported)
            {
                return false;
            }

            if (_systemPip)
            {
                try
                {
                    await dispatcher.RunAsync(
                        CoreDispatcherPriority.Normal,
                        () =>
                        {
                            _ = ApplicationView.GetForCurrentView()
                                .TryEnterViewModeAsync(ApplicationViewMode.Default);
                        }).AsTask().ConfigureAwait(true);
                }
                catch
                {
                }

                _systemPip = false;
                _viewModel.SetPipMode(false);
                await ResizeSecondaryCallWindowAsync().ConfigureAwait(true);
                return true;
            }

            try
            {
                var tcs = new TaskCompletionSource<bool>();
                await dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () =>
                    {
                        try
                        {
                            ViewModePreferences prefs =
                                ViewModePreferences.CreateDefault(ApplicationViewMode.CompactOverlay);
                            prefs.CustomSize = SystemPipSize;
                            _ = ApplicationView.GetForCurrentView()
                                .TryEnterViewModeAsync(ApplicationViewMode.CompactOverlay, prefs)
                                .AsTask()
                                .ContinueWith(task =>
                                {
                                    tcs.TrySetResult(
                                        task.Status == TaskStatus.RanToCompletion && task.Result);
                                });
                        }
                        catch (Exception ex)
                        {
                            tcs.TrySetException(ex);
                        }
                    }).AsTask().ConfigureAwait(true);

                entered = await tcs.Task.ConfigureAwait(true);
            }
            catch
            {
                entered = false;
            }

            if (!entered)
            {
                return false;
            }

            _systemPip = true;
            _inAppPip = false;
            _viewModel.SetPipMode(true);
            return true;
        }

        private void ToggleInAppPip()
        {
            _inAppPip = !_inAppPip;
            if (_inAppPip)
            {
                _systemPip = false;
                // Fresh PiP always starts bottom-right (Imgur resets transform on show).
                _inAppPipDragged = false;
            }
            else
            {
                _inAppPipDragged = false;
            }

            _viewModel.SetPipMode(_inAppPip);
            if (_secondaryShown)
            {
                _ = ResizeSecondaryForInAppPipAsync(_inAppPip);
            }
            else
            {
                _ = RunOnMainAsync(Fit);
            }
        }

        private async Task ResizeSecondaryForInAppPipAsync(bool pip)
        {
            CoreDispatcher dispatcher = _callDispatcher;
            if (dispatcher == null)
            {
                return;
            }

            try
            {
                await dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () =>
                    {
                        try
                        {
                            ApplicationView view = ApplicationView.GetForCurrentView();
                            view.TryResizeView(pip ? InAppPipSize : SecondaryCallSize);
                        }
                        catch
                        {
                        }
                    }).AsTask().ConfigureAwait(true);
            }
            catch
            {
            }
        }

        private async Task ExitPipAsync()
        {
            if (_systemPip)
            {
                CoreDispatcher dispatcher = _callDispatcher;
                if (dispatcher != null)
                {
                    try
                    {
                        await dispatcher.RunAsync(
                            CoreDispatcherPriority.Normal,
                            () =>
                            {
                                try
                                {
                                    _ = ApplicationView.GetForCurrentView()
                                        .TryEnterViewModeAsync(ApplicationViewMode.Default);
                                }
                                catch
                                {
                                }
                            }).AsTask().ConfigureAwait(true);
                    }
                    catch
                    {
                    }
                }

                _systemPip = false;
            }

            _inAppPip = false;
            _inAppPipDragged = false;
            _viewModel.SetPipMode(false);
        }

        /// <summary>
        /// Consolidate the secondary call view and wait for Consolidated.
        /// Does not end the call (façade already cleared, or Popup fallback).
        /// </summary>
        private async Task DismissSecondaryAsync()
        {
            if (_callViewId == 0 && _callCoreView == null && _callAppView == null)
            {
                _uiHop.UseMain();
                return;
            }

            _closingOurselves = true;
            _secondaryShown = false;
            var tcs = new TaskCompletionSource<bool>();
            _consolidatedTcs = tcs;

            CoreDispatcher dispatcher = _callDispatcher;
            ApplicationView appView = _callAppView;
            bool consolidated = false;
            try
            {
                if (dispatcher != null)
                {
                    try
                    {
                        await dispatcher.RunAsync(
                            CoreDispatcherPriority.Normal,
                            () =>
                            {
                                try
                                {
                                    if (_secondaryView != null)
                                    {
                                        _secondaryView.DataContext = null;
                                    }

                                    ApplicationView view = appView ?? ApplicationView.GetForCurrentView();
                                    // Keep Consolidated subscribed — OnCallViewConsolidated clears state.
                                    _ = view.TryConsolidateAsync();
                                }
                                catch
                                {
                                    tcs.TrySetResult(false);
                                }
                            }).AsTask().ConfigureAwait(true);
                    }
                    catch
                    {
                        tcs.TrySetResult(false);
                    }

                    Task finished = await Task.WhenAny(tcs.Task, Task.Delay(ConsolidateTimeout))
                        .ConfigureAwait(true);
                    consolidated = ReferenceEquals(finished, tcs.Task) && tcs.Task.Status == TaskStatus.RanToCompletion &&
                                   tcs.Task.Result;
                }
            }
            finally
            {
                _consolidatedTcs = null;
                _uiHop.UseMain();
                if (consolidated)
                {
                    _closingOurselves = false;
                }
                else
                {
                    // Timed out: do not unsubscribe — a zombie X must still EndActiveCall.
                    _callViewId = 0;
                    _callCoreView = null;
                    _secondaryView = null;
                    _callDispatcher = null;
                    _closingOurselves = false;
                }
            }
        }

        private void ClearSecondaryState()
        {
            if (_callAppView != null)
            {
                try
                {
                    _callAppView.Consolidated -= OnCallViewConsolidated;
                }
                catch
                {
                }
            }

            if (_secondaryView != null)
            {
                try
                {
                    _secondaryView.DataContext = null;
                }
                catch
                {
                }
            }

            if (_secondaryView != null && ReferenceEquals(_videoHost, _secondaryView))
            {
                DetachVideoHost();
            }

            _secondaryShown = false;
            _callViewId = 0;
            _callDispatcher = null;
            _secondaryView = null;
            _callAppView = null;
            _callCoreView = null;
            _uiHop.UseMain();
        }

        /// <summary>Drop Popup bindings so only the secondary view owns the VM.</summary>
        private void DetachPopupHost()
        {
            if (_popupView != null)
            {
                if (ReferenceEquals(_videoHost, _popupView))
                {
                    DetachVideoHost();
                }

                _popupView.DataContext = null;
            }

            HidePopup();
        }

        private void AttachVideoHost(LegacyCallView view)
        {
            if (view == null)
            {
                return;
            }

            _videoHost = view;
            if (_videoRenderer != null && view.RemoteVideoElement != null)
            {
                _videoRenderer.Attach(view.RemoteVideoElement);
            }

            _ = SyncLocalVideoCaptureAsync();
        }

        private void DetachVideoHost()
        {
            _ = StopLocalVideoCaptureAsync();
            if (_videoRenderer != null)
            {
                _videoRenderer.Detach();
            }

            _videoHost = null;
        }

        private async Task SyncLocalVideoCaptureAsync()
        {
            if (!_viewModel.IsOpen || !_viewModel.IsSendingVideo)
            {
                await StopLocalVideoCaptureAsync().ConfigureAwait(true);
                return;
            }

            // Ringing only mirrors the answer-with-video preference — open the camera after answer.
            if (_viewModel.IsRinging)
            {
                NoteVideo("capture deferred — still ringing");
                return;
            }

            LegacyCallView host = _videoHost;
            if (host == null || host.LocalPreviewElement == null)
            {
                NoteVideo("capture waiting — no video host");
                return;
            }

            // CaptureElement / MediaCapture preview are view-affine (secondary call window).
            CoreDispatcher dispatcher = host.Dispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                await dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () => _ = SyncLocalVideoCaptureAsync());
                return;
            }

            if (Interlocked.Exchange(ref _captureBusy, 1) != 0)
            {
                return;
            }

            try
            {
                if (_videoCapture == null)
                {
                    _videoCapture = new UwpCallVideoCapture();
                    _videoCapture.SampleReady += OnCaptureSampleReady;
                }

                if (_videoCapture.IsRunning)
                {
                    return;
                }

                NoteVideo("capture starting");
                Interlocked.Exchange(ref _sentVideoFrames, 0);
                Interlocked.Exchange(ref _droppedVideoFrames, 0);
                await _videoCapture.StartAsync(frontCamera: true, host.LocalPreviewElement)
                    .ConfigureAwait(true);
                NoteVideo("capture started");
            }
            catch (Exception ex)
            {
                // Camera / encode may be unavailable on the device; audio call continues.
                // Keep IsSendingVideo; only tear down the capture so a later toggle can retry.
                int hr = ex.HResult;
                _diagnostics?.RecordException(
                    "call",
                    "video capture start failed hr=0x" + hr.ToString("X8"),
                    ex);
                await StopLocalVideoCaptureAsync().ConfigureAwait(true);
            }
            finally
            {
                Interlocked.Exchange(ref _captureBusy, 0);
            }
        }

        private async Task StopLocalVideoCaptureAsync()
        {
            UwpCallVideoCapture capture = _videoCapture;
            if (capture == null)
            {
                return;
            }

            try
            {
                capture.SampleReady -= OnCaptureSampleReady;
                await capture.StopAsync().ConfigureAwait(true);
            }
            catch
            {
            }

            try
            {
                capture.Dispose();
            }
            catch
            {
            }

            _videoCapture = null;
        }

        private void OnCaptureSampleReady(byte[] annexB, bool keyframe, long timeHns, long durationHns)
        {
            if (annexB == null || annexB.Length == 0)
            {
                return;
            }

            // MF durations are 100-ns units (== TimeSpan ticks).
            TimeSpan duration = durationHns > 0
                ? TimeSpan.FromTicks(durationHns)
                : TimeSpan.FromMilliseconds(66);
            if (_calls.TrySendVideoFrame(annexB, duration))
            {
                int sent = Interlocked.Increment(ref _sentVideoFrames);
                if (sent == 1 || sent % 300 == 0)
                {
                    NoteVideo("capture sent frames=" + sent + " key=" + keyframe + " bytes=" + annexB.Length);
                }

                return;
            }

            int dropped = Interlocked.Increment(ref _droppedVideoFrames);
            if (dropped == 1 || dropped % 300 == 0)
            {
                NoteVideo("capture frame not sent (send gated or no relay) dropped=" + dropped);
            }
        }

        private void ShowPopup()
        {
            _uiHop.UseMain();

            if (_popup == null)
            {
                _popupView = new LegacyCallView();
                _popupView.PipDragDelta += OnPopupPipDragDelta;
                _popup = new Popup { Child = _popupView };
            }

            _popupView.DataContext = _viewModel;
            AttachVideoHost(_popupView);

            if (_popup.IsOpen)
            {
                return;
            }

            Fit();
            Window.Current.SizeChanged += OnWindowSizeChanged;
            try
            {
                ApplicationView.GetForCurrentView().VisibleBoundsChanged += OnVisibleBoundsChanged;
            }
            catch
            {
            }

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

        private void HidePopup()
        {
            if (_popupView != null)
            {
                if (ReferenceEquals(_videoHost, _popupView))
                {
                    DetachVideoHost();
                }

                _popupView.DataContext = null;
            }

            if (_popup == null || !_popup.IsOpen)
            {
                try
                {
                    ApplicationView.GetForCurrentView().VisibleBoundsChanged -= OnVisibleBoundsChanged;
                }
                catch
                {
                }

                return;
            }

            Window.Current.SizeChanged -= OnWindowSizeChanged;
            try
            {
                ApplicationView.GetForCurrentView().VisibleBoundsChanged -= OnVisibleBoundsChanged;
            }
            catch
            {
            }

            _popup.IsOpen = false;
        }

        private void OnWindowSizeChanged(object sender, WindowSizeChangedEventArgs e) => Fit();

        private void OnVisibleBoundsChanged(ApplicationView sender, object args) => Fit();

        private void Fit()
        {
            if (_popup == null || _popupView == null)
            {
                return;
            }

            // Handset: sit below StatusBar. VisibleBounds alone is not enough when the
            // bar overlays content (OccludedRect still covers the brand/accent strip).
            // Continuum/desktop keep full-window bleed when falling back to Popup.
            Rect full;
            if (_systemInfo.IsMobile() && !_systemInfo.IsContinuum())
            {
                full = ResolveHandsetCallBounds();
            }
            else
            {
                full = Window.Current.Bounds;
            }

            Rect bounds = full;
            if (_inAppPip)
            {
                bounds = ResolveInAppPipBounds(full);
            }

            _popup.HorizontalOffset = bounds.X;
            _popup.VerticalOffset = bounds.Y;
            _popupView.Width = bounds.Width;
            _popupView.Height = bounds.Height;
        }

        private void OnPopupPipDragDelta(object sender, Point delta)
        {
            if (!_inAppPip || _popup == null || _popupView == null)
            {
                return;
            }

            _inAppPipDragged = true;
            _inAppPipX = _popup.HorizontalOffset + delta.X;
            _inAppPipY = _popup.VerticalOffset + delta.Y;
            Fit();
        }

        private Rect ResolveInAppPipBounds(Rect full)
        {
            Size size = ResolveInAppPipSize(full);
            double w = size.Width;
            double h = size.Height;
            double minX = full.X + InAppPipMargin;
            double minY = full.Y + InAppPipMargin;
            double maxX = full.X + full.Width - w - InAppPipMargin;
            double maxY = full.Y + full.Height - h - InAppPipMargin;
            if (maxX < minX)
            {
                maxX = minX;
            }

            if (maxY < minY)
            {
                maxY = minY;
            }

            double x = _inAppPipDragged ? _inAppPipX : maxX;
            double y = _inAppPipDragged ? _inAppPipY : maxY;
            x = Math.Max(minX, Math.Min(maxX, x));
            y = Math.Max(minY, Math.Min(maxY, y));
            _inAppPipX = x;
            _inAppPipY = y;
            return new Rect(x, y, w, h);
        }

        /// <summary>
        /// Scales with the visible width, keeps the InAppPipSize aspect, fits inside the
        /// margins when there is room, and never goes below InAppPipSize.
        /// </summary>
        private static Size ResolveInAppPipSize(Rect full)
        {
            double aspect = InAppPipSize.Height / InAppPipSize.Width;
            double w = full.Width * InAppPipWidthShare;
            double maxW = full.Width - (2 * InAppPipMargin);
            double maxH = full.Height - (2 * InAppPipMargin);
            if (maxW > 0 && w > maxW)
            {
                w = maxW;
            }

            if (maxH > 0 && w * aspect > maxH)
            {
                w = maxH / aspect;
            }

            if (w < InAppPipSize.Width)
            {
                w = InAppPipSize.Width;
            }

            return new Size(Math.Round(w), Math.Round(w * aspect));
        }

        private static Rect ResolveHandsetCallBounds()
        {
            Rect bounds = ApplicationView.GetForCurrentView().VisibleBounds;
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
                {
                    return bounds;
                }

                Rect occluded = StatusBar.GetForCurrentView().OccludedRect;
                if (occluded.Height <= 0)
                {
                    return bounds;
                }

                double top = Math.Max(bounds.Y, occluded.Y + occluded.Height);
                double height = Math.Max(0, bounds.Bottom - top);
                return new Rect(bounds.X, top, bounds.Width, height);
            }
            catch
            {
                return bounds;
            }
        }
    }
}
