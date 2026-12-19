using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Factories;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Chats;
using Unison.Core.Mappers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Core.ViewModels;
using Unison.Uwp.Client;
using Unison.Uwp.Helpers;
using Unison.Uwp.Services;
using Unison.WhatsAppClient.Helpers;
using Unison.Uwp.Services.WhatsApp;
using IChatDetailSurface = Unison.Uwp.UI.Views.IChatDetailSurface;
using Unison.Uwp.UI.Controls;
using Unison.Uwp.UI.Helpers;
using Unison.Uwp.UI.Views;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.Shell.WhatsAppLegacy.Views
{
    public sealed partial class ChatDetailView : UserControl, IChatDetailSurface
    {
        private ChatItem _activeChat;
        private ObservableCollection<ChatMessageViewModel> _messages;
        private readonly bool _isWindowsMobile;
        private readonly MessageBubbleContextGestureGate _bubbleContextGate =
            new MessageBubbleContextGestureGate();
        public event EventHandler BackRequested;
        private Storyboard _chatDetailInfoSlideStoryboard;
        private bool _chatDetailInfoPaneShown;

        /// <summary>
        /// x:Load gate for the info host. Stays true after <see cref="ChatDetailViewModel.IsChatDetailInfoOpen"/>
        /// flips false so the close slide can finish and the docked column can collapse.
        /// </summary>
        public static readonly DependencyProperty IsChatDetailInfoHostLoadedProperty =
            DependencyProperty.Register(
                nameof(IsChatDetailInfoHostLoaded),
                typeof(bool),
                typeof(ChatDetailView),
                new PropertyMetadata(false));

        public bool IsChatDetailInfoHostLoaded
        {
            get { return (bool)GetValue(IsChatDetailInfoHostLoadedProperty); }
            private set { SetValue(IsChatDetailInfoHostLoadedProperty, value); }
        }

        private bool _chatBackgroundPickerPaneShown;

        /// <summary>
        /// x:Load gate for the conversation-theme pane. Same docked/fullscreen column rules
        /// as ChatDetailInfo; unload waits until close finishes.
        /// </summary>
        public static readonly DependencyProperty IsChatBackgroundPickerHostLoadedProperty =
            DependencyProperty.Register(
                nameof(IsChatBackgroundPickerHostLoaded),
                typeof(bool),
                typeof(ChatDetailView),
                new PropertyMetadata(false));

        public bool IsChatBackgroundPickerHostLoaded
        {
            get { return (bool)GetValue(IsChatBackgroundPickerHostLoadedProperty); }
            private set { SetValue(IsChatBackgroundPickerHostLoadedProperty, value); }
        }

        private Point? _pendingMicFlyOrigin;
        private bool _micFlyRunning;
        private IDisposable _backgroundPickerBack;

        /// <summary>
        /// DI ViewModel owns composer, pin, audio prepare, presence watch, and timeline VMs.
        /// List chrome / MediaElement / Storyboards stay in code-behind.
        /// Loaded → InitializeAsync; Unloaded → UninitializeAsync.
        /// </summary>
        public ChatDetailViewModel ViewModel { get; private set; }

        private readonly IStringResources _strings;
        private readonly IChatMessageVmFactory _messageFactory;

        /// <summary>
        /// The conversation as a whole: which one is on screen for the notification suppressor,
        /// and the list strip when the timeline turns out to know something newer than the row.
        /// </summary>
        private IChatService ChatsFacade => App.Services?.GetService<IChatService>();

        /// <summary>The chat list, for finding the row an alias JID belongs to.</summary>
        private IChatStateStore ChatState => App.Services?.GetService<IChatStateStore>();

        /// <summary>Labels for a header or an author line that the row itself does not carry.</summary>
        private IContactService Contacts => App.Services?.GetService<IContactService>();

        /// <summary>
        /// Which JIDs are the same person. The timeline compares the chat it is showing against the
        /// one an event names, and those two can arrive as a PN and a LID for the same contact.
        /// </summary>
        private IJidResolver Jids => App.Services?.GetService<IJidResolver>();

        /// <summary>
        /// Where message-shaped news comes from. The client above is still here for the UWP-only
        /// helpers, but anything the domain has a word for is asked of the facade.
        /// </summary>
        private IMessageService MessagesFacade =>
            App.Services?.GetService(typeof(IMessageService)) as IMessageService;

        /// <summary>
        /// Bound conversation. Not <c>ActiveChatGrid.Visibility</c>: on Mobile Minimal the
        /// detail host stays Collapsed until NarrowDetail, and a Collapsed ancestor must
        /// not make a successful Prepare look like a failed open.
        /// </summary>
        public bool HasActiveChat => _activeChat != null;

        /// <inheritdoc />
        public bool PreferFastTimelineLoad { get; set; }

        private ScrollViewer _scrollViewer;
        private bool _isSyncingFromService = false;
        private bool _syncRequestedAgain = false;
        private DateTime _suppressLoadMoreUntilUtc = DateTime.MinValue;
        private bool _isLoadingMoreFromScroll;
        /// <summary>Throttle visible group-author avatar hydrate while scrolling.</summary>
        private DateTime _lastVisibleAvatarRequestUtc = DateTime.MinValue;
        private bool _messageListCacheLengthApplied;
        /// <summary>After an outgoing send, keep snapping to the true bottom until the bubble lands.</summary>
        private DateTime _stickToBottomUntilUtc = DateTime.MinValue;
        private CancellationTokenSource _chatLoadCts;
        private bool _serviceEventsAttached;
        private bool _viewModelEventsAttached;
        private ChatMessageViewModel _displayedPinnedMessage;
        private List<ChatMessageViewModel> _activePinnedMessages = new List<ChatMessageViewModel>();
        private int _displayedPinnedIndex;
        /// <summary>Lazy camera overlay — not in XAML so Creators/Mobile chat open skips CaptureElement.</summary>
        private DispatcherTimer _dateSeparatorTimer;
        private DateTime _dateSeparatorTimerDay;
        private bool _cancelRecordingAnimating;

        /// <summary>Transient target of quote-tap flash; cleared after a short delay.</summary>
        private ChatMessageViewModel _highlightedMessage;
        private int _highlightGeneration;

        /// <summary>Cancels in-flight Storyboard sequences when presence watch restarts.</summary>
        private CancellationTokenSource _presenceAnimationCts;

        /// <summary>Adaptive layout group, watched to lower the attachment bar when it widens.</summary>
        private VisualStateGroup _layoutStates;

        /// <summary>
        /// Whether the narrow-layout attachment bar is up. Kept here rather than on the view model
        /// because it is the position of a menu and nothing else - the wide layout does the same
        /// job with a flyout that no one outside the markup knows about, and this should cost the
        /// same. The six commands it invokes are the part that belongs to the view model.
        /// </summary>
        private bool _attachMenuOpen;

        private LegacyImageViewerView _imageViewerCache;
        private VideoViewerView _videoViewerCache;
        private FrameworkElement _attachMenuBarCache;
        private FrameworkElement _reactionDockCache;
        private FrameworkElement _infoPaneCache;

        private async Task YieldForDeferredLoadAsync()
        {
            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => { });
        }

        private LegacyImageViewerView EnsureImageViewer()
        {
            if (ViewModel != null)
            {
                ViewModel.IsImageViewerOpen = true;
            }

            Bindings.Update();
            if (_imageViewerCache != null)
            {
                return _imageViewerCache;
            }

            _imageViewerCache = ImageViewerOverlay
                ?? FindName("ImageViewerOverlay") as LegacyImageViewerView;
            return _imageViewerCache;
        }

        private void UnloadImageViewerIfNeeded()
        {
            if (ViewModel == null)
            {
                return;
            }

            ViewModel.IsImageViewerOpen = false;
            _imageViewerCache = null;
            Bindings.Update();
        }

        private VideoViewerView EnsureVideoViewer()
        {
            if (ViewModel != null)
            {
                ViewModel.IsVideoViewerOpen = true;
            }

            Bindings.Update();
            if (_videoViewerCache != null)
            {
                return _videoViewerCache;
            }

            _videoViewerCache = VideoViewerOverlay ?? FindName("VideoViewerOverlay") as VideoViewerView;
            return _videoViewerCache;
        }

        private void UnloadVideoViewerIfNeeded()
        {
            if (ViewModel == null)
            {
                return;
            }

            ViewModel.IsVideoViewerOpen = false;
            _videoViewerCache = null;
            Bindings.Update();
        }



        /// <summary>The slide in flight, kept so a fast second tap can cut the first one short.</summary>
        private Storyboard _attachMenuStoryboard;

        private bool _reactionEmojiDockOpen;
        private Storyboard _reactionEmojiDockStoryboard;
        private ChatMessage _reactionPickTarget;

        public ChatDetailView()
        {
            _strings = App.Services?.GetService<IStringResources>();
            _messageFactory = App.Services?.GetService<IChatMessageVmFactory>() ?? new ChatMessageVmFactory();

            if (App.Services != null)
            {
                ViewModel = App.Services.GetRequiredService<ChatDetailViewModel>();
                DataContext = ViewModel;
                _isWindowsMobile = App.Services.GetRequiredService<ISystemInfoProvider>().IsMobile();
            }

            _messages = ViewModel != null
                ? ViewModel.Messages
                : new ObservableCollection<ChatMessageViewModel>();

            this.InitializeComponent();
            MessageListView.ItemsSource = _messages;
            MessageListView.Loaded += MessageListView_Loaded;
            this.Loaded += ChatDetailView_Loaded;
            this.Unloaded += ChatDetailView_Unloaded;
            this.SizeChanged += ChatDetailView_SizeChanged;
            if (MicButton != null)
            {
                MicButton.Click += MicButton_ClickCaptureFlyOrigin;
            }
        }

        private void ChatDetailView_Loaded(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null)
            {
                AttachViewModelEvents();
                _ = ViewModel.InitializeAsync();
            }

            var messages = MessagesFacade;
            if (!_serviceEventsAttached && messages != null)
            {
                messages.ChatMessagesChanged += MessageService_ChatMessagesChanged;
                _serviceEventsAttached = true;
            }

            ApplyChatDetailInfoPane();
            HookLayoutStateChanges();
            StartDateSeparatorTimer();
            ApplyLegacyComposerChrome();
            ViewModel?.AttachAudioPlaybackUi(AudioPlayer);
            // Legacy has no dual-pane chat list beside detail — back is always on.
            UpdateChatBackButtonsVisibility();
        }

        /// <summary>
        /// WhatsApp Legacy: themed mic/send/attach glyphs. Composer height grows like Unison
        /// (XAML MinHeight/MaxHeight + Wrap) — do not lock the host to a fixed 54px strip.
        /// </summary>
        private void ApplyLegacyComposerChrome()
        {
            try
            {
                // Let the host grow with the TextBox (Unigram-style). A fixed Height here was
                // clipping multi-line input and forcing MaxHeight=40 / NoWrap on MessageInput.
                if (ComposerHost != null)
                {
                    ComposerHost.ClearValue(FrameworkElement.HeightProperty);
                    ComposerHost.ClearValue(FrameworkElement.MaxHeightProperty);
                    ComposerHost.MinHeight = 54;
                }

                var bar = ComposerHost?.Parent as FrameworkElement;
                if (bar != null)
                {
                    bar.ClearValue(FrameworkElement.HeightProperty);
                    bar.ClearValue(FrameworkElement.MinHeightProperty);
                    bar.ClearValue(FrameworkElement.MaxHeightProperty);
                }

                if (AttachMenuBar != null)
                {
                    AttachMenuBar.Background = ResolveLegacyBrush(
                        "LegacyCommandBarBackgroundBrush",
                        Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F));
                }

                ApplyLegacyBackButton(BackButton);
                ApplyLegacyBackButton(EmptyBackButton);

                if (ComposerHost?.Children != null)
                {
                    foreach (var child in ComposerHost.Children)
                    {
                        var grid = child as Grid;
                        if (grid != null)
                        {
                            grid.Padding = new Thickness(8, 7, 8, 7);
                            grid.ClearValue(FrameworkElement.HeightProperty);
                            grid.ClearValue(FrameworkElement.MaxHeightProperty);
                            grid.MinHeight = 54;
                        }
                    }
                }

                // Anexo | Sticker | Texto | Áudio | Enviar — glyphs from LegacyIconFont.
                // Bottom-align icons so they stay on the single-line baseline while the box grows.
                Brush attachBrush = ResolveLegacyBrush("WhatsAppTextHighBrush", Colors.White);
                if (AttachBarButton != null)
                {
                    Grid.SetColumn(AttachBarButton, 0);
                    AttachBarButton.VerticalAlignment = VerticalAlignment.Bottom;
                    ApplyLegacyFontIconButton(AttachBarButton, "\uEB03", attachBrush);
                }

                if (AttachFlyoutButton != null)
                {
                    Grid.SetColumn(AttachFlyoutButton, 0);
                    AttachFlyoutButton.VerticalAlignment = VerticalAlignment.Bottom;
                    ApplyLegacyFontIconButton(AttachFlyoutButton, "\uEB03", attachBrush);
                }

                if (StickerBoxButton != null)
                {
                    Grid.SetColumn(StickerBoxButton, 1);
                    StickerBoxButton.VerticalAlignment = VerticalAlignment.Bottom;
                }

                if (MessageInput != null)
                {
                    Grid.SetColumn(MessageInput, 2);
                    MessageInput.ClearValue(FrameworkElement.HeightProperty);
                    MessageInput.MinHeight = 40;
                    MessageInput.MaxHeight = 192;
                    MessageInput.TextWrapping = TextWrapping.Wrap;
                    MessageInput.Padding = new Thickness(10, 8, 6, 5);
                    MessageInput.VerticalAlignment = VerticalAlignment.Bottom;
                    MessageInput.VerticalContentAlignment = VerticalAlignment.Center;
                }

                if (MicButton != null)
                {
                    Grid.SetColumn(MicButton, 3);
                    MicButton.VerticalAlignment = VerticalAlignment.Bottom;
                    ApplyLegacyFontIconButton(MicButton, "\uEB05", ResolveLegacyBrush("WhatsAppTextHighBrush", Colors.White));
                }

                if (SendButton != null)
                {
                    Grid.SetColumn(SendButton, 4);
                    SendButton.VerticalAlignment = VerticalAlignment.Bottom;
                    ApplyLegacyFontIconButton(SendButton, "\uEB04", ResolveLegacyBrush("WhatsAppTextHighBrush", Colors.White));
                }

                // Header / composer tooltips were English literals; bind them to the same keys
                // the MenuFlyout items already use so the detail chrome follows the UI language.
                ApplyLocalizedTooltip(ContactMoreButton, "Shell_LegacyAppBar_More.Label", "More");
                ApplyLocalizedTooltip(GroupMoreButton, "Shell_LegacyAppBar_More.Label", "More");
                ApplyLocalizedTooltip(ContactAudioCallButton, "ChatDetail_VoiceCall.Text", "Voice call");
                ApplyLocalizedTooltip(ContactVideoCallButton, "ChatDetail_VideoCall.Text", "Video call");
                ApplyLocalizedTooltip(GroupVideoCallButton, "ChatDetail_VideoCall.Text", "Video call");
                ApplyLocalizedTooltip(BackButton, "ChatDetail_Back.ToolTip", "Back");
                ApplyLocalizedTooltip(EmptyBackButton, "ChatDetail_Back.ToolTip", "Back");
                ApplyLocalizedTooltip(CancelRecordingButton, "Shell_LegacySearch_Cancel.Content", "Cancel");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] Legacy composer chrome: " + ex.Message);
            }
        }

        private static void ApplyLocalizedTooltip(FrameworkElement element, string key, string fallback)
        {
            if (element == null)
            {
                return;
            }

            ToolTipService.SetToolTip(element, LocalizedStrings.Get(key, fallback));
        }

        private static void ApplyLegacyBackButton(Button button)
        {
            if (button == null)
            {
                return;
            }

            object style;
            if (Application.Current.Resources.TryGetValue("LegacyBackButtonStyle", out style) && style is Style back)
            {
                button.Style = back;
                button.Content = null;
            }
        }

        private static Brush ResolveLegacyBrush(string key, Color fallback)
        {
            try
            {
                if (Application.Current.Resources.ContainsKey(key))
                {
                    var brush = Application.Current.Resources[key] as Brush;
                    if (brush != null)
                    {
                        return brush;
                    }
                }

                foreach (ResourceDictionary merged in Application.Current.Resources.MergedDictionaries)
                {
                    if (merged != null && merged.ContainsKey(key) && merged[key] is Brush b)
                    {
                        return b;
                    }
                }
            }
            catch
            {
            }

            return new SolidColorBrush(fallback);
        }

        private const double LegacyComposerGlyphSize = 24;

        private static void ApplyLegacyFontIconButton(Button button, string glyph, Brush foreground)
        {
            if (button == null || string.IsNullOrEmpty(glyph))
            {
                return;
            }

            FontFamily family = null;
            try
            {
                if (Application.Current.Resources.ContainsKey("LegacyIconFont"))
                {
                    family = Application.Current.Resources["LegacyIconFont"] as FontFamily;
                }
            }
            catch
            {
            }

            if (family == null)
            {
                family = new FontFamily("ms-appx:///Assets/Fonts/WhatsAppLegacyIcons.ttf#WhatsAppLegacyIcons");
            }

            button.Padding = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            // Tight bounds hug the ink, so the glyph sits in the middle of the button
            // instead of on the font baseline FontIcon uses.
            button.Content = new TextBlock
            {
                Text = glyph,
                FontFamily = family,
                FontSize = LegacyComposerGlyphSize,
                TextLineBounds = TextLineBounds.Tight,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = foreground ?? new SolidColorBrush(Colors.White)
            };
        }

        /// <summary>
        /// ViewModel events live on the Loaded/Unloaded pair, not on the constructor. The view model
        /// is transient but a live <see cref="ChatItem"/> keeps it subscribed, so a handler pointing
        /// back here would keep the whole visual tree alive after navigating away.
        /// </summary>
        private void AttachViewModelEvents()
        {
            if (_viewModelEventsAttached || ViewModel == null)
            {
                return;
            }

            _viewModelEventsAttached = true;
            ViewModel.BackRequested += ViewModel_BackRequested;
            ViewModel.MessageSent += ViewModel_MessageSent;
            ViewModel.MessagePinnedChanged += ViewModel_MessagePinnedChanged;
            ViewModel.PresenceAnimationRequested += ViewModel_PresenceAnimationRequested;
            ViewModel.SearchNavigationRequested += ViewModel_SearchNavigationRequested;
            ViewModel.DayPickerRequested += ViewModel_DayPickerRequested;            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            SyncRecordingPauseGlyph();
        }

        private void DetachViewModelEvents()
        {
            if (!_viewModelEventsAttached || ViewModel == null)
            {
                return;
            }

            _viewModelEventsAttached = false;
            ViewModel.BackRequested -= ViewModel_BackRequested;
            ViewModel.MessageSent -= ViewModel_MessageSent;
            ViewModel.MessagePinnedChanged -= ViewModel_MessagePinnedChanged;
            ViewModel.PresenceAnimationRequested -= ViewModel_PresenceAnimationRequested;
            ViewModel.SearchNavigationRequested -= ViewModel_SearchNavigationRequested;
            ViewModel.DayPickerRequested -= ViewModel_DayPickerRequested;            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        }

        private void ViewModel_BackRequested(object sender, EventArgs e)
        {
            BackRequested?.Invoke(this, e);
        }

        private void ViewModel_MessageSent(object sender, EventArgs e)
        {
            _stickToBottomUntilUtc = DateTime.UtcNow.AddSeconds(2);
            _ = StickScrollToBottomAfterSendAsync();
        }

        /// <summary>Search hit / day jump: scroll to the bubble and flash it.</summary>
        private async void ViewModel_SearchNavigationRequested(object sender, ChatMessageViewModel target)
        {
            if (target == null)
            {
                return;
            }

            if (_activeChat != null)
            {
                bool isGroup = _activeChat.IsGroup ||
                    _activeChat.JID.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
                RecomputeMessageRuns(_messages, isGroup);
            }

            TryScrollIntoView(target);
            await FlashMessageHighlightAsync(target).ConfigureAwait(true);
        }

        private async void ViewModel_DayPickerRequested(object sender, IReadOnlyList<ChatMessageDayMarker> days)
        {
            string messageId = await global::Unison.Uwp.UI.Helpers.ChatDayPickerDialog.PickAsync(days);
            if (!string.IsNullOrWhiteSpace(messageId) && ViewModel != null)
            {
                await ViewModel.GoToMessageAsync(messageId);
            }
        }

        private void SearchTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (ViewModel == null)
            {
                return;
            }

            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                ViewModel.CloseSearchCommand.Execute(null);
                return;
            }

            if (e.Key != Windows.System.VirtualKey.Enter)
            {
                return;
            }

            // Enter → next (older) hit, Shift+Enter → previous (newer).
            var shift = Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift);
            bool backwards = (shift & Windows.UI.Core.CoreVirtualKeyStates.Down) ==
                Windows.UI.Core.CoreVirtualKeyStates.Down;
            System.Windows.Input.ICommand command = backwards
                ? ViewModel.SearchPrevCommand
                : ViewModel.SearchNextCommand;
            e.Handled = true;
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }
        }
        private void ViewModel_MessagePinnedChanged(object sender, EventArgs e)
        {
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, UpdatePinnedBanner);
        }

        /// <summary>
        /// Watches the adaptive layout so the attachment bar can be lowered when the window grows
        /// past the point where the wide layout's flyout takes over.
        /// </summary>
        /// <remarks>
        /// Without this, widening the window while the bar is up leaves it there with no way to
        /// dismiss it: the button that raised it has been swapped for the flyout one, and the
        /// flyout's own dismissal has nothing to do with the bar. Read off the state group rather
        /// than re-testing the width here, so the breakpoint stays declared in one place.
        /// </remarks>
        private void HookLayoutStateChanges()
        {
            if (_layoutStates != null || ChatDetailGrid == null)
            {
                return;
            }

            foreach (var group in VisualStateManager.GetVisualStateGroups(ChatDetailGrid))
            {
                if (group.Name != "LayoutStates")
                {
                    continue;
                }

                _layoutStates = group;
                group.CurrentStateChanged += LayoutStates_CurrentStateChanged;
                break;
            }
        }

        /// <summary>Releases the state group, which outlives this page's handler otherwise.</summary>
        private void UnhookLayoutStateChanges()
        {
            if (_layoutStates == null)
            {
                return;
            }

            _layoutStates.CurrentStateChanged -= LayoutStates_CurrentStateChanged;
            _layoutStates = null;
        }
        private void LayoutStates_CurrentStateChanged(object sender, VisualStateChangedEventArgs e)
        {
            if (e.NewState != null && e.NewState.Name != "Minimal")
            {
                SetAttachMenuOpen(false);
            }

            // Extended shows the flyout button. Re-apply so that button keeps the legacy glyph
            // and stays centered after the state swaps which attach control is visible.
            ApplyLegacyComposerChrome();
        }

        private void AttachBarButton_Click(object sender, RoutedEventArgs e) =>
            SetAttachMenuOpen(!_attachMenuOpen);

        private void AttachMenuScrim_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            SetAttachMenuOpen(false);
            SetReactionEmojiDockOpen(false);
        }

        /// <summary>Choosing an option dismisses the bar, as a flyout item would.</summary>
        private void AttachTile_Invoked(object sender, RoutedEventArgs e) => SetAttachMenuOpen(false);

        private void AttachMenuCloseButton_Click(object sender, RoutedEventArgs e) =>
            SetAttachMenuOpen(false);

        /// <summary>
        /// Raises or lowers the attachment bar. The dimming behind it and the composer trading
        /// places with it are the AttachMenuStates storyboards in the markup; the slide is here,
        /// because it is the only part that has to be measured first.
        /// </summary>
        /// <remarks>
        /// Focus is pushed back to the clip on the way up. Without it the caret stays in the
        /// message box that is no longer on screen, and on a phone that means the soft keyboard
        /// sitting over the bar the user just opened.
        /// </remarks>
        private void SetAttachMenuOpen(bool open)
        {
            if (_attachMenuOpen == open)
            {
                return;
            }

            // x:Load: raise the gate before touching AttachMenuBar / AttachMenuScrim.
            // Do not drop IsAttachMenuOpen on close until the slide completes — unloading mid
            // animation nulls the named fields the storyboard still targets.
            if (open)
            {
                if (ViewModel != null)
                {
                    ViewModel.IsAttachMenuOpen = true;
                }

                Bindings.Update();
                FrameworkElement attachBar = AttachMenuBar
                    ?? FindName("AttachMenuBar") as FrameworkElement;
                if (attachBar == null)
                {
                    return;
                }

                SetReactionEmojiDockOpen(false);
            }
            else if (AttachMenuBar == null)
            {
                _attachMenuOpen = false;
                if (ViewModel != null)
                {
                    ViewModel.IsAttachMenuOpen = false;
                }

                Bindings.Update();
                UpdateScrollToBottomButton();
                return;
            }

            _attachMenuOpen = open;
            if (!_reactionEmojiDockOpen)
            {
                VisualStateManager.GoToState(this, open ? "AttachMenuOpen" : "AttachMenuClosed", true);
            }

            if (_attachMenuStoryboard != null)
            {
                _attachMenuStoryboard.Stop();
                _attachMenuStoryboard = null;
            }

            if (open)
            {
                ViewModel?.CloseStickerBox();
                // Shown before it is measured, and measured before it is animated: the distance to
                // travel is the bar's own height, and a collapsed element does not have one. The
                // cap goes on in between, for the same reason - the heading and strip it discounts
                // have no height until the bar is up.
                AttachMenuBar.Visibility = Visibility.Visible;
                ApplyAttachTileSize(ActualWidth);
                AttachMenuBar.UpdateLayout();
                ApplyAttachMenuHeightCap(ActualHeight);
                AttachMenuBar.UpdateLayout();
                AttachBarButton.Focus(FocusState.Programmatic);
            }

            double distance = AttachMenuBar.ActualHeight;
            if (distance <= 0)
            {
                distance = 320;
            }

            _attachMenuStoryboard = BuildAttachMenuSlide(open, distance);
            _attachMenuStoryboard.Begin();
            UpdateScrollToBottomButton();
        }

        /// <summary>
        /// Builds the slide, in code because the distance is the bar's measured height and only
        /// exists once the tiles have wrapped into rows at the current window width.
        /// </summary>
        private Storyboard BuildAttachMenuSlide(bool open, double distance)
        {
            var slide = new DoubleAnimation
            {
                From = open ? distance : 0,
                To = open ? 0 : distance,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EasingFunction = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            Storyboard.SetTarget(slide, AttachMenuBar);
            Storyboard.SetTargetProperty(slide, "(UIElement.RenderTransform).(TranslateTransform.Y)");

            var storyboard = new Storyboard();
            storyboard.Children.Add(slide);

            if (!open)
            {
                storyboard.Completed += AttachMenuHide_Completed;
            }

            return storyboard;
        }

        private void AttachMenuHide_Completed(object sender, object e)
        {
            // Guarded: a reopen during the slide out leaves this queued, and letting it run would
            // collapse the bar that is on its way back up.
            if (_attachMenuOpen)
            {
                return;
            }

            if (AttachMenuBar != null)
            {
                AttachMenuBar.Visibility = Visibility.Collapsed;
            }

            if (ViewModel != null)
            {
                ViewModel.IsAttachMenuOpen = false;
            }

            Bindings.Update();
        }

        private void ChatDetailView_Unloaded(object sender, RoutedEventArgs e)
        {
            var messages = MessagesFacade;
            if (_serviceEventsAttached && messages != null)
            {
                messages.ChatMessagesChanged -= MessageService_ChatMessagesChanged;
                _serviceEventsAttached = false;
            }

            _chatLoadCts?.Cancel();
            _chatLoadCts?.Dispose();
            _chatLoadCts = null;
            CancelPresenceAnimation();
            ClearMessageHighlight();
            TryCloseVideoViewer();
            TryCloseImageViewer();
            ViewModel?.DetachAudioPlaybackUi();
            StopDateSeparatorTimer();
            UnhookLayoutStateChanges();
            if (ViewModel != null)
            {
                DetachViewModelEvents();
                ViewModel.CloseChatDetailInfo();
                ViewModel.StopPresenceWatch();
                _ = ViewModel.UninitializeAsync();
            }
            ChatsFacade?.SetActiveChatJid(null);

            if (_activeChat != null)
            {
                _activeChat.PropertyChanged -= ActiveChat_PropertyChanged;
                _rosterUiRefresh?.Cancel();
            }

            // Solta tambem o handler de rolagem, senao ele sobrevive a navegacao.
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
            }
        }

        private void ChatDetailView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ViewModel?.IsChatDetailInfoOpen == true)
            {
                ApplyChatDetailInfoPane();
            }

            if (ViewModel?.IsChatBackgroundPickerOpen == true)
            {
                ApplyChatBackgroundPickerPane();
            }

            ApplyAttachTileSize(e.NewSize.Width);
            ApplyAttachMenuHeightCap(e.NewSize.Height);
            UpdateScrollToBottomButton();
            SyncContactCallButtonsVisibility();
        }

        /// <summary>Largest a tile gets: the size Whatsapp drew them at on Windows Phone 8.</summary>
        private const double AttachTileMaxSize = 150;

        /// <summary>
        /// Sizes the attachment tiles so three fit across the window, up to
        /// <see cref="AttachTileMaxSize"/>.
        /// </summary>
        /// <remarks>
        /// Measured here rather than left to star columns because a column wider than a tile will
        /// grow gives the surplus to the gap between them. Handing the tiles the width instead
        /// means the gap stays at their margins and the surplus ends up outside the block, which
        /// the grid then centres.
        /// </remarks>
        private void ApplyAttachTileSize(double barWidth)
        {
            if (AttachMenuTilesGrid == null || barWidth <= 0)
            {
                return;
            }

            // Off the top: the scroller's padding, then 10px of margin around each of the three.
            double usable = barWidth - 10 - (3 * 10);
            double size = Math.Min(AttachTileMaxSize, usable / 3);
            if (size <= 0)
            {
                return;
            }

            foreach (UIElement child in AttachMenuTilesGrid.Children)
            {
                var tile = child as AttachTile;
                if (tile != null)
                {
                    tile.Width = size;
                }
            }
        }

        /// <summary>
        /// Ceiling on how much of the chat the attachment bar may take, past which the tiles
        /// scroll.
        /// </summary>
        /// <remarks>
        /// Sizing the tiles off the width already keeps them to two rows and around half the
        /// screen upright, so this never comes into play there. It is for landscape, where the
        /// window stays wide enough to hand the tiles a size the height cannot afford.
        /// </remarks>
        private const double AttachMenuMaxHeightRatio = 0.65;

        private void ApplyAttachMenuHeightCap(double surfaceHeight)
        {
            if (AttachMenuTilesScroll == null || surfaceHeight <= 0)
            {
                return;
            }

            // The heading and the chevron strip come off the top of the allowance: they are the
            // part that must stay on screen for the bar to be usable at all.
            double chrome = AttachMenuTitle.ActualHeight + AttachMenuCloseStrip.ActualHeight;
            double available = (surfaceHeight * AttachMenuMaxHeightRatio) - chrome;

            AttachMenuTilesScroll.MaxHeight = available > 0 ? available : 0;
        }

        private void ViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ChatDetailViewModel.IsSearchOpen) &&
                ViewModel != null &&
                ViewModel.IsSearchOpen)
            {
                _ = Dispatcher.RunAsync(
                    CoreDispatcherPriority.Normal,
                    () => SearchTextBox.Focus(FocusState.Programmatic));
            }
            if (e.PropertyName == nameof(ChatDetailViewModel.IsChatDetailInfoOpen) ||
                e.PropertyName == nameof(ChatDetailViewModel.ChatDetailInfo))
            {
                ApplyChatDetailInfoPane();
            }

            if (e.PropertyName == nameof(ChatDetailViewModel.IsChatBackgroundPickerOpen))
            {
                ApplyChatBackgroundPickerPane();
                SyncBackgroundPickerBackRegistration();
            }

            if (e.PropertyName == nameof(ChatDetailViewModel.IsRecording) ||
                e.PropertyName == nameof(ChatDetailViewModel.IsGroupLockedForMessages) ||
                e.PropertyName == nameof(ChatDetailViewModel.IsNoLongerGroupParticipant))
            {
                UpdateScrollToBottomButton();
            }

            if (e.PropertyName == nameof(ChatDetailViewModel.IsRecording) ||
                e.PropertyName == nameof(ChatDetailViewModel.RecordingPauseGlyph) ||
                e.PropertyName == nameof(ChatDetailViewModel.VoiceRecordingState))
            {
                SyncRecordingPauseGlyph();
            }

            if (e.PropertyName == nameof(ChatDetailViewModel.IsRecording) &&
                ViewModel != null &&
                ViewModel.IsRecording)
            {
                _ = PlayStartRecordingMicFlyAsync();
            }
        }

        /// <summary>Maps Segoe play/pause onto LegacyIconFont Private Use glyphs.</summary>
        private void SyncRecordingPauseGlyph()
        {
            if (RecordingPauseGlyphText == null || ViewModel == null)
            {
                return;
            }

            RecordingPauseGlyphText.Text = LegacyMediaGlyphs.Resolve(ViewModel.RecordingPauseGlyph);
        }

        private void MicButton_ClickCaptureFlyOrigin(object sender, RoutedEventArgs e)
        {
            _pendingMicFlyOrigin = RecordingMicFlyAnimator.CaptureOriginCenter(MicButton, ChatDetailGrid);
        }

        private async Task PlayStartRecordingMicFlyAsync()
        {
            if (_micFlyRunning || !_pendingMicFlyOrigin.HasValue)
            {
                return;
            }

            _micFlyRunning = true;
            Point origin = _pendingMicFlyOrigin.Value;
            _pendingMicFlyOrigin = null;
            try
            {
                await Task.Delay(16).ConfigureAwait(true);
                RecordingOverlay?.UpdateLayout();
                FontFamily iconFont = null;
                try
                {
                    iconFont = Application.Current.Resources["IconFont"] as FontFamily;
                }
                catch
                {
                }

                await RecordingMicFlyAnimator.PlayAsync(
                    ChatDetailGrid,
                    origin,
                    RecordingMicIcon,
                    iconFont,
                    new SolidColorBrush(Colors.Red)).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] Mic fly: " + ex.Message);
                if (RecordingMicIcon != null)
                {
                    RecordingMicIcon.Opacity = 1;
                }
            }
            finally
            {
                _micFlyRunning = false;
            }
        }

        /// <summary>
        /// Minimal: info covers the chat, which stays laid out underneath. Extended+: fixed 400px column.
        /// Opening slides the pane in from the right. Closing in Minimal only hides the cover.
        /// Do not bind x:Load to <see cref="ChatDetailViewModel.IsChatDetailInfoOpen"/> — that
        /// unloads the host before the docked column can collapse (empty 400px gap).
        /// </summary>
        private void ApplyChatDetailInfoPane()
        {
            if (ChatColumn == null || InfoColumn == null)
            {
                return;
            }

            bool open = ViewModel?.IsChatDetailInfoOpen == true;
            if (open)
            {
                EnsureChatDetailInfoHostLoaded();
            }

            if (ChatDetailInfoPaneHost == null)
            {
                if (!open)
                {
                    _chatDetailInfoPaneShown = false;
                    ApplyChatDetailInfoColumns(IsAnySidePaneOpen());
                }

                return;
            }

            var info = ViewModel?.ChatDetailInfo;
            bool member = info != null && info.IsGroupMember;

            if (ChatDetailInfoPanel != null)
            {
                ChatDetailInfoPanel.InfoViewModel = open && !member ? info : null;
                ChatDetailInfoPanel.Visibility =
                    open && !member ? Visibility.Visible : Visibility.Collapsed;
            }

            if (ChatDetailMemberInfoPanel != null)
            {
                ChatDetailMemberInfoPanel.InfoViewModel = open && member ? info : null;
                ChatDetailMemberInfoPanel.Visibility =
                    open && member ? Visibility.Visible : Visibility.Collapsed;
            }

            if (open)
            {
                ApplyChatDetailInfoColumns(open: true);
                if (!_chatDetailInfoPaneShown)
                {
                    _chatDetailInfoPaneShown = true;
                    ChatDetailInfoPaneHost.Visibility = Visibility.Visible;
                    AnimateChatDetailInfoSlideIn();
                }

                return;
            }

            if (_chatDetailInfoPaneShown)
            {
                _chatDetailInfoPaneShown = false;
                ApplyChatDetailInfoColumns(IsAnySidePaneOpen());
                if (ShouldUseFullScreenChatInfo())
                {
                    StopChatDetailInfoSlide();
                    CompleteChatDetailInfoClose();
                    return;
                }

                AnimateChatDetailInfoSlideOut(CompleteChatDetailInfoClose);
                return;
            }

            CompleteChatDetailInfoClose();
        }

        private void EnsureChatDetailInfoHostLoaded()
        {
            if (!IsChatDetailInfoHostLoaded)
            {
                IsChatDetailInfoHostLoaded = true;
                Bindings.Update();
            }

            _infoPaneCache = ChatDetailInfoPaneHost
                ?? FindName("ChatDetailInfoPaneHost") as FrameworkElement;
        }

        private void CompleteChatDetailInfoClose()
        {
            if (ViewModel?.IsChatDetailInfoOpen == true)
            {
                return;
            }

            _chatDetailInfoPaneShown = false;
            ApplyChatDetailInfoColumns(IsAnySidePaneOpen());

            if (ChatDetailInfoPaneHost != null)
            {
                ChatDetailInfoPaneHost.Visibility = Visibility.Collapsed;
            }

            if (ChatDetailInfoPanel != null)
            {
                ChatDetailInfoPanel.Visibility = Visibility.Collapsed;
            }

            if (ChatDetailMemberInfoPanel != null)
            {
                ChatDetailMemberInfoPanel.Visibility = Visibility.Collapsed;
            }

            if (ChatDetailInfoSlideTransform != null)
            {
                ChatDetailInfoSlideTransform.X = 0;
            }

            if (IsChatDetailInfoHostLoaded)
            {
                IsChatDetailInfoHostLoaded = false;
                _infoPaneCache = null;
                Bindings.Update();
            }
        }

        private bool IsAnySidePaneOpen()
        {
            return ViewModel?.IsChatDetailInfoOpen == true ||
                   ViewModel?.IsChatBackgroundPickerOpen == true;
        }

        private void ApplyChatDetailInfoColumns(bool open)
        {
            bool cover = open && ShouldUseFullScreenChatInfo();
            string state = !open
                ? "InfoClosed"
                : (cover ? "InfoFullScreen" : "InfoDocked");
            VisualStateManager.GoToState(this, state, false);
            PlaceChatDetailInfoHost(cover);
            PlaceChatBackgroundPickerHost(cover);

            if (!open || cover)
            {
                ChatColumn.Width = new GridLength(1, GridUnitType.Star);
                InfoColumn.Width = new GridLength(0);
                return;
            }

            ChatColumn.Width = new GridLength(1, GridUnitType.Star);
            InfoColumn.Width = new GridLength(ChatPaneLayoutConstants.ChatDetailInfoPaneWidth);
        }

        /// <summary>
        /// Fullscreen info is a cover over the chat, which stays laid out at full width.
        /// Docked info is the column beside it.
        /// </summary>
        private void PlaceChatDetailInfoHost(bool coverChat)
        {
            if (ChatDetailInfoPaneHost == null)
            {
                return;
            }

            Grid.SetColumn(ChatDetailInfoPaneHost, coverChat ? 0 : 1);
            Grid.SetColumnSpan(ChatDetailInfoPaneHost, coverChat ? 2 : 1);
        }

        private void PlaceChatBackgroundPickerHost(bool coverChat)
        {
            if (ChatBackgroundPickerPaneHost == null)
            {
                return;
            }

            Grid.SetColumn(ChatBackgroundPickerPaneHost, coverChat ? 0 : 1);
            Grid.SetColumnSpan(ChatBackgroundPickerPaneHost, coverChat ? 2 : 1);
            // Lateral divider only when docked beside the chat (not Minimal fullscreen cover).
            bool dockedDivider = !coverChat && ViewModel?.IsChatBackgroundPickerOpen == true;
            ChatBackgroundPickerPaneHost.BorderThickness = dockedDivider
                ? new Thickness(1, 0, 0, 0)
                : new Thickness(0);
        }

        private void ApplyChatBackgroundPickerPane()
        {
            if (ChatColumn == null || InfoColumn == null)
            {
                return;
            }

            bool open = ViewModel?.IsChatBackgroundPickerOpen == true;
            if (open)
            {
                EnsureChatBackgroundPickerHostLoaded();
            }

            if (ChatBackgroundPickerPaneHost == null)
            {
                if (!open)
                {
                    _chatBackgroundPickerPaneShown = false;
                    ApplyChatDetailInfoColumns(IsAnySidePaneOpen());
                }

                return;
            }

            if (open)
            {
                ApplyChatDetailInfoColumns(open: true);
                if (!_chatBackgroundPickerPaneShown)
                {
                    _chatBackgroundPickerPaneShown = true;
                    ChatBackgroundPickerPaneHost.Visibility = Visibility.Visible;
                }

                return;
            }

            if (_chatBackgroundPickerPaneShown)
            {
                _chatBackgroundPickerPaneShown = false;
                ApplyChatDetailInfoColumns(IsAnySidePaneOpen());
                CompleteChatBackgroundPickerClose();
                return;
            }

            CompleteChatBackgroundPickerClose();
        }

        private void EnsureChatBackgroundPickerHostLoaded()
        {
            if (!IsChatBackgroundPickerHostLoaded)
            {
                IsChatBackgroundPickerHostLoaded = true;
                Bindings.Update();
            }

            _ = ChatBackgroundPickerPaneHost
                ?? FindName("ChatBackgroundPickerPaneHost") as FrameworkElement;
        }

        private void CompleteChatBackgroundPickerClose()
        {
            if (ViewModel?.IsChatBackgroundPickerOpen == true)
            {
                return;
            }

            _chatBackgroundPickerPaneShown = false;
            ApplyChatDetailInfoColumns(IsAnySidePaneOpen());

            if (ChatBackgroundPickerPaneHost != null)
            {
                ChatBackgroundPickerPaneHost.Visibility = Visibility.Collapsed;
            }

            if (ChatBackgroundPickerSlideTransform != null)
            {
                ChatBackgroundPickerSlideTransform.X = 0;
            }

            if (IsChatBackgroundPickerHostLoaded)
            {
                IsChatBackgroundPickerHostLoaded = false;
                Bindings.Update();
            }
        }

        private void ChatBackgroundPickerBack_Click(object sender, RoutedEventArgs e)
        {
            ChatBackgroundPickerOverlay?.RequestBack();
        }

        private void ChatBackgroundPickerWallpaper_Click(object sender, RoutedEventArgs e)
        {
            ChatBackgroundPickerOverlay?.RequestPickWallpaper();
        }

        private void ChatBackgroundPickerCommandBar_Loaded(object sender, RoutedEventArgs e)
        {
            LegacyCommandBarLayout.CenterPrimaryCommands(sender as CommandBar);
        }

        private void StopChatDetailInfoSlide()
        {
            try
            {
                _chatDetailInfoSlideStoryboard?.Stop();
            }
            catch
            {
            }

            _chatDetailInfoSlideStoryboard = null;
        }

        private double ResolveChatDetailInfoSlideWidth()
        {
            double width = ChatDetailInfoPaneHost != null ? ChatDetailInfoPaneHost.ActualWidth : 0;
            if (width <= 1 && ChatDetailInfoPanel != null)
            {
                width = ChatDetailInfoPanel.ActualWidth;
            }

            if (width <= 1 && ChatDetailMemberInfoPanel != null)
            {
                width = ChatDetailMemberInfoPanel.ActualWidth;
            }

            if (width > 1)
            {
                return width;
            }

            if (ShouldUseFullScreenChatInfo())
            {
                return Math.Max(ActualWidth, ChatPaneLayoutConstants.ChatDetailInfoPaneWidth);
            }

            return ChatPaneLayoutConstants.ChatDetailInfoPaneWidth;
        }

        private void AnimateChatDetailInfoSlideIn()
        {
            if (ChatDetailInfoSlideTransform == null)
            {
                return;
            }

            StopChatDetailInfoSlide();
            double from = ResolveChatDetailInfoSlideWidth();
            ChatDetailInfoSlideTransform.X = from;

            // After column layout, snap start offset to the real pane width then ease to 0.
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                if (!_chatDetailInfoPaneShown || ChatDetailInfoSlideTransform == null)
                {
                    return;
                }

                StopChatDetailInfoSlide();
                from = ResolveChatDetailInfoSlideWidth();
                ChatDetailInfoSlideTransform.X = from;

                var anim = new DoubleAnimation
                {
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(240),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(anim, ChatDetailInfoSlideTransform);
                Storyboard.SetTargetProperty(anim, "X");

                var sb = new Storyboard();
                sb.Children.Add(anim);
                _chatDetailInfoSlideStoryboard = sb;
                sb.Begin();
            });
        }

        private void AnimateChatDetailInfoSlideOut(Action completed)
        {
            if (ChatDetailInfoSlideTransform == null)
            {
                completed?.Invoke();
                return;
            }

            StopChatDetailInfoSlide();
            double to = ResolveChatDetailInfoSlideWidth();

            var anim = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(anim, ChatDetailInfoSlideTransform);
            Storyboard.SetTargetProperty(anim, "X");

            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (s, e) =>
            {
                if (ReferenceEquals(_chatDetailInfoSlideStoryboard, sb))
                {
                    _chatDetailInfoSlideStoryboard = null;
                }

                completed?.Invoke();
            };
            _chatDetailInfoSlideStoryboard = sb;
            sb.Begin();
        }

        /// <summary>
        /// Info needs <see cref="ChatPaneLayoutConstants.ChatDetailInfoPaneWidth"/> beside the
        /// conversation. When this surface is narrower than twice that, info covers the pane.
        /// Measured on ChatDetail, not the window (list + detail can be wide while detail is not).
        /// </summary>
        private bool ShouldUseFullScreenChatInfo()
        {
            double width = ActualWidth;
            if (width <= 0 && ChatDetailGrid != null)
            {
                width = ChatDetailGrid.ActualWidth;
            }

            return width > 0 &&
                   width < ChatPaneLayoutConstants.ChatDetailInfoFullScreenBelowWidth;
        }

        /// <summary>Closes fullscreen media or the info pane; returns true if consumed.</summary>
        public bool TryConsumeBack()
        {
            if (TryCloseVideoViewer() || TryCloseImageViewer())
            {
                return true;
            }

            if (_attachMenuOpen)
            {
                SetAttachMenuOpen(false);
                return true;
            }

            if (_reactionEmojiDockOpen)
            {
                SetReactionEmojiDockOpen(false);
                return true;
            }

            if (StickerBox != null && StickerBox.TryConsumeBack())
            {
                return true;
            }

            if (ViewModel != null && ViewModel.TryCloseStickerBoxOnBack())
            {
                return true;
            }

            if (ViewModel?.IsSolidColorPickerOpen == true)
            {
                ViewModel.CloseSolidColorPicker();
                return true;
            }

            if (ViewModel?.IsChatBackgroundPickerOpen == true)
            {
                ViewModel.CloseChatBackgroundPicker();
                return true;
            }

            if (ViewModel?.IsChatDetailInfoOpen == true)
            {
                ViewModel.CloseChatDetailInfo();
                return true;
            }

            return false;
        }

        private void SyncBackgroundPickerBackRegistration()
        {
            if (ViewModel?.IsChatBackgroundPickerOpen == true)
            {
                if (_backgroundPickerBack != null)
                {
                    return;
                }

                INavigator navigator = App.Services?.GetService<INavigator>();
                if (navigator == null)
                {
                    return;
                }

                _backgroundPickerBack = navigator.PushLocalBack(() =>
                {
                    if (ViewModel?.IsSolidColorPickerOpen == true)
                    {
                        ViewModel.CloseSolidColorPicker();
                        return true;
                    }

                    if (ViewModel?.IsChatBackgroundPickerOpen == true)
                    {
                        ViewModel.CloseChatBackgroundPicker();
                        return true;
                    }

                    return false;
                });
            }
            else
            {
                _backgroundPickerBack?.Dispose();
                _backgroundPickerBack = null;
            }
        }

        private void MessageListView_Loaded(object sender, RoutedEventArgs e)
        {
            // Loaded dispara a CADA vez que a view volta a arvore visual (toda ida e
            // volta ao chat). Sem remover antes de assinar, os handlers se acumulavam
            // e todos rodavam a cada evento de rolagem -- o app ia degradando ate travar.
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
            }

            _scrollViewer = FindScrollViewer(MessageListView);
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
                _scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
            }

            ApplyMessageListCacheLengthIfMobile();
            UpdateScrollToBottomButton();
        }

        private ScrollViewer FindScrollViewer(DependencyObject element)
        {
            if (element is ScrollViewer sv) return sv;
            for (int i = 0; i < Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var child = Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(element, i);
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }
            return null;
        }

        /// <summary>
        /// Mobile: shrink ItemsStackPanel cache so fewer off-screen bubbles stay realized (default ~4).
        /// </summary>
        private void ApplyMessageListCacheLengthIfMobile()
        {
            if (!_isWindowsMobile || MessageListView == null || _messageListCacheLengthApplied)
            {
                return;
            }

            try
            {
                ItemsStackPanel panel = MessageListView.ItemsPanelRoot as ItemsStackPanel;
                if (panel == null)
                {
                    panel = FindItemsStackPanel(MessageListView);
                }

                if (panel != null)
                {
                    panel.CacheLength = 0.5;
                    _messageListCacheLengthApplied = true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] CacheLength: " + ex.Message);
            }
        }

        private static ItemsStackPanel FindItemsStackPanel(DependencyObject root)
        {
            if (root is ItemsStackPanel stack)
            {
                return stack;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                ItemsStackPanel found = FindItemsStackPanel(VisualTreeHelper.GetChild(root, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private ItemsStackPanel GetMessagesPanel()
        {
            if (MessageListView == null)
            {
                return null;
            }

            return MessageListView.ItemsPanelRoot as ItemsStackPanel ?? FindItemsStackPanel(MessageListView);
        }

        private async void ScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            UpdateScrollToBottomButton();

            if (_scrollViewer == null || ViewModel == null || _activeChat == null) return;
            if (_isLoadingMoreFromScroll || ViewModel.IsTimelineBusy) return;
            if (DateTime.UtcNow < _suppressLoadMoreUntilUtc) return;

            if (!e.IsIntermediate)
            {
                RequestVisibleParticipantAvatarsFromViewportThrottled();
            }

            // Exige conteudo realmente rolavel. Sem isso, uma conversa curta abre com
            // offset baixo, dispara "carregar mais" imediatamente, prepende mensagens
            // antigas e a tela nunca assenta no fim.
            bool temConteudoRolavel = _scrollViewer.ExtentHeight > (_scrollViewer.ViewportHeight * 1.5);
            if (!temConteudoRolavel || !ViewModel.CanLoadMore) return;

            // Safe during a fling: load-more never moves the viewport itself.
            ItemsStackPanel panel = GetMessagesPanel();
            if (panel == null || panel.FirstCacheIndex != 0) return;

            Debug.WriteLine($"[ChatDetailView] TRIGGER HIT: FirstCacheIndex=0, Offset={_scrollViewer.VerticalOffset}. Loading more...");
            await LoadMoreMessagesAsync();
        }

        private void RequestVisibleParticipantAvatarsFromViewportThrottled()
        {
            if (DateTime.UtcNow - _lastVisibleAvatarRequestUtc < TimeSpan.FromMilliseconds(400))
            {
                return;
            }

            try
            {
                RequestVisibleParticipantAvatarsFromViewport();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] Visible avatar request failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Collects ParticipantJids from realized bubbles in the viewport and asks the VM
        /// to hydrate only those member pictures.
        /// </summary>
        private void RequestVisibleParticipantAvatarsFromViewport()
        {
            if (ViewModel == null || _activeChat == null || !_activeChat.IsGroup ||
                MessageListView == null || _messages == null)
            {
                return;
            }

            _lastVisibleAvatarRequestUtc = DateTime.UtcNow;
            var jids = new List<string>();
            int count = MessageListView.Items?.Count ?? 0;
            for (int i = 0; i < count; i++)
            {
                var container = MessageListView.ContainerFromIndex(i) as FrameworkElement;
                if (container == null)
                {
                    continue;
                }

                if (_scrollViewer != null)
                {
                    try
                    {
                        GeneralTransform transform = container.TransformToVisual(_scrollViewer);
                        double top = transform.TransformPoint(new Point(0, 0)).Y;
                        if (top + container.ActualHeight <= 0)
                        {
                            continue;
                        }

                        if (top >= _scrollViewer.ViewportHeight)
                        {
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[ChatDetailView] Visible avatar transform: " + ex.Message);
                    }
                }

                var vm = MessageListView.Items[i] as ChatMessageViewModel;
                string participant = vm?.ParticipantJid;
                if (string.IsNullOrWhiteSpace(participant))
                {
                    participant = vm?.Model?.ParticipantJid;
                }

                if (!string.IsNullOrWhiteSpace(participant))
                {
                    jids.Add(participant);
                }

                string quoted = vm?.QuotedParticipantJid;
                if (string.IsNullOrWhiteSpace(quoted))
                {
                    quoted = vm?.Model?.QuotedParticipantJid;
                }

                if (!string.IsNullOrWhiteSpace(quoted))
                {
                    jids.Add(quoted);
                }
            }

            if (jids.Count > 0)
            {
                ViewModel.RequestVisibleParticipantAvatars(jids);
            }
        }

        private async Task LoadMoreMessagesAsync()
        {
            if (ViewModel == null || _activeChat == null || !ViewModel.CanLoadMore || _isLoadingMoreFromScroll)
            {
                return;
            }

            _isLoadingMoreFromScroll = true;
            try
            {
                string requestedJid = Jids.PeekCanonicalJid(_activeChat.JID);
                Debug.WriteLine($"[ChatDetailView] Loading more messages for {requestedJid}. Current: {_messages.Count}");
                WriteTimelineDiagnostics(
                    "load-more-start",
                    "firstCache=" + (GetMessagesPanel()?.FirstCacheIndex ?? -1));

                // Position is held by ItemsUpdatingScrollMode="KeepLastItemInView" alone; a ChangeView
                // here would cut the user's fling short.
                CancellationToken token = _chatLoadCts?.Token ?? CancellationToken.None;
                ChatTimelineLoadMoreResult result = await ViewModel.LoadMoreMessagesAsync(token);
                WriteTimelineDiagnostics(
                    "load-more-result",
                    "prepended=" + (result?.PrependedCount ?? 0) +
                    "; onDemand=" + (result?.WaitingForOnDemand ?? false) +
                    "; reachedStart=" + (result?.ReachedStart ?? false) +
                    "; detached=" + ViewModel.IsDetachedFromEnd);
                if (_activeChat == null ||
                    !string.Equals(Jids.PeekCanonicalJid(_activeChat.JID), requestedJid, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (result != null && result.PrependedCount > 0)
                {
                    Debug.WriteLine($"[ChatDetailView] Prepended {result.PrependedCount} bubble VMs.");
                    bool isGroup = _activeChat.IsGroup ||
                        requestedJid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
                    RecomputeMessageRuns(_messages, isGroup);
                    WriteTimelineDiagnostics("load-more-applied", null);
                }
                else if (result != null && result.WaitingForOnDemand)
                {
                    Debug.WriteLine($"[ChatDetailView] Waiting for on-demand history for {_activeChat.JID}");
                }
                else if (result != null && result.ReachedStart)
                {
                    Debug.WriteLine($"[ChatDetailView] Reached start of history for {_activeChat.JID}");
                }
            }
            catch (OperationCanceledException)
            {
                WriteTimelineDiagnostics("load-more-cancelled", null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ChatDetailView] Error loading more messages: {ex.Message}");
                WriteTimelineDiagnostics("load-more-failed", null, ex);
            }
            finally
            {
                _isLoadingMoreFromScroll = false;
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            // Fullscreen chrome / info pane — close overlay before leaving the chat.
            if (TryConsumeBack())
            {
                return;
            }

            if (ViewModel?.BackCommand?.CanExecute(null) == true)
            {
                ViewModel.BackCommand.Execute(null);
                return;
            }

            BackRequested?.Invoke(this, EventArgs.Empty);
        }

        private void HeaderInfoButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel?.OpenChatDetailInfoCommand?.CanExecute(null) == true)
            {
                ViewModel.OpenChatDetailInfoCommand.Execute(null);
            }
        }

        private void HeaderIdentity_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (ViewModel?.OpenChatDetailInfoFromAvatarCommand?.CanExecute(null) == true)
            {
                ViewModel.OpenChatDetailInfoFromAvatarCommand.Execute(null);
            }
        }

        /// <summary>
        /// MenuFlyout Visibility bindings are unreliable on UWP — swap mute/unmute on open.
        /// </summary>
        private void ChatMoreFlyout_Opening(object sender, object e)
        {
            var flyout = sender as MenuFlyout;
            if (flyout == null || ViewModel == null)
            {
                return;
            }

            // Mute / pin can have changed since this chat was opened; re-read and swap
            // Visibility. MenuFlyout Visibility bindings are unreliable on UWP, so this is
            // done on Opening — texts stay on x:Uid, no Loc round-trip.
            ViewModel.RefreshLocalChatState();
            bool muted = ViewModel.ShowUnmuteOption;
            bool widgetPinned = ViewModel.IsWidgetPinned;
            bool liveTiles = ViewModel.AreLiveTilesAvailable;
            bool archived = ViewModel.ActiveChat?.Status == ChatStatus.Archived;
            bool compactHeader = IsCompactHeaderCallLayout();
            bool canVoiceCall = ViewModel.CanCallPhone;
            bool canVideoCall = ViewModel.CanCallVideo;
            foreach (var item in flyout.Items)
            {
                var menuItem = item as MenuFlyoutItem;
                var subItem = item as MenuFlyoutSubItem;
                string tag = (menuItem?.Tag as string) ?? (subItem?.Tag as string);

                if (string.Equals(tag, "localMuteSub", StringComparison.Ordinal) && subItem != null)
                {
                    subItem.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
                    subItem.Foreground = new SolidColorBrush(Windows.UI.Colors.White);
                }
                else if (string.Equals(tag, "unmute", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
                }
                else if (string.Equals(tag, "widgetPin", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = liveTiles && !widgetPinned
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                else if (string.Equals(tag, "widgetUnpin", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = liveTiles && widgetPinned
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                else if (string.Equals(tag, "addContact", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = ViewModel.CanAddToAddressBook
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                else if (string.Equals(tag, "headerVoiceCall", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = compactHeader && canVoiceCall
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                else if (string.Equals(tag, "headerVideoCall", StringComparison.Ordinal) && menuItem != null)
                {
                    // VoIP only — no GSM fallback for video; no chrome on Notes to Self.
                    menuItem.Visibility = compactHeader && canVideoCall
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                else if (string.Equals(tag, "archiveChat", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = archived ? Visibility.Collapsed : Visibility.Visible;
                }
                else if (string.Equals(tag, "unarchiveChat", StringComparison.Ordinal) && menuItem != null)
                {
                    menuItem.Visibility = archived ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        /// <summary>Matches <c>HeaderCallsInMenu</c> AdaptiveTrigger (&lt; 400px window width).</summary>
        private static bool IsCompactHeaderCallLayout()
        {
            try
            {
                return Window.Current.Bounds.Width < 400;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Legacy never keeps the chat list beside the detail, so the arrow is always on —
        /// header when a chat is open, empty-state otherwise. (Unison/WhatsApp still hide it
        /// on wide dual-pane via <see cref="ShellViewModel.ShowChatDetailBackButton"/>.)
        /// </summary>
        private void UpdateChatBackButtonsVisibility()
        {
            bool hasChat = ActiveChatGrid != null &&
                           ActiveChatGrid.Visibility == Visibility.Visible;
            if (BackButton != null)
            {
                BackButton.Visibility = hasChat
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (EmptyBackButton != null)
            {
                EmptyBackButton.Visibility = hasChat
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        /// <summary>Invoked from <see cref="Templates.MessageTemplates"/> when a loaded image is tapped.</summary>
        public async void OnImageOpenButtonClick(object sender, RoutedEventArgs e)
        {
            var element = sender as FrameworkElement;
            var vm = element?.DataContext as ChatMessageViewModel;
            if (vm == null || !vm.CanOpenImageViewer)
            {
                return;
            }

            if (await vm.NotifyIfMediaDeletedAsync())
            {
                return;
            }

            // W10M: cached .webp ImageUri → PNG display before the viewer opens.
            await vm.EnsureImageReadyAsync(showErrorDialog: false);
            if (vm.CanOpenImageViewer)
            {
                OpenImageViewer(vm);
            }
        }

        public async void OpenInfoImage(ChatMessageViewModel vm)
        {
            if (vm == null || vm.IsSticker)
            {
                return;
            }

            if (await vm.NotifyIfMediaDeletedAsync())
            {
                return;
            }

            // Called by the info panes, not by XAML, so async void here has no handler above it: a
            // download that fails on a bad connection closed the app instead of doing nothing.
            try
            {
                if (vm.NeedsImageDownload)
                {
                    await vm.DownloadImageAsync();
                }
                else
                {
                    await vm.EnsureImageReadyAsync(showErrorDialog: false);
                }

                if (vm.CanOpenImageViewer)
                {
                    OpenImageViewer(vm);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format("[ChatDetailView] Opening an image from the info pane failed: {0}", ex.Message));
            }
        }

        public async void OpenInfoVideo(ChatMessageViewModel vm)
        {
            if (vm == null)
            {
                return;
            }

            try
            {
                if (vm.NeedsVideoDownload)
                {
                    await vm.DownloadVideoAsync();
                }

                if (vm.HasLocalVideo)
                {
                    OpenVideoViewer(vm);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format("[ChatDetailView] Opening a video from the info pane failed: {0}", ex.Message));
            }
        }

        private void OpenImageViewer(ChatMessageViewModel messageVm)
        {
            if (App.Services == null)
            {
                return;
            }

            TryCloseVideoViewer();

            var share = App.Services.GetService<IShareService>();
            var files = App.Services.GetService<IFilePicker>();
            if (share == null || files == null)
            {
                return;
            }

            LegacyImageViewerView overlay = EnsureImageViewer();
            if (overlay == null)
            {
                return;
            }

            var viewerVm = new ImageViewerViewModel(messageVm, share, files, _strings);
            overlay.CloseRequested -= ImageViewerOverlay_CloseRequested;
            overlay.ViewModel = viewerVm;
            overlay.CloseRequested += ImageViewerOverlay_CloseRequested;
            overlay.Visibility = Visibility.Visible;
        }

        private void ImageViewerOverlay_CloseRequested(object sender, EventArgs e)
        {
            TryCloseImageViewer();
        }

        private bool TryCloseImageViewer()
        {
            LegacyImageViewerView overlay = _imageViewerCache ?? ImageViewerOverlay;
            if (overlay == null || overlay.Visibility != Visibility.Visible)
            {
                return false;
            }

            overlay.CloseRequested -= ImageViewerOverlay_CloseRequested;
            overlay.ViewModel = null;
            overlay.Visibility = Visibility.Collapsed;
            UnloadImageViewerIfNeeded();
            return true;
        }

        /// <summary>Opens Imgur-style fullscreen video; stops bubble audio first.</summary>
        public async void OnVideoOpenButtonClick(object sender, RoutedEventArgs e)
        {
            var element = sender as FrameworkElement;
            var vm = element?.DataContext as ChatMessageViewModel;
            if (vm == null || !vm.HasLocalVideo)
            {
                return;
            }

            if (await vm.NotifyIfMediaDeletedAsync())
            {
                return;
            }

            OpenVideoViewer(vm);
        }

        public void OnDocumentReadyContextRequested(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (!_bubbleContextGate.TryBeginFromRightTap())
            {
                return;
            }

            ShowDocumentReadyMenu(sender as FrameworkElement, e?.GetPosition(sender as UIElement) ?? default(Point));
        }

        public void OnDocumentReadyHolding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState != Windows.UI.Input.HoldingState.Started)
            {
                return;
            }

            e.Handled = true;
            if (!_bubbleContextGate.TryBeginFromHold())
            {
                return;
            }

            ShowDocumentReadyMenu(sender as FrameworkElement, e.GetPosition(sender as UIElement));
        }

        public void OnDocumentOverflowClick(object sender, RoutedEventArgs e)
        {
            ShowDocumentReadyMenu(sender as FrameworkElement, default(Point));
        }

        /// <summary>Ready-state context menu: Abrir / Salvar como.</summary>
        private void ShowDocumentReadyMenu(FrameworkElement anchor, Point position)
        {
            var vm = anchor?.DataContext as ChatMessageViewModel;
            if (anchor == null || vm == null || !vm.HasLocalDocument || ViewModel == null)
            {
                return;
            }

            string openLabel = LocalizedStrings.Get("ChatDetail_DocumentOpen.Label", "Open document");
            string saveLabel = LocalizedStrings.Get("ChatDetail_DocumentSaveAs.Label", "Save as…");

            var flyout = new MenuFlyout();
            var openItem = new MenuFlyoutItem
            {
                Text = openLabel,
                Icon = new FontIcon { Glyph = "\uE8E5", FontFamily = (FontFamily)Application.Current.Resources["IconFont"] }
            };
            openItem.Click += async (_, __) => await vm.OpenDocumentAsync();
            flyout.Items.Add(openItem);

            var saveItem = new MenuFlyoutItem
            {
                Text = saveLabel,
                Icon = new FontIcon { Glyph = "\uE792", FontFamily = (FontFamily)Application.Current.Resources["IconFont"] }
            };
            saveItem.Click += async (_, __) => await vm.SaveDocumentAsAsync();
            flyout.Items.Add(saveItem);

            try
            {
                // Overflow Click passes default Point — ShowAt(anchor) places under the "…" control.
                if (position == default(Point))
                {
                    flyout.ShowAt(anchor);
                }
                else
                {
                    flyout.ShowAt(anchor, position);
                }
            }
            catch
            {
                try { flyout.ShowAt(anchor); } catch { }
            }
        }

        private void OpenVideoViewer(ChatMessageViewModel messageVm)
        {
            if (messageVm == null)
            {
                return;
            }

            TryCloseImageViewer();
            ViewModel?.StopAudioPlayback();

            VideoViewerView overlay = EnsureVideoViewer();
            if (overlay == null)
            {
                return;
            }

            var viewerVm = new VideoViewerViewModel(messageVm, _strings);
            overlay.CloseRequested -= VideoViewerOverlay_CloseRequested;
            overlay.ResolveSmtcMetadata = ResolveVideoSmtcMetadata;
            overlay.ViewModel = viewerVm;
            overlay.CloseRequested += VideoViewerOverlay_CloseRequested;
            overlay.Visibility = Visibility.Visible;
        }

        private Tuple<string, string> ResolveVideoSmtcMetadata(ChatMessageViewModel messageVm)
        {
            string title;
            string artist;
            ResolveVideoOrAudioSmtcMetadata(messageVm?.Model, out title, out artist);
            return Tuple.Create(title, artist);
        }

        private void ResolveVideoOrAudioSmtcMetadata(ChatMessage message, out string title, out string artist)
        {
            var chat = ViewModel?.ActiveChat ?? _activeChat;
            bool isGroup = chat != null &&
                (chat.IsGroup ||
                 (!string.IsNullOrWhiteSpace(chat.JID) &&
                  chat.JID.IndexOf("@g.us", StringComparison.OrdinalIgnoreCase) >= 0));

            artist = "Chat";
            if (message != null)
            {
                if (message.IsFromMe)
                {
                    artist = LocalizedStrings.Get("Chat_SelfFallbackName", "You");
                }
                else if (!string.IsNullOrWhiteSpace(message.SenderName))
                {
                    artist = message.SenderName.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(chat?.Name))
                {
                    artist = chat.Name.Trim();
                }
            }

            title = isGroup
                ? (!string.IsNullOrWhiteSpace(chat?.Name) ? chat.Name.Trim() : "Group")
                : "Unison";
        }

        private void VideoViewerOverlay_CloseRequested(object sender, EventArgs e)
        {
            TryCloseVideoViewer();
        }

        private bool TryCloseVideoViewer()
        {
            VideoViewerView overlay = _videoViewerCache ?? VideoViewerOverlay;
            if (overlay == null || overlay.Visibility != Visibility.Visible)
            {
                return false;
            }

            overlay.CloseRequested -= VideoViewerOverlay_CloseRequested;
            overlay.ResolveSmtcMetadata = null;
            overlay.ViewModel = null;
            overlay.Visibility = Visibility.Collapsed;
            UnloadVideoViewerIfNeeded();
            return true;
        }

        /// <summary>Chat currently shown in the detail surface (may lag list selection during refresh).</summary>
        public ChatItem ActiveChatItem => _activeChat;

        /// <summary>
        /// Shows header/composer immediately, then loads bubbles. Prefer
        /// <see cref="PrepareActiveChatAsync"/> + <see cref="CompleteActiveChatLoadAsync"/> when
        /// the host must switch VisualState (NarrowDetail) before SQLite work.
        /// </summary>
        public async Task SetActiveChatAsync(ChatItem chat)
        {
            await PrepareActiveChatAsync(chat);
            if (chat != null && HasActiveChat)
            {
                await CompleteActiveChatLoadAsync();
            }
        }

        /// <summary>
        /// Binds title/avatar and makes the detail surface visible without waiting for messages.
        /// The host should then switch pane state and call <see cref="CompleteActiveChatLoadAsync"/>.
        /// </summary>
        public Task PrepareActiveChatAsync(ChatItem chat)
        {
            var chats = ChatsFacade;
            var contacts = Contacts;
            if (chat != null)
            {
                string canonicalJid = Jids.PeekCanonicalJid(chat.JID);
                if (!string.IsNullOrWhiteSpace(canonicalJid) &&
                    !string.Equals(canonicalJid, chat.JID, StringComparison.OrdinalIgnoreCase))
                {
                    var canonicalChat = ChatState?.Chats.FirstOrDefault(c =>
                        string.Equals(Jids.PeekCanonicalJid(c.JID), canonicalJid, StringComparison.OrdinalIgnoreCase));
                    if (canonicalChat != null)
                    {
                        chat = canonicalChat;
                    }
                    else
                    {
                        chat.JID = canonicalJid;
                    }
                }

                // Same conversation already open / loading — do not cancel in-flight load.
                // List rebuilds often replace ChatItem instances; only rebind the reference.
                if (_activeChat != null &&
                    string.Equals(
                        Jids.PeekCanonicalJid(_activeChat.JID),
                        Jids.PeekCanonicalJid(chat.JID),
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (!ReferenceEquals(_activeChat, chat))
                    {
                        WriteChatOpenDiagnostics("rebind", chat.JID, "sameChat=true; newInstance=true");
                        _activeChat.PropertyChanged -= ActiveChat_PropertyChanged;
                        _rosterUiRefresh?.Cancel();
                        _activeChat = chat;
                        _activeChat.PropertyChanged += ActiveChat_PropertyChanged;
                        chats?.SetActiveChatJid(chat.JID);
                        ViewModel?.SyncActiveChat(chat);
                        if (ActiveChatGrid.Visibility == Visibility.Visible)
                        {
                            ApplyChatTitle(chat, contacts);
                            ApplyHeaderIdentity(chat);
                        }
                    }

                    return Task.CompletedTask;
                }
            }

            // After the same-chat return: the list re-reports the open chat after every reorder,
            // and that must not close a picture the user is looking at.
            TryCloseVideoViewer();
            TryCloseImageViewer();

            _chatLoadCts?.Cancel();
            _chatLoadCts?.Dispose();
            _chatLoadCts = new CancellationTokenSource();

            if (_activeChat != null)
            {
                _activeChat.PropertyChanged -= ActiveChat_PropertyChanged;
                _rosterUiRefresh?.Cancel();
            }

            _activeChat = chat;
            chats?.SetActiveChatJid(chat?.JID);
            // Hold before bind so group roster/metadata UI applies wait behind
            // Yield + LoadMessages (500+ members were starving Mobile open by ~40s).
            if (chat != null)
            {
                App.Services?.GetService<ChatTimelineLoadPriorityGate>()
                    ?.Hold("prepare-active-chat");
            }

            // Bind only — roster/avatar enrich runs after NarrowDetail + ProgressBar paint.
            ViewModel?.BindActiveChatForOpen(chat);

            // A menu belongs to the conversation it was opened over, so a different one arriving
            // takes it down with everything else that was on screen.
            SetAttachMenuOpen(false);

            ViewModel?.ResetTimelinePaging();
            CancelPresenceAnimation();

            if (chat == null)
            {
                ClearMessageHighlight();
                ClearTimelineMessages();
                ActiveChatGrid.Visibility = Visibility.Collapsed;
                EmptyStateGrid.Visibility = Visibility.Visible;
                UpdateChatBackButtonsVisibility();
                PinnedMessageButton.Visibility = Visibility.Collapsed;
                _displayedPinnedMessage = null;
                _activePinnedMessages.Clear();
                _displayedPinnedIndex = 0;
                if (HeaderIdentity != null)
                {
                    HeaderIdentity.IsAnnouncements = false;
                }

                ApplyHeaderActions(isGroup: false, visible: false);
                return Task.CompletedTask;
            }

            _activeChat.PropertyChanged += ActiveChat_PropertyChanged;
            ActiveChatGrid.Visibility = Visibility.Visible;
            EmptyStateGrid.Visibility = Visibility.Collapsed;
            UpdateChatBackButtonsVisibility();

            ChatStatusText.Text = "";
            ChatStatusText.Opacity = 0;
            ChatStatusText.Visibility = Visibility.Collapsed;
            TitleTranslateTransform.Y = 0;

            ApplyChatTitle(chat, contacts);
            ApplyHeaderIdentity(chat);

            if (_scrollViewer == null)
            {
                _scrollViewer = FindScrollViewer(MessageListView);
                if (_scrollViewer != null)
                {
                    _scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
                    _scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
                }
            }

            ClearMessageHighlight();
            ClearTimelineMessages();
            // Same ListView/ScrollViewer across chats: VerticalOffset survives Clear+Replace.
            ResetMessageListScrollOffset();
            _stickToBottomUntilUtc = DateTime.UtcNow.AddSeconds(2.5);
            _suppressLoadMoreUntilUtc = DateTime.UtcNow.AddSeconds(2.5);

            // Mark-read is I/O; do not hold the first paint for it.
            // ProgressBar arms in Complete right after the host flips NarrowDetail.
            if (ViewModel != null)
            {
                _ = ViewModel.MarkChatOpenedAsync(chat);
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Loads the UI message window for the chat <see cref="PrepareActiveChatAsync"/> just showed.
        /// Yields one frame (a short extra wait on Mobile) so the detail pane can paint first.
        /// Holds <see cref="ChatTimelineLoadPriorityGate"/> so tip-reconcile UI does not starve SQLite.
        /// </summary>
        public async Task CompleteActiveChatLoadAsync()
        {
            ChatItem chat = _activeChat;
            ChatTimelineLoadPriorityGate timelinePriority =
                App.Services?.GetService<ChatTimelineLoadPriorityGate>();
            if (chat == null || ViewModel == null)
            {
                PreferFastTimelineLoad = false;
                await ChatOpenPaintSchedule.ReleaseTimelinePriorityAfterSettleAsync(
                    timelinePriority,
                    _isWindowsMobile).ConfigureAwait(false);
                return;
            }

            // Prepare already Held; Complete only Releases in finally (refcount).
            CancellationTokenSource loadCts = _chatLoadCts;
            try
            {
                CancellationToken token = loadCts?.Token ?? CancellationToken.None;
                if (token.IsCancellationRequested)
                {
                    WriteChatOpenDiagnostics("aborted", chat.JID, "stage=before-yield; reason=cancelled");
                    return;
                }

                // Host already flipped pane; keep ProgressBar on and let NarrowDetail paint.
                ViewModel.BeginLoadingMessages();
                await YieldForChatSurfacePaintAsync();
                if (token.IsCancellationRequested || _activeChat == null ||
                    !ReferenceEquals(_activeChat, chat))
                {
                    WriteChatOpenDiagnostics(
                        "aborted",
                        chat.JID,
                        "stage=after-yield; reason=" + DescribeChatLoadAbort(token, chat));
                    ViewModel.EndLoadingMessages();
                    return;
                }

                // Roster / avatar / strip — only after surface paint (was blocking Mobile navigate).
                ViewModel.EnrichActiveChatAfterPaint(chat, chatChanged: true);
                App.Services?.GetService<ChatOpenMetadataProbe>()?.Write(chat);

                // Mobile: list→detail waits 2s for NarrowDetail paint. Toast/deep-link skips
                // that pause so tip-swapped cannot starve LoadMessages on the dispatcher.
                if (!await AwaitTimelineMaterializeDelayAsync(token).ConfigureAwait(false) ||
                    _activeChat == null ||
                    !ReferenceEquals(_activeChat, chat))
                {
                    WriteChatOpenDiagnostics(
                        "aborted",
                        chat.JID,
                        "stage=after-materialize-delay; reason=" + DescribeChatLoadAbort(token, chat));
                    ViewModel.EndLoadingMessages();
                    return;
                }

                string requestedJid = Jids.PeekCanonicalJid(chat.JID);
                Debug.WriteLine($"[ChatDetailView] Loading messages for {requestedJid}");

                List<ChatMessage> messages;
                try
                {
                    messages = await MessagesFacade.LoadMessagesForChatAsync(requestedJid, token);
                }
                catch (OperationCanceledException)
                {
                    WriteChatOpenDiagnostics(
                        "aborted",
                        requestedJid,
                        "stage=during-load; reason=cancelled");
                    ViewModel.EndLoadingMessages();
                    return;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ChatDetailView] LoadMessagesForChatAsync failed: {ex.Message}");
                    App.Services?.GetService<IRuntimeDiagnostics>()?.RecordException("chat-open", "load-failed", ex);
                    ViewModel.EndLoadingMessages();
                    return;
                }

                if (token.IsCancellationRequested || _activeChat == null ||
                    !string.Equals(Jids.PeekCanonicalJid(_activeChat.JID), requestedJid, StringComparison.OrdinalIgnoreCase))
                {
                    WriteChatOpenDiagnostics(
                        "aborted",
                        requestedJid,
                        "stage=after-load; loaded=" + (messages?.Count ?? 0) +
                        "; reason=" + (token.IsCancellationRequested ? "cancelled" : "chat-switched"));
                    ViewModel.EndLoadingMessages();
                    return;
                }

                try
                {
                var visibleMessages = ChatDetailViewModel.TakeLastWindow(
                    messages,
                    ViewModel.InitialUiMessageWindow);
                WriteChatOpenDiagnostics(
                    "rendered",
                    requestedJid,
                    "loaded=" + (messages?.Count ?? 0) +
                    "; visible=" + visibleMessages.Count +
                    "; previewFallback=" + (visibleMessages.Count == 0));

                bool activeIsGroup = chat.IsGroup ||
                    requestedJid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
                ViewModel.StampGroupRemoteJid(visibleMessages, requestedJid);

                RecomputeMessageRuns(visibleMessages, activeIsGroup);
                ViewModel.ReplaceTimelineWindow(visibleMessages);
                UpdatePinnedBanner();

                if (visibleMessages.Count == 0)
                {
                    ChatMessage fallback = ViewModel.ApplyPreviewFallback(chat, requestedJid, activeIsGroup);
                    if (fallback != null)
                    {
                        RecomputeMessageRuns(new List<ChatMessage> { fallback }, activeIsGroup);
                        UpdatePinnedBanner();
                        Debug.WriteLine($"[ChatDetailView] Applied preview fallback for {requestedJid}");
                    }
                }
                else
                {
                    ViewModel.SyncListStripFromTimeline(chat, requestedJid, visibleMessages);
                }

                // Prepare may have deferred receipts when ChatState had no tail yet.
                _ = ViewModel.EnsurePendingMarkReadReceiptsAsync(chat);

                if (chat.IsPersonal)
                {
                    ViewModel.StopPresenceWatch();
                }
                else
                {
                    ViewModel.StartPresenceWatch(chat.JID);
                }
                }
                finally
                {
                    ViewModel.EndLoadingMessages();
                }

                // ChangeView needs scroll enabled; lock is cleared in finally above.
                if (!token.IsCancellationRequested &&
                    _activeChat != null &&
                    string.Equals(Jids.PeekCanonicalJid(_activeChat.JID), requestedJid, StringComparison.OrdinalIgnoreCase))
                {
                    ScrollToBottom();
                    _ = StickScrollToBottomOnOpenAsync(token);
                    ApplyMessageListCacheLengthIfMobile();
                    RequestVisibleParticipantAvatarsFromViewport();
                }
            }
            finally
            {
                // A concurrent Complete must not clear PreferFast while this load
                // still owns the open (Legacy SelectionChanged + ItemClick).
                if (ReferenceEquals(_chatLoadCts, loadCts))
                {
                    PreferFastTimelineLoad = false;
                }

                await ChatOpenPaintSchedule.ReleaseTimelinePriorityAfterSettleAsync(
                    timelinePriority,
                    _isWindowsMobile).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Lets the detail VisualState and header layout paint before SQLite / VM materialization.
        /// Mobile needs a real delay: one dispatcher turn is not enough for NarrowDetail to appear.
        /// </summary>
        private Task YieldForChatSurfacePaintAsync() =>
            ChatOpenPaintSchedule.YieldForSurfacePaintAsync(Dispatcher, _isWindowsMobile);

        /// <summary>
        /// Extra Mobile pause after the top ProgressBar shows and before bubbles load.
        /// Toast / deep-link / PreferFast skips this so tip-swapped cannot starve LoadMessages.
        /// </summary>
        private async Task<bool> AwaitTimelineMaterializeDelayAsync(CancellationToken token)
        {
            bool deepLinkHeld = App.Services?.GetService<ChatListDeepLinkHoldGate>()?.IsHeld == true;
            bool ok = await ChatOpenPaintSchedule.AwaitMaterializeDelayAsync(
                _isWindowsMobile,
                PreferFastTimelineLoad,
                deepLinkHeld,
                token,
                onSkipped: () =>
                {
                    if (_isWindowsMobile && (PreferFastTimelineLoad || deepLinkHeld))
                    {
                        WriteChatOpenDiagnostics(
                            "materialize-delay-skipped",
                            _activeChat?.JID,
                            "preferFast=" + PreferFastTimelineLoad + "; deepLinkHeld=" + deepLinkHeld);
                    }
                },
                onWaiting: () => WriteChatOpenDiagnostics(
                    "materialize-delay",
                    _activeChat?.JID,
                    "ms=" + (int)ChatOpenPaintSchedule.TimelineMaterializeDelay.TotalMilliseconds));
            return ok && _activeChat != null;
        }

        private string DescribeChatLoadAbort(CancellationToken token, ChatItem chat)
        {
            if (token.IsCancellationRequested)
            {
                return "cancelled";
            }

            if (_activeChat == null)
            {
                return "closed";
            }

            bool sameChat = string.Equals(
                Jids.PeekCanonicalJid(_activeChat.JID),
                Jids.PeekCanonicalJid(chat?.JID),
                StringComparison.OrdinalIgnoreCase);
            return sameChat ? "same-chat-new-instance" : "chat-switched";
        }

        private void WriteChatOpenDiagnostics(string eventName, string jid, string details)
        {
            try
            {
                App.Services?.GetService<IRuntimeDiagnostics>()?.Write(
                    "chat-open",
                    eventName,
                    "chat=" + DiagnosticJidMask.Apply(jid) +
                    "; mobile=" + _isWindowsMobile +
                    "; " + details);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] chat-open diagnostics failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Flushed on every write: the scroll-up crash on Mobile kills the process before the
        /// journal's 2 s timer, and the next launch only keeps what reached runtime-previous.log.
        /// </summary>
        private void WriteTimelineDiagnostics(string eventName, string details, Exception exception = null)
        {
            try
            {
                IRuntimeDiagnostics diagnostics = App.Services?.GetService<IRuntimeDiagnostics>();
                if (diagnostics == null)
                {
                    return;
                }

                string line =
                    "rows=" + (_messages?.Count ?? 0) +
                    "; offset=" + (_scrollViewer?.VerticalOffset ?? -1).ToString("0") +
                    "; extent=" + (_scrollViewer?.ExtentHeight ?? -1).ToString("0") +
                    "; viewport=" + (_scrollViewer?.ViewportHeight ?? -1).ToString("0") +
                    "; memMB=" + (Windows.System.MemoryManager.AppMemoryUsage / (1024UL * 1024UL)) +
                    "/" + (Windows.System.MemoryManager.AppMemoryUsageLimit / (1024UL * 1024UL)) +
                    "; " + details;

                if (exception != null)
                {
                    diagnostics.RecordException("timeline", eventName, exception, line);
                }
                else
                {
                    diagnostics.Write("timeline", eventName, line);
                }

                _ = diagnostics.FlushAsync("timeline");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] timeline diagnostics failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Drops a leftover VerticalOffset from the previous chat. Without this, opening another
        /// conversation reuses the same absolute offset and looks "stuck" mid-timeline.
        /// </summary>
        private void ResetMessageListScrollOffset()
        {
            EnsureMessageListScrollViewer();
            if (_scrollViewer == null)
            {
                return;
            }

            try
            {
                _scrollViewer.ChangeView(null, 0, null, true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] ResetMessageListScrollOffset: " + ex.Message);
            }
        }

        /// <summary>
        /// Opening a chat must land on the newest bubble. One ScrollToBottom is not enough:
        /// virtualization realizes heights after the first ChangeView, and KeepItemsInView can
        /// leave the viewport where the previous chat was. Retry until near-bottom or cancelled.
        /// </summary>
        private async Task StickScrollToBottomOnOpenAsync(CancellationToken token)
        {
            try
            {
                int[] delaysMs = { 50, 120, 200, 350 };
                for (int i = 0; i < delaysMs.Length; i++)
                {
                    await Task.Delay(delaysMs[i]);
                    if (token.IsCancellationRequested || _activeChat == null || _messages == null ||
                        _messages.Count == 0)
                    {
                        return;
                    }

                    ScrollToBottom();
                    if (IsNearBottom())
                    {
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] StickScrollToBottomOnOpenAsync: " + ex.Message);
            }
        }

        private void ClearTimelineMessages()
        {
            if (ViewModel != null)
            {
                ViewModel.ClearTimeline();
                return;
            }

            if (_messages == null)
            {
                return;
            }

            for (int i = 0; i < _messages.Count; i++)
            {
                _messages[i]?.Detach();
            }

            _messages.Clear();
        }

        private RosterUiRefreshCoalescer _rosterUiRefresh;

        private RosterUiRefreshCoalescer RosterUiRefresh =>
            _rosterUiRefresh ?? (_rosterUiRefresh = new RosterUiRefreshCoalescer(
                Dispatcher,
                () => ViewModel?.IsTimelineBusy == true,
                () => _activeChat?.JID,
                RefreshRosterDependentTimeline,
                App.Services?.GetService<IRuntimeDiagnostics>()));

        /// <summary>
        /// Sender names / runs depend on the roster. Presence is not restarted here: it already
        /// started on open and is idempotent per chat.
        /// </summary>
        private void RefreshRosterDependentTimeline()
        {
            if (_messages == null || _messages.Count == 0 || _activeChat == null || ViewModel == null)
            {
                return;
            }

            bool isGroup = _activeChat.IsGroup ||
                (!string.IsNullOrWhiteSpace(_activeChat.JID) &&
                 _activeChat.JID.IndexOf("@g.us", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isGroup)
            {
                return;
            }

            ViewModel.RebuildParticipantLookup();
            RecomputeMessageRuns(_messages, isGroup: true);
        }

        private void ActiveChat_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_activeChat == null)
            {
                return;
            }

            if (e.PropertyName == nameof(ChatItem.Name) ||
                e.PropertyName == nameof(ChatItem.IsCommunityAnnounce) ||
                e.PropertyName == nameof(ChatItem.LinkedParentJid) ||
                e.PropertyName == nameof(ChatItem.LinkedParentDisplayName))
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    ApplyChatTitle(_activeChat, Contacts);
                });
            }
            else if (e.PropertyName == nameof(ChatItem.GroupMembers) ||
                     e.PropertyName == nameof(ChatItem.MentionLookup))
            {
                RosterUiRefresh.Request();
            }
            else if (e.PropertyName == nameof(ChatItem.AvatarUrl) ||
                     e.PropertyName == nameof(ChatItem.AvatarHighUrl) ||
                     e.PropertyName == nameof(ChatItem.Kind) ||
                     e.PropertyName == nameof(ChatItem.IsGroup) ||
                     e.PropertyName == nameof(ChatItem.IsCommunityAnnounce))
            {
                _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    ApplyHeaderIdentity(_activeChat);
                });
            }
        }

        private void ApplyHeaderIdentity(ChatItem chat)
        {
            if (chat == null || HeaderIdentity == null)
            {
                ApplyHeaderActions(isGroup: false, visible: false);
                return;
            }

            bool isGroup = chat.IsGroup
                || (!string.IsNullOrWhiteSpace(chat.JID)
                    && chat.JID.IndexOf("@g.us", StringComparison.OrdinalIgnoreCase) >= 0);

            HeaderIdentity.IsAnnouncements = chat.IsCommunityAnnounce;
            ApplyHeaderActions(isGroup, visible: true, showContactCalls: !chat.IsPersonal);
        }

        private bool _showContactCallButtons = true;

        private void ApplyHeaderActions(bool isGroup, bool visible, bool showContactCalls = true)
        {
            _showContactCallButtons = showContactCalls;
            if (ContactHeaderActions != null)
            {
                ContactHeaderActions.Visibility = visible && !isGroup
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (GroupHeaderActions != null)
            {
                GroupHeaderActions.Visibility = visible && isGroup
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            SyncContactCallButtonsVisibility();
        }

        /// <summary>
        /// Notes-to-self never shows voice/video. Re-applied after AdaptiveTrigger width flips.
        /// </summary>
        private void SyncContactCallButtonsVisibility()
        {
            Visibility callVisibility = _showContactCallButtons && !IsCompactHeaderCallLayout()
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (ContactVideoCallButton != null)
            {
                ContactVideoCallButton.Visibility = callVisibility;
            }

            if (ContactAudioCallButton != null)
            {
                ContactAudioCallButton.Visibility = callVisibility;
            }
        }

        /// <summary>
        /// Groups/direct use resolved labels; Personal uses <see cref="ChatItem.GetNameResolved"/>
        /// (marker via <see cref="IStringResources"/>) with optional Runs + subtitle.
        /// </summary>
        private void ApplyChatTitle(ChatItem chat, IContactService service)
        {
            if (chat == null || ChatTitleText == null)
            {
                return;
            }

            if (CommunityChatDetailHeader.TryShow(
                    chat,
                    _strings,
                    TitleStatusPanel,
                    CommunityTitlePanel,
                    CommunityTitleText,
                    CommunityGroupSubtitleText))
            {
                return;
            }

            CommunityChatDetailHeader.Hide(TitleStatusPanel, CommunityTitlePanel);

            bool isGroup = chat.IsGroup
                || (!string.IsNullOrWhiteSpace(chat.JID)
                    && chat.JID.IndexOf("@g.us", StringComparison.OrdinalIgnoreCase) >= 0);

            if (chat.IsPersonal)
            {
                string baseName = SelfChatNaming.StripMarker(chat.Name);
                if (string.IsNullOrWhiteSpace(baseName) && service != null)
                {
                    baseName = SelfChatNaming.StripMarker(service.ResolveDisplayName(chat.JID, "header"));
                }

                SetTitleWithSelfMarker(baseName);
                ShowPersonalSubtitle();
                return;
            }

            if (isGroup &&
                (chat.IsCommunityAnnounce || !string.IsNullOrWhiteSpace(chat.Name)))
            {
                SetTitlePlain(chat.GetNameResolved(_strings));
                return;
            }

            string display = service != null
                ? DirectChatHeaderName.Pick(service.ResolveDisplayName(chat.JID, "header"), chat.Name, chat.JID)
                : chat.GetNameResolved(_strings);
            SetTitlePlain(display);
        }

        private void SetTitlePlain(string text)
        {
            ChatTitleText.Inlines.Clear();
            ChatTitleText.Text = text ?? string.Empty;
        }

        private void SetTitleWithSelfMarker(string baseName)
        {
            ChatTitleText.Text = string.Empty;
            ChatTitleText.Inlines.Clear();

            string fallback = _strings != null
                ? _strings.Get("Chat_SelfFallbackName", "You")
                : "You";
            string marker = _strings != null
                ? _strings.Get("Chat_SelfMarker", "(You)")
                : "(You)";

            string name = string.IsNullOrWhiteSpace(baseName) ? fallback : baseName.Trim();

            var nameRun = new Windows.UI.Xaml.Documents.Run { Text = name };
            var markerRun = new Windows.UI.Xaml.Documents.Run
            {
                Text = " " + marker,
                FontWeight = Windows.UI.Text.FontWeights.Normal
            };

            if (ChatStatusText?.Foreground != null)
            {
                markerRun.Foreground = ChatStatusText.Foreground;
            }

            ChatTitleText.Inlines.Add(nameRun);
            ChatTitleText.Inlines.Add(markerRun);
        }

        private void ShowPersonalSubtitle()
        {
            if (ChatStatusText == null)
            {
                return;
            }

            ChatStatusText.Text = _strings != null
                ? _strings.Get("ChatDetail_PersonalSubtitle.Text", "Messages to myself")
                : "Messages to myself";
            ChatStatusText.Opacity = 1;
            ChatStatusText.Visibility = Visibility.Visible;
            if (TitleTranslateTransform != null)
            {
                TitleTranslateTransform.Y = 0;
            }
        }

        private void ScrollToBottomButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel?.IsDetachedFromEnd != true)
            {
                ScrollToBottom();
                return;
            }

            _stickToBottomUntilUtc = DateTime.UtcNow.AddSeconds(2);
            if (_isSyncingFromService)
            {
                _syncRequestedAgain = true;
                return;
            }

            _ = SyncMessagesFromServiceAsync();
        }

        private void ScrollToBottom()
        {
            if (_messages.Count == 0)
            {
                return;
            }

            _suppressLoadMoreUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            EnsureMessageListScrollViewer();

            var last = _messages[_messages.Count - 1];
            TryScrollIntoView(last);
            ApplyScrollToMaxOffset();

            // One deferred correction after layout so the new bubble's realized height is included.
            // Fire-and-forget on the dispatcher: any exception here (e.g. ScrollIntoView's
            // well-known E_FAIL when the container isn't generated yet — more frequent on
            // slower/older ListView virtualization such as Windows 10 Mobile) has no awaiter,
            // so it must be swallowed here or it becomes a fatal unhandled exception.
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, async () =>
            {
                try
                {
                    await Task.Delay(120);
                    if (_messages.Count == 0)
                    {
                        return;
                    }

                    var currentLast = _messages[_messages.Count - 1];
                    TryScrollIntoView(currentLast);
                    ApplyScrollToMaxOffset();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[ChatDetailView] Deferred ScrollToBottom correction failed: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// <see cref="ListViewBase.ScrollIntoView(object, ScrollIntoViewAlignment)"/> can throw
        /// COMException (E_FAIL) when called right after items are inserted and the container
        /// hasn't been generated yet — observed reliably on Windows 10 Mobile. Never let it
        /// escape as an unhandled exception (it would tear down the whole app via
        /// App.UnhandledException).
        /// </summary>
        private void TryScrollIntoView(object item, ScrollIntoViewAlignment alignment = ScrollIntoViewAlignment.Leading)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                MessageListView.ScrollIntoView(item, alignment);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] ScrollIntoView failed: " + ex.Message);
            }
        }

        private void EnsureMessageListScrollViewer()
        {
            if (_scrollViewer != null)
            {
                return;
            }

            _scrollViewer = FindScrollViewer(MessageListView);
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
                _scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
            }
        }

        private void ApplyScrollToMaxOffset()
        {
            if (_scrollViewer == null)
            {
                EnsureMessageListScrollViewer();
            }

            if (_scrollViewer == null)
            {
                return;
            }

            double target = Math.Max(0, _scrollViewer.ExtentHeight - _scrollViewer.ViewportHeight);
            if (Math.Abs(_scrollViewer.VerticalOffset - target) > 0.5)
            {
                _scrollViewer.ChangeView(null, target, null, true);
            }

            UpdateScrollToBottomButton();
        }

        /// <summary>
        /// Keeps the viewport glued to the max offset while the optimistic bubble
        /// is inserted and laid out after an outgoing send.
        /// </summary>
        private async Task StickScrollToBottomAfterSendAsync()
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, ScrollToBottom);
                await Task.Delay(80);
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_messages.Count > 0)
                    {
                        TryScrollIntoView(_messages[_messages.Count - 1]);
                    }
                    ApplyScrollToMaxOffset();
                });
                await Task.Delay(200);
                if (DateTime.UtcNow <= _stickToBottomUntilUtc)
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Low, ApplyScrollToMaxOffset);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] StickScrollToBottomAfterSendAsync: " + ex.Message);
            }
        }

        private ChatMessageViewModel ToVm(ChatMessage message)
        {
            if (message == null) return null;
            return ViewModel != null
                ? ViewModel.CreateMessageVm(message)
                : _messageFactory.Create(message);
        }

        private static ChatMessage UnwrapMessage(object dataContext)
        {
            var vm = dataContext as ChatMessageViewModel;
            if (vm != null) return vm.Model;
            return dataContext as ChatMessage;
        }

        private void RecomputeMessageRuns(IList<ChatMessageViewModel> messages, bool isGroup = false)
        {
            if (messages == null || messages.Count == 0)
            {
                return;
            }

            var models = new List<ChatMessage>(messages.Count);
            for (int i = 0; i < messages.Count; i++)
            {
                models.Add(messages[i]?.Model);
            }

            RecomputeMessageRuns(models, isGroup);
        }

        private void RecomputeMessageRuns(IList<ChatMessage> messages, bool isGroup = false)
        {
            if (ViewModel == null)
            {
                return;
            }

            ChatItem chat = _activeChat ?? ViewModel.ActiveChat;
            if (!isGroup && chat != null)
            {
                isGroup = chat.IsGroup ||
                    (chat.JID != null && chat.JID.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase));
            }

            ViewModel.ApplyMessageRunLayout(messages, isGroup, chat);
        }

        /// <summary>
        /// Relabels Hoje/Ontem after local midnight. Timer lives here (WinRT); Core stays clock-free.
        /// </summary>
        private void StartDateSeparatorTimer()
        {
            if (_dateSeparatorTimer == null)
            {
                _dateSeparatorTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMinutes(1)
                };
                _dateSeparatorTimer.Tick += DateSeparatorTimer_Tick;
            }

            _dateSeparatorTimerDay = DateTime.Today;
            _dateSeparatorTimer.Start();
        }

        private void StopDateSeparatorTimer()
        {
            _dateSeparatorTimer?.Stop();
        }

        private void DateSeparatorTimer_Tick(object sender, object e)
        {
            if (DateTime.Today == _dateSeparatorTimerDay)
            {
                return;
            }

            _dateSeparatorTimerDay = DateTime.Today;
            ViewModel?.RefreshDateSeparators();
        }

        private void MessageService_ChatMessagesChanged(object sender, string updatedJid)
        {
            if (_activeChat == null || string.IsNullOrWhiteSpace(updatedJid))
            {
                return;
            }

            string activeCanonical = Jids.PeekCanonicalJid(_activeChat.JID);
            string updatedCanonical = Jids.PeekCanonicalJid(updatedJid);
            if (!string.Equals(activeCanonical, updatedCanonical, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_isSyncingFromService)
            {
                _syncRequestedAgain = true;
                return;
            }

            _ = SyncMessagesFromServiceAsync();
        }


        private bool IsNearBottom()
        {
            if (_scrollViewer == null)
            {
                return true;
            }

            return (_scrollViewer.ExtentHeight - (_scrollViewer.VerticalOffset + _scrollViewer.ViewportHeight)) < 120;
        }

        /// <summary>
        /// Jump-to-latest chip: send bar visible (not recording / attach / group-lock)
        /// and the viewport is not already at the max vertical offset.
        /// </summary>
        private void UpdateScrollToBottomButton()
        {
            if (ScrollToBottomButton == null)
            {
                return;
            }

            bool sendBarVisible =
                !_attachMenuOpen &&
                ViewModel?.IsRecording != true &&
                ViewModel?.IsGroupLockedForMessages != true &&
                ViewModel?.IsNoLongerGroupParticipant != true &&
                ComposerHost != null &&
                ComposerHost.Visibility == Visibility.Visible;

            bool awayFromBottom = false;
            if (_scrollViewer != null)
            {
                double maxOffset = Math.Max(0, _scrollViewer.ExtentHeight - _scrollViewer.ViewportHeight);
                awayFromBottom = maxOffset > 8 &&
                    (_scrollViewer.VerticalOffset + 120) < maxOffset;
            }

            ScrollToBottomButton.Visibility = sendBarVisible && (awayFromBottom || ViewModel?.IsDetachedFromEnd == true)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private bool ShouldStickScrollToBottom() =>
            DateTime.UtcNow <= _stickToBottomUntilUtc || IsNearBottom();

        /// <summary>
        /// A window trimmed by load-more ends before the latest message, so resting at its bottom is
        /// not following the chat; only an explicit jump (send, the chip) is.
        /// </summary>
        private bool IsFollowingTimelineEnd() =>
            ViewModel?.IsDetachedFromEnd == true
                ? DateTime.UtcNow <= _stickToBottomUntilUtc
                : ShouldStickScrollToBottom();

        private async Task SyncMessagesFromServiceAsync()
        {
            if (_activeChat == null || _isSyncingFromService)
            {
                return;
            }

            _isSyncingFromService = true;
            string requestedJid = Jids.PeekCanonicalJid(_activeChat.JID);
            try
            {
                bool stickToBottom = IsFollowingTimelineEnd();
                CancellationToken token = _chatLoadCts?.Token ?? CancellationToken.None;
                List<ChatMessage> serviceMessages = await MessagesFacade
                    .LoadRecentMessagesForSyncAsync(requestedJid, token)
                    .ConfigureAwait(false);
                if (_activeChat == null ||
                    !string.Equals(Jids.PeekCanonicalJid(_activeChat.JID), requestedJid, StringComparison.OrdinalIgnoreCase) ||
                    serviceMessages == null || serviceMessages.Count == 0)
                {
                    return;
                }

                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_activeChat == null ||
                        !string.Equals(Jids.PeekCanonicalJid(_activeChat.JID), requestedJid, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    try
                    {
                        bool followingEnd = stickToBottom || IsFollowingTimelineEnd();
                        bool changed;
                        if (HistoryListUiRefresh.ShouldReplaceTimelineOnHistorySync(
                                _messages.Count,
                                ViewModel.InitialUiMessageWindow))
                        {
                            var window = ChatDetailViewModel.TakeLastWindow(
                                serviceMessages,
                                ViewModel.InitialUiMessageWindow);
                            ViewModel.StampGroupRemoteJid(window, requestedJid);
                            ViewModel.ReplaceTimelineWindow(window);
                            changed = true;
                            followingEnd = true;
                        }
                        else
                        {
                            changed = ViewModel.MergeTimelineFromService(
                                serviceMessages,
                                requestedJid,
                                followingEnd);
                        }

                        UpdatePinnedBanner();

                        if (changed)
                        {
                            bool isGroup = _activeChat.IsGroup ||
                                requestedJid.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
                            RecomputeMessageRuns(_messages, isGroup);
                            if (followingEnd)
                            {
                                ScrollToBottom();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[ChatDetailView] Timeline merge failed: " + ex.Message);
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ChatDetailView] SyncMessagesFromServiceAsync failed: {ex.Message}");
            }
            finally
            {
                _isSyncingFromService = false;
                if (_syncRequestedAgain)
                {
                    _syncRequestedAgain = false;
                    _ = SyncMessagesFromServiceAsync();
                }
            }
        }

        private void MessageInput_Paste(object sender, TextControlPasteEventArgs e)
        {
            ChatDetailClipboardPaste.OnPaste(ViewModel, e);
        }

        private void MessageInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            var box = sender as ChatComposerInput;
            if (MentionComposerInput.OnKeyDown(ViewModel, box, e))
            {
                return;
            }

            if (ChatDetailClipboardPaste.OnKeyDown(ViewModel, e))
            {
                return;
            }

            if (e.Key != Windows.System.VirtualKey.Enter)
            {
                return;
            }

            // Shift+Enter inserts a newline (AcceptsReturn is false so Enter alone can send).
            var shift = Window.Current.CoreWindow
                .GetKeyState(Windows.System.VirtualKey.Shift);
            if ((shift & Windows.UI.Core.CoreVirtualKeyStates.Down) ==
                Windows.UI.Core.CoreVirtualKeyStates.Down)
            {
                if (box == null)
                {
                    return;
                }

                int start = box.CaretIndex;
                string text = box.GetPlainText() ?? string.Empty;
                string next = text.Insert(Math.Min(start, text.Length), "\n");
                box.BoundText = next;
                box.CaretIndex = start + 1;
                e.Handled = true;
                return;
            }

            if (ViewModel?.SendMessageCommand == null ||
                !ViewModel.SendMessageCommand.CanExecute(null))
            {
                return;
            }

            e.Handled = true;
            ViewModel.SendMessageCommand.Execute(null);
        }

        private void MessageInput_GotFocus(object sender, RoutedEventArgs e)
        {
            ViewModel?.OnComposerFocused();
        }

        private void MessageInput_SelectionChanged(object sender, RoutedEventArgs e)
        {
            MentionComposerInput.OnSelectionChanged(ViewModel, sender as ChatComposerInput);
        }

        private void MentionSuggestList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var choice = e.ClickedItem as MentionChoice;
            if (choice == null || ViewModel == null)
            {
                return;
            }

            ViewModel.AcceptMention(choice);
            if (ViewModel.MentionInsertCaret >= 0)
            {
                MessageInput.CaretIndex = ViewModel.MentionInsertCaret;
                MessageInput.FocusProgrammatic();
            }
        }

        /// <summary>
        /// Keeps Auto height: if something stamps a fixed Height, clear it so wrap can grow again.
        /// </summary>
        private void MessageInput_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var box = sender as ChatComposerInput;
            if (box == null || double.IsNaN(box.Height))
            {
                return;
            }

            box.Height = double.NaN;
        }

        private void UpdatePinnedBanner()
        {
            DateTime now = DateTime.UtcNow;
            string previousId = _displayedPinnedMessage?.Id;
            _activePinnedMessages = _messages
                .Where(m => m != null && m.IsPinned && (!m.PinExpiresAtUtc.HasValue || m.PinExpiresAtUtc.Value > now))
                .OrderByDescending(m => m.PinnedAtUtc ?? DateTime.MinValue)
                .Take(3)
                .ToList();

            if (_activePinnedMessages.Count == 0)
            {
                _displayedPinnedMessage = null;
                _displayedPinnedIndex = 0;
                PinnedMessageButton.Visibility = Visibility.Collapsed;
                PinnedMessageTitleText.Text = LocalizedStrings.Get("ChatDetail_Pinned.Text");
                EmojiRichRuns.SetTextBlock(PinnedMessagePreviewText, string.Empty);
                return;
            }

            int previousIndex = !string.IsNullOrWhiteSpace(previousId)
                ? _activePinnedMessages.FindIndex(m => string.Equals(m?.Id, previousId, StringComparison.Ordinal))
                : -1;
            _displayedPinnedIndex = previousIndex >= 0 ? previousIndex : 0;
            ShowPinnedBannerItem();
        }

        private void ShowPinnedBannerItem()
        {
            if (_activePinnedMessages == null || _activePinnedMessages.Count == 0)
            {
                PinnedMessageButton.Visibility = Visibility.Collapsed;
                return;
            }

            if (_displayedPinnedIndex < 0 || _displayedPinnedIndex >= _activePinnedMessages.Count)
            {
                _displayedPinnedIndex = 0;
            }

            _displayedPinnedMessage = _activePinnedMessages[_displayedPinnedIndex];
            string preview = _displayedPinnedMessage.Caption;
            if (string.IsNullOrWhiteSpace(preview)) preview = _displayedPinnedMessage.Content;
            // Mentions resolve to display names and emoji get the packaged face, but links stay
            // inert: the banner is a Button whose tap jumps to the pinned message, and a live
            // Hyperlink inside it would swallow that gesture.
            EmojiRichRuns.SetTextBlock(
                PinnedMessagePreviewText,
                string.IsNullOrWhiteSpace(preview)
                    ? "[Mídia]"
                    : CommentRichService.FormatMentionsPlain(
                        preview.Replace("\r", " ").Replace("\n", " "),
                        _displayedPinnedMessage.MentionedJids,
                        _displayedPinnedMessage.MentionLookup));
            PinnedMessageTitleText.Text = _activePinnedMessages.Count > 1
                ? LocalizedStrings.Format("ChatDetail_PinnedIndex", _displayedPinnedIndex + 1, _activePinnedMessages.Count)
                : LocalizedStrings.Get("ChatDetail_Pinned.Text");
            PinnedMessageButton.Visibility = Visibility.Visible;
        }

        private void PinnedMessageButton_Click(object sender, RoutedEventArgs e)
        {
            if (_displayedPinnedMessage == null) return;

            TryScrollIntoView(_displayedPinnedMessage);
            if (_activePinnedMessages.Count > 1)
            {
                _displayedPinnedIndex = (_displayedPinnedIndex + 1) % _activePinnedMessages.Count;
                ShowPinnedBannerItem();
            }
        }

        /// <summary>Invoked from <see cref="Templates.MessageTemplates"/> when group author name/avatar is tapped.</summary>
        public void OnGroupParticipantTapped(object sender, TappedRoutedEventArgs e)
        {
            var sourceVm = (sender as FrameworkElement)?.DataContext as ChatMessageViewModel;
            string jid = sourceVm?.ParticipantJid;
            if (string.IsNullOrWhiteSpace(jid) || ViewModel == null)
            {
                return;
            }

            ViewModel.OpenGroupMemberInfoByJid(jid, sourceVm?.SenderName);
            e.Handled = true;
        }

        /// <summary>Invoked from <see cref="Templates.MessageTemplates"/> when the quote author name is tapped.</summary>
        public void OnQuotedAuthorTapped(object sender, TappedRoutedEventArgs e)
        {
            if (ViewModel == null || ViewModel.ActiveChat?.IsGroup != true)
            {
                return;
            }

            string participantJid = ResolveQuotedParticipantJid(sender);
            string senderName = ResolveQuotedSenderName(sender);
            if (string.IsNullOrWhiteSpace(participantJid) && string.IsNullOrWhiteSpace(senderName))
            {
                return;
            }

            ViewModel.OpenQuotedAuthor(participantJid, senderName);
            e.Handled = true;
        }

        /// <summary>Invoked from <see cref="Templates.MessageTemplates"/> when the quote/reply block is tapped.</summary>
        public void OnQuotedMessageTapped(object sender, TappedRoutedEventArgs e)
        {
            string quotedId = ResolveQuotedMessageId(sender);
            if (string.IsNullOrWhiteSpace(quotedId) || ViewModel == null)
            {
                return;
            }

            e.Handled = true;
            _ = NavigateToQuotedMessageAsync(quotedId);
        }

        private async Task NavigateToQuotedMessageAsync(string quotedMessageId)
        {
            if (ViewModel == null || string.IsNullOrWhiteSpace(quotedMessageId))
            {
                return;
            }

            ChatMessageViewModel target = ViewModel.FindMessageById(quotedMessageId);
            if (target == null)
            {
                CancellationToken token = _chatLoadCts?.Token ?? CancellationToken.None;
                try
                {
                    target = await ViewModel.NavigateToQuotedMessageAsync(quotedMessageId, cancellationToken: token)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (target != null && _activeChat != null)
                {
                    bool isGroup = _activeChat.IsGroup ||
                        _activeChat.JID.EndsWith("@g.us", StringComparison.OrdinalIgnoreCase);
                    RecomputeMessageRuns(_messages, isGroup);
                }
            }

            if (target == null)
            {
                return;
            }

            TryScrollIntoView(target);
            await FlashMessageHighlightAsync(target).ConfigureAwait(true);
        }

        /// <summary>
        /// Resolves the quoted stanza id from <see cref="FrameworkElement.Tag"/> or bubble VM
        /// (walks up so strip / name taps share the same id).
        /// </summary>
        private static string ResolveQuotedMessageId(object sender)
        {
            var current = sender as DependencyObject;
            while (current != null)
            {
                var fe = current as FrameworkElement;
                if (fe != null)
                {
                    if (fe.Tag is string tagId &&
                        !string.IsNullOrWhiteSpace(tagId) &&
                        tagId.IndexOf('@') < 0)
                    {
                        return tagId;
                    }

                    if (fe.DataContext is ChatMessageViewModel vm && !string.IsNullOrWhiteSpace(vm.QuotedMessageId))
                    {
                        return vm.QuotedMessageId;
                    }
                }

                current = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        /// <summary>
        /// Resolves quoted author JID from <see cref="FrameworkElement.Tag"/> or bubble VM.
        /// </summary>
        private static string ResolveQuotedParticipantJid(object sender)
        {
            var current = sender as DependencyObject;
            while (current != null)
            {
                var fe = current as FrameworkElement;
                if (fe != null)
                {
                    if (fe.Tag is string tagJid && tagJid.IndexOf('@') >= 0)
                    {
                        return tagJid;
                    }

                    if (fe.DataContext is ChatMessageViewModel vm &&
                        !string.IsNullOrWhiteSpace(vm.QuotedParticipantJid))
                    {
                        return vm.QuotedParticipantJid;
                    }
                }

                current = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        private static string ResolveQuotedSenderName(object sender)
        {
            var current = sender as DependencyObject;
            while (current != null)
            {
                if (current is FrameworkElement fe &&
                    fe.DataContext is ChatMessageViewModel vm &&
                    !string.IsNullOrWhiteSpace(vm.QuotedSenderName))
                {
                    return vm.QuotedSenderName;
                }

                current = Windows.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        private async Task FlashMessageHighlightAsync(ChatMessageViewModel target)
        {
            if (target == null) return;

            ClearMessageHighlight();

            int generation = ++_highlightGeneration;
            _highlightedMessage = target;
            target.IsHighlighted = true;

            try
            {
                await Task.Delay(1100);
            }
            catch
            {
                // Ignore — delay is only for UI timing.
            }

            if (generation != _highlightGeneration || _highlightedMessage != target)
            {
                return;
            }

            target.IsHighlighted = false;
            _highlightedMessage = null;
        }

        private void ClearMessageHighlight()
        {
            _highlightGeneration++;
            if (_highlightedMessage != null)
            {
                _highlightedMessage.IsHighlighted = false;
                _highlightedMessage = null;
            }
        }

        /// <summary>Invoked from <see cref="Templates.MessageTemplates"/> (external DataTemplate events).</summary>
        public void OnMessageBubbleRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (!_bubbleContextGate.TryBeginFromRightTap())
            {
                return;
            }

            ShowMessageActions(sender as FrameworkElement);
        }

        /// <summary>Invoked from <see cref="Templates.MessageTemplates"/> (external DataTemplate events).</summary>
        public void OnMessageBubbleHolding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState != Windows.UI.Input.HoldingState.Started)
            {
                return;
            }

            e.Handled = true;
            if (!_bubbleContextGate.TryBeginFromHold())
            {
                return;
            }

            ShowMessageActions(sender as FrameworkElement);
        }

        private void ShowMessageActions(FrameworkElement anchor)
        {
            var vm = anchor?.DataContext as ChatMessageViewModel;
            var message = vm?.Model ?? UnwrapMessage(anchor?.DataContext);
            if (message == null || _activeChat == null || string.IsNullOrWhiteSpace(message.Id) || ViewModel == null)
            {
                return;
            }

            if (vm == null)
            {
                vm = ViewModel.CreateMessageVm(message);
            }

            // A failed send has no peer copy yet — no reactions, only copy / delete / resend.
            if (!message.IsSendFailed)
            {
                MessageReactionContextChrome.Show(
                    anchor,
                    message,
                    ViewModel,
                    openFullPicker: OpenReactionEmojiDock);
            }

            ViewModel.SelectMessage(vm);
        }

        private void ReactionEmojiCloseButton_Click(object sender, RoutedEventArgs e) =>
            SetReactionEmojiDockOpen(false);

        private async void ReactionEmojiPanel_GlyphPicked(object sender, string glyph)
        {
            ChatMessage target = _reactionPickTarget;
            SetReactionEmojiDockOpen(false);
            if (ViewModel == null || target == null || string.IsNullOrWhiteSpace(glyph))
            {
                return;
            }

            await ViewModel.ReactToMessageAsync(target, glyph);
        }

        private void OpenReactionEmojiDock(ChatMessage message)
        {
            if (message == null || ViewModel == null)
            {
                return;
            }

            _reactionPickTarget = message;
            _ = ViewModel.EnsureEmojiCatalogForReactionPickerAsync();
            SetReactionEmojiDockOpen(true);
        }

        private void SetReactionEmojiDockOpen(bool open)
        {
            if (_reactionEmojiDockOpen == open)
            {
                return;
            }

            if (open)
            {
                if (ViewModel != null)
                {
                    ViewModel.IsReactionDockOpen = true;
                }

                Bindings.Update();
                FrameworkElement dock = ReactionEmojiDock
                    ?? FindName("ReactionEmojiDock") as FrameworkElement;
                if (dock == null)
                {
                    return;
                }

                if (_attachMenuOpen)
                {
                    _attachMenuOpen = false;
                    if (_attachMenuStoryboard != null)
                    {
                        _attachMenuStoryboard.Stop();
                        _attachMenuStoryboard = null;
                    }

                    if (AttachMenuBar != null)
                    {
                        AttachMenuBar.Visibility = Visibility.Collapsed;
                    }

                    if (ViewModel != null)
                    {
                        ViewModel.IsAttachMenuOpen = false;
                    }

                    Bindings.Update();
                }

                // Reaction chrome + Legacy command bar share the bubble hold; dock replaces the bar.
                ViewModel?.DismissMessageActions();
                ViewModel?.CloseStickerBox();
            }
            else if (ReactionEmojiDock == null)
            {
                _reactionEmojiDockOpen = false;
                _reactionPickTarget = null;
                if (ViewModel != null)
                {
                    ViewModel.IsReactionDockOpen = false;
                }

                Bindings.Update();
                return;
            }

            _reactionEmojiDockOpen = open;
            if (!_attachMenuOpen)
            {
                VisualStateManager.GoToState(
                    this,
                    open ? "AttachMenuOpen" : "AttachMenuClosed",
                    true);
            }

            if (_reactionEmojiDockStoryboard != null)
            {
                _reactionEmojiDockStoryboard.Stop();
                _reactionEmojiDockStoryboard = null;
            }

            if (open)
            {
                ReactionEmojiDock.Visibility = Visibility.Visible;
                ReactionEmojiDock.UpdateLayout();
            }
            else
            {
                _reactionPickTarget = null;
            }

            double distance = ReactionEmojiDock.ActualHeight;
            if (distance <= 0)
            {
                distance = 380;
            }

            var slide = new DoubleAnimation
            {
                From = open ? distance : 0,
                To = open ? 0 : distance,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EasingFunction = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            Storyboard.SetTarget(slide, ReactionEmojiDock);
            Storyboard.SetTargetProperty(slide, "(UIElement.RenderTransform).(TranslateTransform.Y)");
            _reactionEmojiDockStoryboard = new Storyboard();
            _reactionEmojiDockStoryboard.Children.Add(slide);
            if (!open)
            {
                _reactionEmojiDockStoryboard.Completed += (s, e) =>
                {
                    if (_reactionEmojiDockOpen)
                    {
                        return;
                    }

                    if (ReactionEmojiDock != null)
                    {
                        ReactionEmojiDock.Visibility = Visibility.Collapsed;
                    }

                    if (ViewModel != null)
                    {
                        ViewModel.IsReactionDockOpen = false;
                    }

                    Bindings.Update();
                };
            }

            _reactionEmojiDockStoryboard.Begin();
        }

        private void MessageActionsScrim_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (!_bubbleContextGate.ShouldDismissFromScrim(DateTime.UtcNow))
            {
                return;
            }

            ViewModel?.DismissMessageActions();
        }

        private void ReplyScrim_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            ViewModel?.DismissReply();
            ViewModel?.DismissEdit();
        }

        private void MessageActionsBar_Loaded(object sender, RoutedEventArgs e)
        {
            CopyMessageButton.Label = LocalizedStrings.Get("ChatDetail_CopyMessage", "Copy");
            ReplyMessageButton.Label = LocalizedStrings.Get("ChatDetail_ReplyMessage", "Reply");
            EditMessageButton.Label = LocalizedStrings.Get("ChatDetail_EditMessage", "Edit");
            ForwardMessageButton.Label = LocalizedStrings.Get("ChatDetail_ForwardMessage", "Forward");
            if (ResendMessageButton != null)
            {
                ResendMessageButton.Label = LocalizedStrings.Get("ChatDetail_ResendMessage", "Resend");
            }
            if (DeleteMessageButton != null)
            {
                DeleteMessageButton.Label = LocalizedStrings.Get(
                    "ChatDetail_Delete",
                    "Delete");
            }
            PinFor24HoursButton.Label = LocalizedStrings.Get("ChatDetail_PinFor24Hours", "Pin for 24 hours");
            PinFor7DaysButton.Label = LocalizedStrings.Get("ChatDetail_PinFor7Days", "Pin for 7 days");
            PinFor30DaysButton.Label = LocalizedStrings.Get("ChatDetail_PinFor30Days", "Pin for 30 days");
            UnpinMessageButton.Label = LocalizedStrings.Get("ChatDetail_UnpinMessage", "Unpin message");
            ForwardMessageButton.Click -= ForwardMessageButton_Click;
            ForwardMessageButton.Click += ForwardMessageButton_Click;
            LegacyCommandBarLayout.CenterPrimaryCommands(sender as CommandBar);
        }

        private void ForwardMessageButton_Click(object sender, RoutedEventArgs e)
        {
            bool? can = ViewModel?.ForwardSelectedMessageCommand?.CanExecute(null);
            System.Diagnostics.Debug.WriteLine(
                "[Forward] Legacy ForwardMessageButton.Click; CanExecute=" + can +
                "; selected=" + (ViewModel?.SelectedMessage?.Model?.Id ?? "(null)") +
                "; actionsOpen=" + (ViewModel?.IsMessageActionsOpen ?? false));
        }

        /// <summary>Play / resume / pause — ViewModel + IChatAudioPlaybackService.</summary>
        public async void OnAudioPlayButtonClick(object sender, RoutedEventArgs e)
        {
            var element = sender as FrameworkElement;
            var vm = element?.DataContext as ChatMessageViewModel;
            if (ViewModel != null)
            {
                await ViewModel.PlayOrPauseAudioAsync(vm);
            }
        }

        public void CycleAudioPlaybackSpeed(ChatMessageViewModel vm)
        {
            ViewModel?.CycleAudioPlaybackSpeed(vm);
        }

        public void PlayAudioAtSpeed(ChatMessageViewModel vm, AudioPlaybackSpeed speed)
        {
            if (ViewModel != null)
            {
                _ = ViewModel.PlayAudioAtSpeedAsync(vm, speed);
            }
        }

        public async void PlayOrPauseAudioFromInfo(ChatMessageViewModel vm)
        {
            if (vm == null || ViewModel == null)
            {
                return;
            }

            try
            {
                if (!vm.HasLocalAudio || vm.ShowAudioDownloadIcon || vm.NeedsAudioDownload)
                {
                    await vm.DownloadAudioAsync();
                    return;
                }

                await ViewModel.PlayOrPauseAudioAsync(vm);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(string.Format("[ChatDetailView] Playing audio from the info pane failed: {0}", ex.Message));
            }
        }

        /// <summary>Seek the active bubble via the playback service.</summary>
        public void SeekAudioPlayback(ChatMessageViewModel vm, double seconds)
        {
            ViewModel?.SeekAudioPlayback(vm, seconds);
        }

        /// <summary>Trash: fade timer → slide red mic onto trash → flash trash → cancel recording.</summary>
        private async void CancelRecordingButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel == null || !ViewModel.IsRecording || _cancelRecordingAnimating)
            {
                return;
            }

            _cancelRecordingAnimating = true;
            CancelRecordingButton.IsEnabled = false;
            try
            {
                await PlayCancelRecordingAnimationAsync();
                if (ViewModel.CancelRecordingCommand != null &&
                    ViewModel.CancelRecordingCommand.CanExecute(null))
                {
                    ViewModel.CancelRecordingCommand.Execute(null);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] Cancel recording anim: " + ex.Message);
                try
                {
                    if (ViewModel.CancelRecordingCommand?.CanExecute(null) == true)
                    {
                        ViewModel.CancelRecordingCommand.Execute(null);
                    }
                }
                catch
                {
                }
            }
            finally
            {
                ResetRecordingOverlayVisuals();
                _cancelRecordingAnimating = false;
                CancelRecordingButton.IsEnabled = true;
            }
        }

        private Task PlayCancelRecordingAnimationAsync()
        {
            var tcs = new TaskCompletionSource<bool>();

            try
            {
                RecordingOverlay?.UpdateLayout();
                double slideX = 0;
                if (RecordingMicIcon != null && RecordingTrashIcon != null && RecordingOverlay != null)
                {
                    GeneralTransform micToOverlay = RecordingMicIcon.TransformToVisual(RecordingOverlay);
                    GeneralTransform trashToOverlay = RecordingTrashIcon.TransformToVisual(RecordingOverlay);
                    Point micPt = micToOverlay.TransformPoint(new Point(0, 0));
                    Point trashPt = trashToOverlay.TransformPoint(new Point(0, 0));
                    slideX = trashPt.X - micPt.X;
                }

                var storyboard = new Storyboard();

                if (RecordingElapsedText != null)
                {
                    var fade = new DoubleAnimation
                    {
                        To = 0,
                        Duration = TimeSpan.FromMilliseconds(220),
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    };
                    Storyboard.SetTarget(fade, RecordingElapsedText);
                    Storyboard.SetTargetProperty(fade, "Opacity");
                    storyboard.Children.Add(fade);
                }

                if (RecordingMicTranslate != null)
                {
                    var slide = new DoubleAnimation
                    {
                        To = slideX,
                        BeginTime = TimeSpan.FromMilliseconds(180),
                        Duration = TimeSpan.FromMilliseconds(320),
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Storyboard.SetTarget(slide, RecordingMicTranslate);
                    Storyboard.SetTargetProperty(slide, "X");
                    storyboard.Children.Add(slide);
                }

                if (RecordingTrashIcon != null)
                {
                    RecordingTrashIcon.Foreground = new SolidColorBrush(Colors.Red);

                    var flashDown = new DoubleAnimation
                    {
                        From = 1,
                        To = 0.25,
                        BeginTime = TimeSpan.FromMilliseconds(500),
                        Duration = TimeSpan.FromMilliseconds(110),
                        AutoReverse = true,
                        RepeatBehavior = new RepeatBehavior(2)
                    };
                    Storyboard.SetTarget(flashDown, RecordingTrashIcon);
                    Storyboard.SetTargetProperty(flashDown, "Opacity");
                    storyboard.Children.Add(flashDown);
                }

                EventHandler<object> completed = null;
                completed = (s, args) =>
                {
                    storyboard.Completed -= completed;
                    tcs.TrySetResult(true);
                };
                storyboard.Completed += completed;
                storyboard.Begin();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] Build cancel anim failed: " + ex.Message);
                tcs.TrySetResult(false);
            }

            return tcs.Task;
        }

        private void ResetRecordingOverlayVisuals()
        {
            try
            {
                if (RecordingElapsedText != null)
                {
                    RecordingElapsedText.Opacity = 1;
                }

                if (RecordingMicTranslate != null)
                {
                    RecordingMicTranslate.X = 0;
                    RecordingMicTranslate.Y = 0;
                }

                if (RecordingTrashIcon != null)
                {
                    RecordingTrashIcon.Opacity = 1;
                    Brush muted = null;
                    try
                    {
                        muted = Resources["ChatDetailMutedTextBrush"] as Brush
                            ?? Application.Current.Resources["ChatDetailMutedTextBrush"] as Brush;
                    }
                    catch
                    {
                    }

                    RecordingTrashIcon.Foreground = muted ?? new SolidColorBrush(Color.FromArgb(255, 136, 136, 136));
                }

                if (RecordingMicIcon != null)
                {
                    RecordingMicIcon.Opacity = 1;
                }
            }
            catch
            {
            }
        }

        #region Presence Animation

        private void CancelPresenceAnimation()
        {
            try
            {
                _presenceAnimationCts?.Cancel();
            }
            catch
            {
            }

            _presenceAnimationCts?.Dispose();
            _presenceAnimationCts = null;
            ViewModel?.StopPresenceWatch();
        }

        private void ViewModel_PresenceAnimationRequested(object sender, string statusText)
        {
            _ = RunPresenceAnimationAsync(statusText);
        }

        private async Task RunPresenceAnimationAsync(string statusText)
        {
            try
            {
                _presenceAnimationCts?.Cancel();
                _presenceAnimationCts?.Dispose();
                _presenceAnimationCts = new CancellationTokenSource();
                var ct = _presenceAnimationCts.Token;

                bool isGroup = _activeChat != null &&
                    (_activeChat.IsGroup ||
                     (!string.IsNullOrWhiteSpace(_activeChat.JID) &&
                      _activeChat.JID.IndexOf("@g.us", StringComparison.OrdinalIgnoreCase) >= 0));

                // Loop every ~90s while this chat stays open (cancel on leave / Unloaded).
                while (!ct.IsCancellationRequested)
                {
                    if (isGroup)
                    {
                        await AnimateGroupStatusSequenceAsync(statusText, ct);
                    }
                    else if (!string.IsNullOrEmpty(statusText))
                    {
                        await AnimateStatusSequenceAsync(statusText, ct);
                    }
                    else
                    {
                        await AnimateFallbackOnlyAsync(ct);
                    }

                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(90), ct);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatDetailView] Presence animation: " + ex.Message);
            }
        }

        /// <summary>
        /// Group: hint → alphabetical member names → fade out (then the outer loop waits ~90s).
        /// </summary>
        private async Task AnimateGroupStatusSequenceAsync(string statusText, CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                string hint = !string.IsNullOrWhiteSpace(statusText)
                    ? statusText
                    : (_strings != null
                        ? _strings.Get("ChatDetail_SelectForGroupInfo", "tap here for group info")
                        : "tap here for group info");

                ChatStatusText.Text = hint;
                AnimateSlideUp();
                AnimateFadeIn(ChatStatusText);

                await Task.Delay(5000, ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                string members = ViewModel?.FormatGroupMemberNamesSummary(_activeChat);
                if (!string.IsNullOrWhiteSpace(members))
                {
                    AnimateFadeOut(ChatStatusText);
                    await Task.Delay(250, ct);
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    ChatStatusText.Text = members;
                    AnimateFadeIn(ChatStatusText);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        /// <summary>
        /// Full sequence: show presence status 5s → crossfade to "select for contact info" 5s → fade out → slide back
        /// </summary>
        private async Task AnimateStatusSequenceAsync(string statusText, CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested) return;

                ChatStatusText.Text = statusText;
                AnimateSlideUp();
                AnimateFadeIn(ChatStatusText);

                await Task.Delay(5000, ct);
                if (ct.IsCancellationRequested) return;

                AnimateFadeOut(ChatStatusText);
                await Task.Delay(250, ct);
                if (ct.IsCancellationRequested) return;

                ChatStatusText.Text = GetSelectForContactInfoText();
                AnimateFadeIn(ChatStatusText);
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>
        /// Fallback: show "select for contact info" and leave it. The subtitle never goes blank.
        /// </summary>
        private async Task AnimateFallbackOnlyAsync(CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested) return;

                ChatStatusText.Text = GetSelectForContactInfoText();
                AnimateSlideUp();
                AnimateFadeIn(ChatStatusText);
                await Task.CompletedTask;
            }
            catch (OperationCanceledException) { }
        }

        private string GetSelectForContactInfoText()
        {
            return _strings != null
                ? _strings.Get("ChatDetail_SelectForContactInfo", "select for contact info")
                : "select for contact info";
        }

        private void AnimateSlideUp()
        {
            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, TitleTranslateTransform);
            Storyboard.SetTargetProperty(anim, "Y");
            sb.Children.Add(anim);
            sb.Begin();
        }

        private void AnimateSlideBack()
        {
            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, TitleTranslateTransform);
            Storyboard.SetTargetProperty(anim, "Y");
            sb.Children.Add(anim);
            sb.Begin();
        }

        private void AnimateFadeIn(UIElement element)
        {
            element.Visibility = Visibility.Visible;
            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, element);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
            sb.Begin();
        }

        private void AnimateFadeOut(UIElement element)
        {
            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, element);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);

            sb.Completed += (s, e) => {
                if (element.Opacity == 0)
                {
                    element.Visibility = Visibility.Collapsed;
                }
            };

            sb.Begin();
        }

        #endregion
    }
}
