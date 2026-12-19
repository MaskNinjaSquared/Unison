using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Exceptions;
using Unison.Core.Factories;
using Unison.Core.Helpers;
using Unison.Core.Mappers;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Models;
using Unison.Core.State;

namespace Unison.Core.ViewModels
{
    /// <summary>
    /// Active conversation: composer, send text/media, mic session + overlay, load-more / history,
    /// presence watch, and group timeline run layout (author avatars resolved before the bubble binds).
    /// Per-bubble media / pin actions live on <see cref="ChatMessageViewModel"/>.
    /// Timeline items via <see cref="IChatMessageVmFactory"/>.
    /// </summary>
    public partial class ChatDetailViewModel : Observable
    {
        // ── DI ────────────────────────────────────────────────────────────────

        /// <summary>Whether presence may be subscribed yet.</summary>
        private readonly IConnectionService _connectionService;

        /// <summary>Who may write in this group, and who is in it.</summary>
        private readonly IGroupService _groupService;

        /// <summary>
        /// The chat list. Message reads still go through the message facade, because finding a
        /// chat's messages needs the canonical-JID mapping the store knows nothing about.
        /// </summary>
        private readonly IChatStateStore _chatState;

        /// <summary>Send text / image / audio via the message facade.</summary>
        private readonly IMessageService _messageService;

        /// <summary>Start shortcuts (SecondaryTile / future widgets).</summary>
        private readonly IShortcutService _shortcutService;

        /// <summary>SQLite local chat metadata (live-tile pin / mute).</summary>
        private readonly IChatStore _chatStore;

        /// <summary>Conversation-level actions the account shares: pinning, marking read.</summary>
        private readonly IChatService _chatService;

        /// <summary>Unitary microphone capture (returns session handles).</summary>
        private readonly IAudioRecordingService _audioRecording;

        private readonly IUiSoundService _uiSounds;

        /// <summary>File pickers — chat attach uses PickChatAttachmentAsync.</summary>
        private readonly IFilePicker _filePicker;

        /// <summary>Shell-hosted camera (JPEG bytes); null when UI capture is not plugged.</summary>
        private readonly ICameraPickService _cameraPick;

        /// <summary>Confirm dialogs (delete chat, call phone, …).</summary>
        private readonly IDialogService _dialogs;

        /// <summary>Opens system URIs (tel:, http, …).</summary>
        private readonly IUriLauncher _uriLauncher;

        /// <summary>WhatsApp VoIP (1:1 audio). Prefer over GSM when present.</summary>
        private readonly ICallService _calls;

        /// <summary>UI-thread marshaling for live updates / elapsed ticks.</summary>
        private readonly IDispatcher _dispatcher;

        /// <summary>On-demand bubble VMs for the timeline.</summary>
        private readonly IChatMessageVmFactory _messageFactory;

        /// <summary>On-demand profile / group info pane VMs.</summary>
        private readonly IChatDetailInfoViewModelFactory _infoFactory;

        /// <summary>Localized presence / header subtitle copy.</summary>
        private readonly IStringResources _strings;

        /// <summary>SQLite person cache (group bubble avatars when 1:1 / roster miss).</summary>
        private readonly IPersonStore _personStore;

        /// <summary>Device People card for contacts not yet in the address book.</summary>
        private readonly IContactService _contactService;
        private readonly IChatExportService _chatExport;
        private readonly IProfileService _profile;
        private readonly IShareService _share;

        /// <summary>Device info (kept for other Mobile/desktop branching in this VM).</summary>
        private readonly ISystemInfoProvider _systemInfo;

        /// <summary>Debug session log (visible on Debug screen).</summary>
        private readonly ISessionLogger _sessionLogger;

        /// <summary>Runtime diagnostics journal (Debug screen).</summary>
        private readonly IRuntimeDiagnostics _diagnostics;

        /// <summary>Keeps the chat-list author strip in step with the names resolved here.</summary>
        private readonly IChatAuthorProjection _authorProjection;

        /// <summary>Shell people picker for Forward (title Encaminhar / Forward + message id).</summary>
        private readonly IForwardMessagePicker _forwardPicker;

        /// <summary>Clipboard paste (Ctrl+V media) — Image / Audio / Document only.</summary>
        private readonly ICopyService _copy;

        /// <summary>System contact picker → vCard share.</summary>
        private readonly IContactCardPicker _contactCards;
        private readonly ILocationPicker _locations;

        /// <summary>Sticker file picker / WebP converter (Stickers tab "Create sticker").</summary>
        private readonly IStickerPicker _stickerPicker;

        // ── State ─────────────────────────────────────────────────────────────

        private ChatItem _activeChat;
        private string _messageText;
        private string _messageWireText = string.Empty;
        private bool _isSending;
        private VoiceRecordingState _voiceRecordingState = VoiceRecordingState.Pristine;
        private bool _isViewOnceVoice;
        private string _recordingElapsedText = "0:00";
        private bool _hasActiveChat;
        private bool _isLoadingMessages;
        private bool _isLoadingMore;

        /// <summary>JID already given one open-path subject IQ (see TryRefreshGroupSubjectOnce).</summary>
        private string _groupSubjectRefreshJid;

        /// <summary>Group JID for which @ already kicked a store/wire roster ensure this open.</summary>
        private string _mentionRosterEnsureJid;
        private string _recordingChatJid;
        private bool _isChatDetailInfoOpen;
        private ChatDetailInfoViewModel _chatDetailInfo;

        private IAudioRecordingSession _recordingSession;
        private CancellationTokenSource _elapsedCts;
        private CancellationTokenSource _presenceCts;
        private readonly PresenceWatchGate _presenceWatch = new PresenceWatchGate();
        private string _composerWarmedGroupJid;
        private bool _attached;
        private DebouncedUiRebuild _authorLabelsRebuild;
        private bool _presenceHandlerAttached;
        private bool _presenceReceived;
        private string _pendingPresenceText;
        private bool _presenceAnnounced;
        private string _presenceShownText;
        private DateTime _presenceOpenedUtc;
        private bool _hasReachedStart;
        private int _emptyLoadAttempts;

        /// <summary>Unread badge captured when the chat was opened (chip survives MarkRead clearing it).</summary>
        private int _sessionUnreadDividerCount;

        private bool _sessionUnreadIsChannel;

        /// <summary>True after <see cref="CommitInboundHistoryReadAsync"/> ran for this open.</summary>
        private bool _inboundHistoryReadCommitted;

        /// <summary>
        /// Per open-chat lookup of group participant labels/avatars (plus 1:1 indexes).
        /// Owned for the VM lifetime; roster hooks detach on uninitialize without Dispose.
        /// </summary>
        private readonly IGroupParticipantLookup _participants;

        /// <summary>Which JIDs are the same person (PN vs LID).</summary>
        private readonly IJidResolver _jids;

        /// <summary>Owner / admin role on an open channel — decides whether the composer shows.</summary>
        private readonly IChannelService _channels;

        /// <summary>How many bubble VMs to materialize when opening a chat (service may hold more data).</summary>
        public int InitialUiMessageWindow { get; }

        /// <summary>Hard cap on timeline VMs while the chat is open (trim after live sync / load-more).</summary>
        public int MaxUiMessageWindow { get; }

        public ChatDetailViewModel(
            IChatStateStore chatState,
            IMessageService messageService,
            IShortcutService shortcutService,
            IChatStore chatStore,
            IAudioRecordingService audioRecording,
            IFilePicker filePicker,
            IDialogService dialogs,
            IDispatcher dispatcher,
            IChatMessageVmFactory messageFactory,
            IChatDetailInfoViewModelFactory infoFactory,
            IStringResources strings,
            IJidResolver jids,
            IPersonStore personStore = null,
            ISessionLogger sessionLogger = null,
            IRuntimeDiagnostics diagnostics = null,
            IChatService chatService = null,
            IContactService contactService = null,
            ISystemInfoProvider systemInfo = null,
            IUriLauncher uriLauncher = null,
            IConnectionService connectionService = null,
            IGroupService groupService = null,
            IChatAuthorProjection authorProjection = null,
            IUiSoundService uiSounds = null,
            IForwardMessagePicker forwardPicker = null,
            ICopyService copy = null,
            IChatAudioPlaybackService audioPlayback = null,
            IEmojiRecentStore emojiRecents = null,
            IChatExportService chatExport = null,
            IProfileService profile = null,
            IShareService share = null,
            IChannelService channels = null,
            ICameraPickService cameraPick = null,
            IContactCardPicker contactCards = null,
            IChatWindowTuning chatWindow = null,
            ICallService calls = null,
            ILocationPicker locationPicker = null,
            IStickerPicker stickerPicker = null)
        {
            _stickerPicker = stickerPicker;
            _calls = calls;
            _cameraPick = cameraPick;
            _contactCards = contactCards;
            _locations = locationPicker;
            _channels = channels;
            _chatService = chatService;
            _connectionService = connectionService;
            _groupService = groupService;
            _chatState = chatState ?? throw new ArgumentNullException(nameof(chatState));
            _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
            _shortcutService = shortcutService;
            _chatStore = chatStore;
            _audioRecording = audioRecording;
            _audioPlayback = audioPlayback;
            _uiSounds = uiSounds;
            _filePicker = filePicker;
            _dialogs = dialogs;
            _uriLauncher = uriLauncher;
            _dispatcher = dispatcher;
            _authorLabelsRebuild = new DebouncedUiRebuild(
                () => _attached,
                RefreshGroupAuthorLabelsAfterNamesChanged,
                _dispatcher,
                logTag: "ChatDetailAuthorLabels");
            _messageFactory = messageFactory ?? throw new ArgumentNullException(nameof(messageFactory));
            _infoFactory = infoFactory ?? throw new ArgumentNullException(nameof(infoFactory));
            _strings = strings;
            _jids = jids ?? throw new ArgumentNullException(nameof(jids));
            _personStore = personStore;
            _contactService = contactService;
            _systemInfo = systemInfo;
            _sessionLogger = sessionLogger;
            _diagnostics = diagnostics;
            _authorProjection = authorProjection;
            _chatExport = chatExport;
            _profile = profile;
            _share = share;
            _forwardPicker = forwardPicker;
            _copy = copy;
            System.Diagnostics.Debug.WriteLine(
                "[Forward] ChatDetailViewModel ctor; IForwardMessagePicker=" +
                (_forwardPicker != null ? "injected" : "NULL"));

            if (chatWindow == null)
            {
                throw new ArgumentNullException(nameof(chatWindow));
            }

            InitialUiMessageWindow = chatWindow.InitialUiMessageWindow;
            MaxUiMessageWindow = chatWindow.MaxUiMessageWindow;

            Messages = new ObservableCollection<ChatMessageViewModel>();

            SendMessageCommand = new RelayCommand(
                () => _ = RunSafeAsync(SendMessageAsync, "send-text"),
                () => CanCompose && !string.IsNullOrWhiteSpace(MessageText));

            AttachMediaCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachMediaAsync, "attach"),
                () => CanAttach);

            AttachAudioCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachAudioAsync, "attach-audio"),
                () => CanAttach);

            // Camera uses Shell ICameraPickService; document attach is live.
            AttachCameraCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachCameraAsync, "attach-camera"),
                () => CanAttach && _cameraPick != null);
            AttachFileCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachDocumentAsync, "attach-file"),
                () => CanAttach);
            AttachContactCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachContactAsync, "attach-contact"),
                () => CanAttach && _contactCards != null);
            CreateStickerCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachStickerAsync, "attach-sticker"),
                () => CanAttach && _stickerPicker != null);
            AttachLocationCommand = new RelayCommand(
                () => _ = RunSafeAsync(AttachLocationAsync, "attach-location"),
                () => CanAttach && _locations != null);
            PasteClipboardCommand = new RelayCommand(
                () => _ = RunSafeAsync(PasteClipboardAsync, "paste-clipboard"),
                () => CanAttach && _copy != null);

            StartRecordingCommand = new RelayCommand(
                () => _ = RunSafeAsync(StartRecordingAsync, "record-start"),
                () => CanAttach);

            CancelRecordingCommand = new RelayCommand(
                () => _ = RunSafeAsync(CancelRecordingCoreAsync, "record-cancel"),
                () => IsRecording);

            SendRecordingCommand = new RelayCommand(
                () => _ = RunSafeAsync(StopAndSendRecordingAsync, "send-voice"),
                () => IsRecording && !_isSending);

            ToggleRecordingPauseCommand = new RelayCommand(
                () => _ = RunSafeAsync(ToggleRecordingPauseAsync, "record-pause"),
                () => IsRecording);

            ToggleViewOnceVoiceCommand = new RelayCommand(
                () => IsViewOnceVoice = !IsViewOnceVoice,
                () => IsRecording);

            BackCommand = new RelayCommand(() =>
            {
                if (TryCloseStickerBoxOnBack())
                {
                    return;
                }

                BackRequested?.Invoke(this, EventArgs.Empty);
            });

            InitializeStickerBox(emojiRecents);
            PinToStartCommand = new RelayCommand(
                () => _ = ToggleWidgetPinAsync(),
                () => AreLiveTilesAvailable &&
                      ActiveChat != null &&
                      !string.IsNullOrWhiteSpace(ActiveChat.JID) &&
                      _shortcutService != null &&
                      _chatStore != null);
            DeleteChatCommand = new RelayCommand(
                () => _ = DeleteActiveChatAsync(),
                () => CanDeleteActiveChat());
            ExportChatCommand = new RelayCommand(
                () => _ = ExportChatAsync(),
                () => CanExportChat());
            ArchiveChatCommand = new RelayCommand(
                () => { },
                () => ActiveChat != null &&
                      !string.IsNullOrWhiteSpace(ActiveChat.JID) &&
                      ActiveChat.Status == ChatStatus.Active);
            UnarchiveChatCommand = new RelayCommand(
                () => { },
                () => ActiveChat != null &&
                      !string.IsNullOrWhiteSpace(ActiveChat.JID) &&
                      ActiveChat.Status == ChatStatus.Archived);
            _messageActions.PropertyChanged += OnMessageActionsChanged;
            CopySelectedMessageCommand = new RelayCommand(
                () => SelectedMessage?.CopyCommand.Execute(null),
                () => _messageActions.CanCopy);
            ReplySelectedMessageCommand = new RelayCommand(
                () => BeginReply(SelectedMessage),
                () => CanCompose && _messageActions.CanReply);
            ForwardSelectedMessageCommand = new RelayCommand(
                () =>
                {
                    System.Diagnostics.Debug.WriteLine(
                        "[Forward] ForwardSelectedMessageCommand execute; selected=" +
                        (SelectedMessage?.Model?.Id ?? "(null)") +
                        "; canForward=" + _messageActions.CanForward +
                        "; picker=" + (_forwardPicker != null ? "ok" : "NULL"));
                    BeginForward(SelectedMessage);
                },
                () => _messageActions.CanForward);
            DismissReplyCommand = new RelayCommand(DismissReply);
            EditSelectedMessageCommand = new RelayCommand(
                () => BeginEdit(SelectedMessage),
                () => CanCompose && _messageActions.CanEdit);
            DismissEditCommand = new RelayCommand(DismissEdit);
            PinSelectedFor24HoursCommand = new RelayCommand(
                () => _ = PinSelectedAsync(true, MessageActionSelection.PinFor24HoursSeconds),
                () => _messageActions.CanPin);
            PinSelectedFor7DaysCommand = new RelayCommand(
                () => _ = PinSelectedAsync(true, MessageActionSelection.PinFor7DaysSeconds),
                () => _messageActions.CanPin);
            PinSelectedFor30DaysCommand = new RelayCommand(
                () => _ = PinSelectedAsync(true, MessageActionSelection.PinFor30DaysSeconds),
                () => _messageActions.CanPin);
            UnpinSelectedMessageCommand = new RelayCommand(
                () => _ = PinSelectedAsync(false, 0),
                () => _messageActions.CanUnpin);
            StarSelectedMessageCommand = new RelayCommand(
                () => _ = StarSelectedAsync(true),
                () => _messageActions.CanStar);
            UnstarSelectedMessageCommand = new RelayCommand(
                () => _ = StarSelectedAsync(false),
                () => _messageActions.CanUnstar);
            DeleteSelectedMessageCommand = new RelayCommand(
                () => _ = PromptDeleteSelectedAsync(),
                () => _messageActions.CanDeleteForMe);
            ResendSelectedMessageCommand = new RelayCommand(
                () => _ = ResendSelectedAsync(),
                () => _messageActions.CanResend);
            MuteFor8HoursCommand = new RelayCommand(
                () => _ = SetLocalMuteAsync(_chatService.MuteUntilEightHoursFromNow()),
                () => CanMuteActiveChat());
            MuteFor1WeekCommand = new RelayCommand(
                () => _ = SetLocalMuteAsync(_chatService.MuteUntilOneWeekFromNow()),
                () => CanMuteActiveChat());
            MuteForeverCommand = new RelayCommand(
                () => _ = SetLocalMuteAsync(_chatService.MuteForeverUnixSeconds),
                () => CanMuteActiveChat());
            UnmuteLocalCommand = new RelayCommand(
                () => _ = SetLocalMuteAsync(null),
                () => CanMuteActiveChat() && ActiveChat.IsMutedLocally);
            OpenChatDetailInfoCommand = new RelayCommand(
                OpenActiveChatDetailInfo,
                () => ActiveChat != null);
            OpenChatDetailInfoFromAvatarCommand = new RelayCommand(
                OpenActiveChatDetailInfo,
                () => ActiveChat != null);
            CloseChatDetailInfoCommand = new RelayCommand(CloseChatDetailInfo);
            InitBackgroundPickerCommands();
            AddContactCommand = new RelayCommand(
                () => _ = AddContactAsync(),
                () => CanAddToAddressBook);

            CallPhoneCommand = new RelayCommand(
                () => _ = CallPhoneAsync(),
                () => CanCallPhone);
            CallVideoCommand = new RelayCommand(
                () => _ = CallVideoAsync(),
                () => CanCallVideo);

            InitializeSearch();

            _participants = _groupService != null
                ? _groupService.CreateOpenChatParticipantLookup(SelfListDisplayName)
                : new GroupParticipantLookup(
                    new ParticipantResolutionContext(jids, contactService, chatState, personStore),
                    SelfListDisplayName);
            _participants.ParticipantAvatarChanged += OnParticipantAvatarChanged;
        }


        // ── Events ────────────────────────────────────────────────────────────

        public event EventHandler BackRequested;
        public event EventHandler MessageSent;

        /// <summary>Raised after pin/unpin succeeds (view refreshes pinned banner).</summary>
        public event EventHandler MessagePinnedChanged;

        /// <summary>
        /// Presence watch finished: non-null text → animate status; null → fallback-only sequence.
        /// Storyboards remain in the view. For groups the view shows member names last, then loops.
        /// </summary>
        public event EventHandler<string> PresenceAnimationRequested;

        /// <summary>
        /// Comma-separated group member display names (A–Z). Null/empty when unknown.
        /// </summary>
        public string FormatGroupMemberNamesSummary(ChatItem group)
        {
            if (group?.GroupMembers == null || group.GroupMembers.Count == 0)
            {
                return null;
            }

            var names = group.GroupMembers
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.DisplayName))
                .Select(m => m.DisplayName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (names.Count == 0)
            {
                return null;
            }

            string joined = string.Join(", ", names);
            const int maxLen = 140;
            if (joined.Length <= maxLen)
            {
                return joined;
            }

            return joined.Substring(0, maxLen - 1).TrimEnd(',', ' ') + "…";
        }

        /// <summary>"{0} followers" for the channel header subtitle, or null when the count is unknown.</summary>
        public string FormatChannelFollowersSummary(ChatItem channel)
        {
            if (channel == null || !channel.IsChannel || channel.ChannelFollowerCount <= 0)
            {
                return null;
            }

            string template = _strings != null
                ? _strings.Get("ChatDetail_ChannelFollowers", "{0} followers")
                : "{0} followers";
            return string.Format(template, channel.ChannelFollowerCount);
        }

        /// <summary>Composer watermark: channels ask for an update, chats for a message.</summary>
        public string ComposerPlaceholderText =>
            ActiveChat != null && ActiveChat.IsChannel
                ? (_strings != null
                    ? _strings.Get("ChatDetail_ChannelUpdateInput", "Write an update...")
                    : "Write an update...")
                : (_strings != null
                    ? _strings.Get("ChatDetail_MessageInput.PlaceholderText", "Type a message")
                    : "Type a message");

        // ── Bindable state ────────────────────────────────────────────────────

        public ObservableCollection<ChatMessageViewModel> Messages { get; }

        public ChatItem ActiveChat
        {
            get => _activeChat;
            private set
            {
                if (_activeChat != null)
                {
                    _activeChat.PropertyChanged -= OnActiveChatPropertyChanged;
                }

                Set(ref _activeChat, value);
                HasActiveChat = value != null;
                if (_activeChat != null)
                {
                    _activeChat.PropertyChanged += OnActiveChatPropertyChanged;
                }

                RaiseComposerCommandsChanged();
                OnPropertyChanged(nameof(IsGroupLockedForMessages));
                OnPropertyChanged(nameof(IsNoLongerGroupParticipant));
                OnPropertyChanged(nameof(ShowsAnnounceOnlyComposerLock));
                OnPropertyChanged(nameof(IsComposerLocked));
                OnPropertyChanged(nameof(IsChannelReadOnly));
                OnPropertyChanged(nameof(ComposerPlaceholderText));
                OnPropertyChanged(nameof(CanLoadMore));
                CloseMentionMenu();
                DismissMessageActions();
                DismissReply();
                DismissEdit();
            }
        }

        /// <summary>
        /// True when the active chat is a group in announce-only mode and the current user is not an admin.
        /// Prefer <see cref="IsComposerLocked"/> for hiding the send surface (includes Channels).
        /// </summary>
        public bool IsGroupLockedForMessages => ActiveChat != null && ActiveChat.IsGroupLockedForMessages;

        /// <summary>
        /// Baileys <c>chat.readOnly</c>: this account is no longer in the group.
        /// </summary>
        public bool IsNoLongerGroupParticipant =>
            ActiveChat != null && ActiveChat.IsNoLongerGroupParticipant;

        /// <summary>
        /// Announce-only strip. Hidden when the account already left — that strip wins.
        /// </summary>
        public bool ShowsAnnounceOnlyComposerLock =>
            IsGroupLockedForMessages && !IsNoLongerGroupParticipant;

        /// <summary>Channel subscriber or announce-only group — hide the composer.</summary>
        public bool IsComposerLocked => ActiveChat != null && ActiveChat.IsComposerLocked;

        /// <summary>
        /// WhatsApp Channel this account only follows — banner copy differs from group
        /// announce-only. Owners and admins get the composer instead.
        /// </summary>
        public bool IsChannelReadOnly =>
            ActiveChat != null && ActiveChat.IsChannel && !ActiveChat.CanPostToChannel;

        public string MessageText
        {
            get => _messageText;
            set
            {
                if (_composerHeld)
                {
                    Set(ref _messageText, value);
                    RaiseSendMessageCanExecuteChanged();
                    return;
                }

                string incoming = value ?? string.Empty;
                string display = WhatsAppInlineMarkup.ToPlain(incoming);
                // Edit / draft restore may push markup; keep it for send while the field shows plain.
                if (string.IsNullOrEmpty(incoming))
                {
                    if (!string.IsNullOrEmpty(_messageWireText))
                    {
                        _messageWireText = string.Empty;
                        OnPropertyChanged(nameof(MessageWireText));
                    }
                }
                else if (!string.Equals(display, incoming, StringComparison.Ordinal))
                {
                    _messageWireText = incoming;
                    OnPropertyChanged(nameof(MessageWireText));
                }

                string shown = _mentions.SetText(display);
                Set(ref _messageText, shown);
                if (!string.Equals(shown, value, StringComparison.Ordinal))
                {
                    OnPropertyChanged(nameof(MessageText));
                }

                RaiseSendMessageCanExecuteChanged();
            }
        }

        /// <summary>
        /// Composer text with WhatsApp markers (<c>*bold*</c>…). The RichEdit shows styles only;
        /// this string is what <see cref="SendMessageAsync"/> puts on the wire.
        /// </summary>
        public string MessageWireText
        {
            get => _messageWireText ?? string.Empty;
            set => Set(ref _messageWireText, value ?? string.Empty);
        }

        private readonly ComposerMentionDraft _mentions = new ComposerMentionDraft();
        private bool _composerHeld;
        private int _mentionTokenStart;
        private int _mentionTokenLength;
        private int _mentionTokenCaret;

        /// <summary>Rows for the @ menu. Everyone stays first. Empty when the menu is closed.</summary>
        public ObservableCollection<MentionChoice> MentionChoices { get; } = new ObservableCollection<MentionChoice>();

        public bool IsMentionMenuOpen
        {
            get => _mentionMenuOpen;
            private set => Set(ref _mentionMenuOpen, value);
        }

        private readonly MessageActionSelection _messageActions = new MessageActionSelection();

        /// <summary>The bubble the Legacy command bar is acting on. Null when the bar is closed.</summary>
        public ChatMessageViewModel SelectedMessage => _messageActions.Message;

        public bool IsMessageActionsOpen => _messageActions.IsOpen;

        public bool CanPinSelectedMessage => _messageActions.CanPin;

        public bool CanUnpinSelectedMessage => _messageActions.CanUnpin;

        public bool CanStarSelectedMessage => _messageActions.CanStar;

        public bool CanUnstarSelectedMessage => _messageActions.CanUnstar;

        public bool CanDeleteSelectedMessage => _messageActions.CanDeleteForMe;

        public bool CanEditSelectedMessage => _messageActions.CanEdit;

        public bool CanReplySelectedMessage => _messageActions.CanReply;

        public bool CanForwardSelectedMessage => _messageActions.CanForward;

        public bool CanResendSelectedMessage => _messageActions.CanResend;

        public ICommand EditSelectedMessageCommand { get; }

        public ICommand CopySelectedMessageCommand { get; }

        public ICommand ReplySelectedMessageCommand { get; }

        public ICommand ForwardSelectedMessageCommand { get; }

        public ICommand DeleteSelectedMessageCommand { get; }

        public ICommand ResendSelectedMessageCommand { get; }

        public ICommand PinSelectedFor24HoursCommand { get; }

        public ICommand PinSelectedFor7DaysCommand { get; }

        public ICommand PinSelectedFor30DaysCommand { get; }

        public ICommand UnpinSelectedMessageCommand { get; }

        public ICommand StarSelectedMessageCommand { get; }

        public ICommand UnstarSelectedMessageCommand { get; }

        /// <summary>
        /// Opens the Legacy action bar on this bubble. The same bubble again closes it.
        /// </summary>
        public void SelectMessage(ChatMessageViewModel message)
        {
            bool isGroup = ActiveChat != null && ActiveChat.IsGroup;
            bool isAdmin = ActiveChat != null && ActiveChat.IsGroupAdmin;
            message?.SetDeleteChatContext(isAdmin);
            _messageActions.Select(message, isGroup, isAdmin);
        }

        public void DismissMessageActions()
        {
            _messageActions.Dismiss();
        }

        private void OnMessageActionsChanged(object sender, PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(SelectedMessage));
            OnPropertyChanged(nameof(IsMessageActionsOpen));
            OnPropertyChanged(nameof(CanPinSelectedMessage));
            OnPropertyChanged(nameof(CanUnpinSelectedMessage));
            OnPropertyChanged(nameof(CanStarSelectedMessage));
            OnPropertyChanged(nameof(CanUnstarSelectedMessage));
            OnPropertyChanged(nameof(CanDeleteSelectedMessage));
            OnPropertyChanged(nameof(CanEditSelectedMessage));
            OnPropertyChanged(nameof(CanReplySelectedMessage));
            OnPropertyChanged(nameof(CanForwardSelectedMessage));
            OnPropertyChanged(nameof(CanResendSelectedMessage));
            (EditSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (CopySelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ReplySelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ForwardSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (PinSelectedFor24HoursCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (PinSelectedFor7DaysCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (PinSelectedFor30DaysCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (UnpinSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (StarSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (UnstarSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DeleteSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ResendSelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private async Task ResendSelectedAsync()
        {
            ChatMessageViewModel message = SelectedMessage;
            if (message?.Model == null ||
                ActiveChat == null ||
                string.IsNullOrWhiteSpace(ActiveChat.JID) ||
                !_messageActions.CanResend)
            {
                return;
            }

            string chatJid = ActiveChat.JID;
            string messageId = message.Model.Id;
            DismissMessageActions();
            await _messageService.RetryFailedOutgoingAsync(chatJid, messageId);
        }

        private async Task PinSelectedAsync(bool pin, uint durationSeconds)
        {
            ChatMessageViewModel message = SelectedMessage;
            if (message == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(message.Model.RemoteJid) && ActiveChat != null)
            {
                message.Model.RemoteJid = ActiveChat.JID;
            }

            await message.SetPinnedAsync(pin, durationSeconds);
        }

        private async Task StarSelectedAsync(bool starred)
        {
            ChatMessageViewModel message = SelectedMessage;
            if (message == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(message.Model.RemoteJid) && ActiveChat != null)
            {
                message.Model.RemoteJid = ActiveChat.JID;
            }

            await message.SetStarredAsync(starred);
            OnMessageActionsChanged(this, new PropertyChangedEventArgs(nameof(CanStarSelectedMessage)));
        }

        private async Task PromptDeleteSelectedAsync()
        {
            ChatMessageViewModel message = SelectedMessage;
            if (message?.Model == null || !MessageDeleteEligibility.CanDeleteForMe(message.Model))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(message.Model.RemoteJid) && ActiveChat != null)
            {
                message.Model.RemoteJid = ActiveChat.JID;
            }

            bool isAdmin = ActiveChat != null && ActiveChat.IsGroupAdmin;
            message.SetDeleteChatContext(isAdmin);
            MessageDeleteChoice choice = await message.PromptDeleteAsync();
            if (choice == MessageDeleteChoice.ForMe)
            {
                // DeletedForMe also removes the row; call again in case the bubble was selected
                // before CreateMessageVm wired the handler on an older instance.
                TryRemoveTimelineMessage(message);
            }

            DismissMessageActions();
        }

        private bool _mentionMenuOpen;

        public int MentionSelectedIndex
        {
            get => _mentionSelectedIndex;
            private set => Set(ref _mentionSelectedIndex, value);
        }

        private int _mentionSelectedIndex;

        /// <summary>Where the caret belongs after a mention is inserted. -1 when nothing was inserted.</summary>
        public int MentionInsertCaret { get; private set; } = -1;

        /// <summary>
        /// Opens or refreshes the @ menu from the field text and caret.
        /// Groups only. A direct chat never offers members.
        /// </summary>
        public void UpdateMentionQuery(string text, int caret)
        {
            MentionInsertCaret = -1;
            NoteComposerCaret(caret);
            if (ActiveChat == null || !ActiveChat.IsGroup || ActiveChat.IsComposerLocked)
            {
                CloseMentionMenu();
                return;
            }

            int at;
            string query;
            int length;
            if (_messageService == null ||
                !_messageService.TryReadMentionToken(text, caret, out at, out query, out length))
            {
                CloseMentionMenu();
                return;
            }

            _mentionTokenStart = at;
            _mentionTokenLength = length;
            _mentionTokenCaret = caret;

            // Known members show now; the first @ asks for everyone (store first, then one IQ).
            string ensureKey = _jids.GetCanonicalJid(ActiveChat.JID) ?? ActiveChat.JID;
            if (ActiveChat.RosterCompleteness != GroupRosterCompleteness.Full &&
                _groupService != null &&
                !string.Equals(_mentionRosterEnsureJid, ensureKey, StringComparison.OrdinalIgnoreCase))
            {
                _mentionRosterEnsureJid = ensureKey;
                _ = EnsureMentionRosterAsync(ActiveChat.JID);
            }

            string everyone = _strings != null
                ? _strings.Get("ChatDetail_MentionEveryone", "Everyone")
                : "Everyone";
            string detail = _strings != null
                ? _strings.Get("ChatDetail_MentionEveryoneDetail", "Mention all group members")
                : "Mention all group members";
            IReadOnlyList<MentionChoice> rows = _messageService.SearchMentionChoices(
                ActiveChat.GroupMembers,
                query,
                everyone,
                detail,
                ActiveChat.AvatarUrl,
                IsCurrentMember);

            MentionChoices.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                MentionChoices.Add(rows[i]);
            }

            MentionSelectedIndex = -1;
            MentionSelectedIndex = 0;
            IsMentionMenuOpen = MentionChoices.Count > 0;
        }

        private async Task EnsureMentionRosterAsync(string groupJid)
        {
            if (string.IsNullOrWhiteSpace(groupJid) || _groupService == null)
            {
                return;
            }

            try
            {
                await _groupService.EnsureFullRosterAsync(groupJid, "mention")
                    .ConfigureAwait(false);

                ChatItem chat = ActiveChat;
                if (chat == null || !chat.IsGroup)
                {
                    return;
                }

                string activeKey = _jids.GetCanonicalJid(chat.JID) ?? chat.JID;
                string wantKey = _jids.GetCanonicalJid(groupJid) ?? groupJid;
                if (!string.Equals(activeKey, wantKey, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (_dispatcher == null || !IsMentionMenuOpen)
                {
                    return;
                }

                await _dispatcher.RunAsync(() =>
                {
                    if (!IsMentionMenuOpen || ActiveChat == null)
                    {
                        return;
                    }

                    UpdateMentionQuery(_messageText, _mentionTokenCaret);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[ChatDetailViewModel] Mention roster ensure failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Composer got focus: warm the group roster from the local store so the first @ has
        /// names without a network round-trip. The full fetch still waits for the @ itself.
        /// </summary>
        public void OnComposerFocused()
        {
            ChatItem chat = ActiveChat;
            if (chat == null || !chat.IsGroup || chat.HasFullGroupRoster || _groupService == null)
            {
                return;
            }

            string groupJid = chat.JID;
            if (string.IsNullOrWhiteSpace(groupJid) ||
                string.Equals(_composerWarmedGroupJid, groupJid, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _composerWarmedGroupJid = groupJid;
            _ = WarmRosterFromStoreAsync(groupJid);
        }

        private async Task WarmRosterFromStoreAsync(string groupJid)
        {
            try
            {
                await _groupService.EnsureGroupRosterLoadedFromStoreAsync(groupJid)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _diagnostics?.RecordException("roster", "warm-store-failed", ex);
            }
        }

        private bool IsCurrentMember(GroupMember member)
        {
            if (member == null || _contactService == null)
            {
                return false;
            }

            if (_contactService.IsSelf(member.Jid) || _contactService.IsSelf(member.Lid))
            {
                return true;
            }

            string phone = member.PhoneNumber;
            if (string.IsNullOrWhiteSpace(phone))
            {
                return false;
            }

            if (phone.IndexOf('@') < 0)
            {
                phone = phone + "@s.whatsapp.net";
            }

            return _contactService.IsSelf(phone);
        }

        public void MoveMentionSelection(int delta)
        {
            if (!IsMentionMenuOpen || MentionChoices.Count == 0)
            {
                return;
            }

            int next = _mentionSelectedIndex + delta;
            if (next < 0)
            {
                next = MentionChoices.Count - 1;
            }
            else if (next >= MentionChoices.Count)
            {
                next = 0;
            }

            MentionSelectedIndex = next;
        }

        /// <summary>Inserts the highlighted row. Returns false when the menu is closed.</summary>
        public bool TryAcceptSelectedMention()
        {
            if (!IsMentionMenuOpen || MentionChoices.Count == 0)
            {
                return false;
            }

            int index = _mentionSelectedIndex;
            if (index < 0 || index >= MentionChoices.Count)
            {
                index = 0;
            }

            AcceptMention(MentionChoices[index]);
            return true;
        }

        public void AcceptMention(MentionChoice choice)
        {
            if (choice == null)
            {
                return;
            }

            string shown = _mentions.Insert(choice, _mentionTokenCaret, _mentionTokenLength);
            MentionInsertCaret = _mentions.CaretAfterInsert(_mentionTokenStart, choice.Name);
            _messageText = shown;
            OnPropertyChanged(nameof(MessageText));
            RaiseSendMessageCanExecuteChanged();
            CloseMentionMenu();
        }

        private void CloseMentionMenu()
        {
            if (MentionChoices.Count > 0)
            {
                MentionChoices.Clear();
            }

            MentionSelectedIndex = 0;
            IsMentionMenuOpen = false;
        }

        public bool IsSending
        {
            get => _isSending;
            private set
            {
                Set(ref _isSending, value);
                RaiseComposerCommandsChanged();
            }
        }

        /// <summary>Mic capture state: pristine, capturing, or paused.</summary>
        public VoiceRecordingState VoiceRecordingState
        {
            get => _voiceRecordingState;
            private set
            {
                if (!Set(ref _voiceRecordingState, value))
                {
                    return;
                }

                if (value == VoiceRecordingState.Pristine)
                {
                    IsViewOnceVoice = false;
                }

                OnPropertyChanged(nameof(IsRecording));
                OnPropertyChanged(nameof(RecordingPauseGlyph));
                OnPropertyChanged(nameof(RecordingPauseLabel));
                RaiseComposerCommandsChanged();
                (ToggleRecordingPauseCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (ToggleViewOnceVoiceCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        /// <summary>True while a voice capture is open (playing or paused).</summary>
        public bool IsRecording => VoiceRecordingState != VoiceRecordingState.Pristine;

        /// <summary>View-once (single playback) voice note when sending the current recording.</summary>
        public bool IsViewOnceVoice
        {
            get => _isViewOnceVoice;
            private set => Set(ref _isViewOnceVoice, value);
        }

        /// <summary>Segoe MDL2 pause (E769) or play (E768) for the recording pause button.</summary>
        public string RecordingPauseGlyph =>
            VoiceRecordingState == VoiceRecordingState.Paused ? "\uE768" : "\uE769";

        /// <summary>Tooltip / a11y caption for pause while capturing, play while paused.</summary>
        public string RecordingPauseLabel =>
            VoiceRecordingState == VoiceRecordingState.Paused
                ? _strings.Get("ChatDetail_RecordingPlay", "Play")
                : _strings.Get("ChatDetail_RecordingPause", "Pause");

        public string RecordingElapsedText
        {
            get => _recordingElapsedText;
            private set => Set(ref _recordingElapsedText, value);
        }

        public bool HasActiveChat
        {
            get => _hasActiveChat;
            private set => Set(ref _hasActiveChat, value);
        }

        /// <summary>Shows the profile / group info pane beside (or over) the chat.</summary>
        public bool IsChatDetailInfoOpen
        {
            get => _isChatDetailInfoOpen;
            private set => Set(ref _isChatDetailInfoOpen, value);
        }

        /// <summary>Current info pane VM (null when closed). Created on demand by the factory.</summary>
        public ChatDetailInfoViewModel ChatDetailInfo
        {
            get => _chatDetailInfo;
            private set => Set(ref _chatDetailInfo, value);
        }

        public bool IsLoadingMessages
        {
            get => _isLoadingMessages;
            private set
            {
                if (Set(ref _isLoadingMessages, value))
                {
                    OnPropertyChanged(nameof(CanLoadMore));
                    OnPropertyChanged(nameof(IsTimelineBusy));
                }
            }
        }

        public bool IsLoadingMore
        {
            get => _isLoadingMore;
            private set
            {
                if (Set(ref _isLoadingMore, value))
                {
                    OnPropertyChanged(nameof(CanLoadMore));
                    OnPropertyChanged(nameof(IsTimelineBusy));
                }
            }
        }

        /// <summary>
        /// First open or load-more in flight — drives the header progress and scroll lock.
        /// </summary>
        public bool IsTimelineBusy => IsLoadingMessages || IsLoadingMore;

        /// <summary>
        /// Whether the view may request older messages (scroll near top).
        /// Service/SQLite keep data; this only gates materializing more bubble VMs.
        /// <see cref="IsLoadingMore"/> is the re-entrancy lock for that path.
        /// </summary>
        public bool CanLoadMore =>
            HasActiveChat &&
            !IsLoadingMore &&
            !IsLoadingMessages &&
            !_hasReachedStart;

        /// <summary>
        /// Marks the initial timeline fetch for the open chat (progress + scroll lock).
        /// Group subject IQ stays in <see cref="EnrichActiveChatAfterPaint"/> so Mobile can
        /// paint NarrowDetail + ProgressBar before any open-side network work.
        /// </summary>
        public void BeginLoadingMessages()
        {
            IsLoadingMessages = true;
        }

        /// <summary>Clears the initial timeline fetch flag.</summary>
        public void EndLoadingMessages()
        {
            IsLoadingMessages = false;
        }

        /// <summary>
        /// Whether the composer accepts input at all. Public because the wide-layout clip button
        /// binds its enabled state to it: with no flyout item available there is nothing worth
        /// opening, and a flyout of six greyed rows is a worse answer than a greyed button.
        /// </summary>
        public bool CanCompose =>
            ActiveChat != null &&
            !_isSending &&
            !IsRecording &&
            !IsComposerLocked;

        /// <summary>Media, voice and paste stay off while editing: an edit only replaces text.</summary>
        public bool CanAttach => CanCompose && !IsEditBarOpen;

        // ── Commands ──────────────────────────────────────────────────────────

        /// <summary>Sends the current composer text (or pending media) to the active chat.</summary>
        public ICommand SendMessageCommand { get; }

        /// <summary>Opens the picture picker and stages an image for send.</summary>
        public ICommand AttachMediaCommand { get; }

        /// <summary>Opens the music picker and sends the clip as a non-voice audio message.</summary>
        public ICommand AttachAudioCommand { get; }

        /// <summary>Opens the in-chat camera overlay (<see cref="CameraPickViewModel"/>).</summary>
        public ICommand AttachCameraCommand { get; }

        /// <summary>Opens the document picker and sends a DocumentMessage.</summary>
        public ICommand AttachFileCommand { get; }

        /// <summary>Share a contact card (system picker → vCard).</summary>
        public ICommand AttachContactCommand { get; }

        /// <summary>Stickers tab: pick a WebP (or JPG / PNG → WebP) and send it as a sticker.</summary>
        public ICommand CreateStickerCommand { get; }

        /// <summary>Share the current location (<see cref="ILocationPicker"/> → LocationMessage).</summary>
        public ICommand AttachLocationCommand { get; }

        /// <summary>
        /// Ctrl+V media paste: reads clipboard via <see cref="ICopyService"/> and sends
        /// Image / Audio / Document (text paste stays on the TextBox).
        /// </summary>
        public ICommand PasteClipboardCommand { get; }

        /// <summary>Starts audio capture for a voice note.</summary>
        public ICommand StartRecordingCommand { get; }

        /// <summary>Aborts the in-progress voice recording without sending.</summary>
        public ICommand CancelRecordingCommand { get; }

        /// <summary>Stops recording and sends the captured voice note.</summary>
        public ICommand SendRecordingCommand { get; }

        /// <summary>Pauses or resumes the in-progress voice capture.</summary>
        public ICommand ToggleRecordingPauseCommand { get; }

        /// <summary>Toggles view-once for the voice note about to be sent.</summary>
        public ICommand ToggleViewOnceVoiceCommand { get; }

        /// <summary>Leaves the chat detail surface (raises <see cref="BackRequested"/>).</summary>
        public ICommand BackCommand { get; }

        /// <summary>Pins/unpins the active chat Start live tile (toggles SQLite + SecondaryTile).</summary>
        public ICommand PinToStartCommand { get; }

        /// <summary>
        /// Deletes the open conversation for the account after asking, then leaves the surface -
        /// there is nothing behind it once the messages are gone.
        /// </summary>
        public ICommand DeleteChatCommand { get; }

        /// <summary>Exports the open chat to a WhatsApp-style zip (TXT + VCFs).</summary>
        public ICommand ExportChatCommand { get; }

        /// <summary>Placeholder until archive outbound is wired.</summary>
        public ICommand ArchiveChatCommand { get; }

        /// <summary>Placeholder until unarchive outbound is wired.</summary>
        public ICommand UnarchiveChatCommand { get; }

        public ICommand MuteFor8HoursCommand { get; }
        public ICommand MuteFor1WeekCommand { get; }
        public ICommand MuteForeverCommand { get; }
        public ICommand UnmuteLocalCommand { get; }

        /// <summary>Opens the info pane for the active chat (user or group) — header title/status.</summary>
        public ICommand OpenChatDetailInfoCommand { get; }

        /// <summary>Same pane as <see cref="OpenChatDetailInfoCommand"/>; wired from header avatar tap (not a Button).</summary>
        public ICommand OpenChatDetailInfoFromAvatarCommand { get; }

        /// <summary>Closes the info pane (bound to the panel close button).</summary>
        public ICommand CloseChatDetailInfoCommand { get; }

        public ICommand AddContactCommand { get; }

        /// <summary>1:1 only: VoIP audio (or GSM tel: fallback when no ICallService).</summary>
        public ICommand CallPhoneCommand { get; }

        /// <summary>1:1 VoIP video offer — requires <see cref="ICallService"/>.</summary>
        public ICommand CallVideoCommand { get; }

        /// <summary>Whether the Start tile for this chat is pinned (drives pin/unpin menu Visibility).</summary>
        public bool IsWidgetPinned => ActiveChat != null && ActiveChat.IsWidgetPinned;

        /// <summary>
        /// Start Live Tile pin UX (false on Windows 11). Null provider → available (tests / hosts without SKU).
        /// </summary>
        public bool AreLiveTilesAvailable =>
            _systemInfo == null || _systemInfo.LiveTilesCompatible();

        /// <summary>True when mute submenu should show duration options (not unmuted→unmute-only).</summary>
        public bool ShowMuteDurationOptions => ActiveChat != null && !ActiveChat.IsMutedLocally;

        public bool ShowUnmuteOption => ActiveChat != null && ActiveChat.IsMutedLocally;

        public bool CanAddToAddressBook =>
            _contactService != null &&
            ActiveChat != null &&
            !ActiveChat.IsGroup &&
            !ActiveChat.IsPersonal &&
            _contactService.CanAddToAddressBook(ActiveChat.JID);

        /// <summary>
        /// 1:1 chats except Notes to Self — VoIP when <see cref="ICallService"/> is wired, else GSM tel:.
        /// </summary>
        public bool CanCallPhone =>
            ActiveChat != null &&
            !ActiveChat.IsGroup &&
            !ActiveChat.IsPersonal &&
            (_calls != null ||
             (_uriLauncher != null && !string.IsNullOrEmpty(ResolveActiveChatPhone())));

        /// <summary>1:1 video — VoIP only (no GSM fallback).</summary>
        public bool CanCallVideo =>
            ActiveChat != null &&
            !ActiveChat.IsGroup &&
            !ActiveChat.IsPersonal &&
            _calls != null;

        private string ResolveActiveChatPhone()
        {
            ChatItem chat = ActiveChat;
            if (chat == null || chat.IsGroup)
            {
                return null;
            }

            if (_contactService != null)
            {
                string resolved = _contactService.TryResolvePhone(chat.JID);
                if (!string.IsNullOrEmpty(resolved))
                {
                    return resolved;
                }
            }

            return JidHelper.TryPhoneFromJid(chat.JID);
        }

        private Task CallPhoneAsync() => StartOutgoingCallAsync(isVideo: false);

        private Task CallVideoAsync() => StartOutgoingCallAsync(isVideo: true);

        private async Task StartOutgoingCallAsync(bool isVideo)
        {
            if (isVideo)
            {
                if (!CanCallVideo)
                {
                    return;
                }
            }
            else if (!CanCallPhone)
            {
                return;
            }

            ChatItem chat = ActiveChat;
            if (_calls != null && chat != null && !string.IsNullOrWhiteSpace(chat.JID))
            {
                try
                {
                    if (isVideo)
                    {
                        await _calls.StartOutgoingVideoCallAsync(chat.JID).ConfigureAwait(false);
                    }
                    else
                    {
                        await _calls.StartOutgoingAudioCallAsync(chat.JID).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _diagnostics?.Write(
                        "call",
                        isVideo ? "outgoing-video-failed" : "outgoing-failed",
                        "peer=" + chat.JID + "; " + ex.Message);
                    if (_dialogs != null)
                    {
                        await _dialogs.ShowMessageAsync(
                            _strings?.Get("ChatDetail_CallFailedTitle", "Call failed") ?? "Call failed",
                            ex.Message,
                            _strings?.Get("Common_Ok", "OK") ?? "OK").ConfigureAwait(false);
                    }
                }

                return;
            }

            if (isVideo)
            {
                return;
            }

            string phone = ResolveActiveChatPhone();
            string label = chat.GetNameResolved(_strings);
            if (string.IsNullOrWhiteSpace(label))
            {
                label = phone;
            }

            await PhoneCallPrompt.ConfirmAndCallAsync(
                phone,
                label,
                _dialogs,
                _uriLauncher,
                _strings).ConfigureAwait(false);
        }

        /// <summary>
        /// Call-event balloon / shared entry: confirm dialog only (no dialer).
        /// </summary>
        private async Task ShowCallBackDialogAsync()
        {
            if (_dialogs == null)
            {
                return;
            }

            string phone = ResolveActiveChatPhone();
            if (string.IsNullOrEmpty(phone))
            {
                return;
            }

            await _dialogs.ShowCallBackAsync(phone).ConfigureAwait(false);
        }

        /// <summary>
        /// Re-reads the local chat row before the overflow menu is built. Mute can be changed from
        /// the chat list, from a notification, or on another device, and the menu has to offer
        /// "mute" or "unmute" based on what is true now rather than on what was true when the
        /// conversation was opened.
        /// </summary>
        public void RefreshLocalChatState()
        {
            ChatItem chat = ActiveChat;
            if (chat == null || _chatStore == null)
            {
                return;
            }

            try
            {
                _chatStore.ApplyTo(chat);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[ChatDetailViewModel] RefreshLocalChatState failed: " + ex.Message);
            }

            OnPropertyChanged(nameof(ShowMuteDurationOptions));
            OnPropertyChanged(nameof(ShowUnmuteOption));
            OnPropertyChanged(nameof(IsWidgetPinned));
            RaiseMuteCommandsCanExecuteChanged();
            RaiseCanAddToAddressBook();
        }

        private void Contacts_DisplayNamesUpdated(object sender, EventArgs e)
        {
            _groupService?.InvalidateParticipantDirectChatIndex();
            _authorLabelsRebuild.Schedule();
        }

        /// <summary>
        /// Roster / Person / push names often arrive after the first run layout. Rebuild the
        /// participant index and re-label visible bubbles so short JIDs do not stick until leave/reenter.
        /// </summary>
        private void RefreshGroupAuthorLabelsAfterNamesChanged()
        {
            RaiseCanAddToAddressBook();

            ChatItem chat = ActiveChat;
            if (chat == null || !LooksLikeGroupChat(chat) || Messages.Count == 0)
            {
                return;
            }

            RebuildParticipantLookup();

            var models = new List<ChatMessage>(Messages.Count);
            for (int i = 0; i < Messages.Count; i++)
            {
                ChatMessage model = Messages[i]?.Model;
                if (model != null)
                {
                    models.Add(model);
                }
            }

            if (models.Count == 0)
            {
                return;
            }

            ApplyMessageRunLayout(models, isGroup: true, chat);
        }

        private void RaiseCanAddToAddressBook()
        {
            OnPropertyChanged(nameof(CanAddToAddressBook));
            OnPropertyChanged(nameof(CanCallPhone));
            OnPropertyChanged(nameof(CanCallVideo));
            (AddContactCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (CallPhoneCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (CallVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private async Task AddContactAsync()
        {
            ChatItem chat = ActiveChat;
            if (_contactService == null || chat == null || !CanAddToAddressBook)
            {
                return;
            }

            try
            {
                await _contactService.ShowAddToAddressBookAsync(
                    chat.GetNameResolved(_strings),
                    _contactService.TryResolvePhone(chat.JID),
                    chat.GetAvatarUrl(preferHigh: true),
                    chat.JID);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetailViewModel] Add contact failed: " + ex.Message);
            }

            RaiseCanAddToAddressBook();
        }

    }
}
