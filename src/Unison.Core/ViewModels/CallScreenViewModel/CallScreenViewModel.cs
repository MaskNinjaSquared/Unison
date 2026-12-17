// =============================================================================
// CallScreenViewModel
//
// The call screen: peer photo, status line, name, number and the audio dock,
// for whatever call ICallService is tracking. The view owns the second tick
// (RefreshClock) so Core stays free of timers.
// =============================================================================
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Unison.Core.State;

namespace Unison.Core.ViewModels
{
    public sealed class CallScreenViewModel : INotifyPropertyChanged
    {
        private const string DisplayNameContext = "call-screen";

        private readonly ICallService _calls;
        private readonly ChatStateStore _chatState;
        private readonly IDispatcher _ui;
        private readonly IStringResources _strings;
        private readonly IContactService _contacts;
        private readonly IJidResolver _jids;
        private readonly IVoicePlaybackRoutingService _routing;
        private readonly IUiSoundService _sounds;
        private readonly Func<DateTime> _utcNow;

        private ActiveCallSnapshot _call;
        private string _statusText = string.Empty;
        private string _displayName = string.Empty;
        private string _phoneNumber = string.Empty;
        private string _avatarUrl;
        private bool _ending;
        private bool _isPip;
        private bool? _routedSpeakerOn;
        private bool _ringtoneArmed;

        public CallScreenViewModel(
            ICallService calls,
            ChatStateStore chatState,
            IDispatcher ui,
            IStringResources strings = null,
            IContactService contacts = null,
            IVoicePlaybackRoutingService routing = null,
            Func<DateTime> utcNow = null,
            IJidResolver jids = null,
            IUiSoundService sounds = null)
        {
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
            _chatState = chatState ?? throw new ArgumentNullException(nameof(chatState));
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _strings = strings;
            _contacts = contacts;
            _routing = routing;
            _jids = jids;
            _sounds = sounds;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);

            AnswerCommand = new RelayCommand(() => _ = _calls.AnswerActiveCallAsync());
            // Ringing → reject; Connecting/Active → terminate (meowcaller hangup).
            DeclineCommand = new RelayCommand(() => _ = EndCallAsync());
            EndCallCommand = new RelayCommand(() => _ = EndCallAsync());
            MuteCommand = new RelayCommand(ToggleMute);
            SpeakerCommand = new RelayCommand(ToggleSpeaker);
            BluetoothCommand = new RelayCommand(() => _calls.SetBluetoothOn(!IsBluetoothOn));
            // Dialing/connecting: hang up first so the popup does not vanish while the
            // façade still thinks a call is up (looks like the screen "flashed closed").
            MessageCommand = new RelayCommand(() => _ = DeclineAndOpenChatAsync());
            ReplyWithMessageCommand = new RelayCommand(() => _ = DeclineAndOpenChatAsync());
            PipCommand = new RelayCommand(RequestPipToggle, () => CanUsePip);
            // Double-tap on the mini surface — only while already in PiP (maximize).
            ExitPipCommand = new RelayCommand(RequestPipToggle, () => CanUsePip && _isPip);
            UpgradeToVideoCommand = new RelayCommand(
                () => _ = _calls.RequestVideoUpgradeAsync(),
                () => CanUpgradeToVideo);
            StopVideoCommand = new RelayCommand(
                () => _ = _calls.StopVideoAsync(),
                () => CanStopVideo);
            ToggleVideoCommand = new RelayCommand(
                ToggleVideo,
                () => CanToggleVideo);
            AcceptVideoUpgradeCommand = new RelayCommand(
                () => _ = _calls.AcceptVideoUpgradeAsync(),
                () => IsUpgradeRequested);
            RejectVideoUpgradeCommand = new RelayCommand(
                () => _ = _calls.RejectVideoUpgradeAsync(),
                () => IsUpgradeRequested);

            _calls.ActiveCallChanged += OnActiveCallChanged;
            Apply(_calls.ActiveCall);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Payload is the peer JID to open in Chats.</summary>
        public event EventHandler<string> OpenChatRequested;

        /// <summary>Host (presenter) toggles system CompactOverlay or in-app mini call.</summary>
        public event EventHandler PipToggleRequested;

        public ICommand AnswerCommand { get; }

        /// <summary>Rejects a ringing offer (or hangs up). Same path as <see cref="EndCallCommand"/>.</summary>
        public ICommand DeclineCommand { get; }

        public ICommand EndCallCommand { get; }

        public ICommand MuteCommand { get; }

        public ICommand SpeakerCommand { get; }

        public ICommand BluetoothCommand { get; }

        public ICommand MessageCommand { get; }

        /// <summary>Rejects the ring, then asks the shell to open the peer chat.</summary>
        public ICommand ReplyWithMessageCommand { get; }

        /// <summary>Picture-in-picture: CompactOverlay on PC, in-app mini on Mobile.</summary>
        public ICommand PipCommand { get; }

        /// <summary>Leaves PiP (double-tap on the mini call). Disabled while full-screen.</summary>
        public ICommand ExitPipCommand { get; }

        /// <summary>Audio→video upgrade request (meowcaller StartVideo).</summary>
        public ICommand UpgradeToVideoCommand { get; }

        /// <summary>Stop our outbound camera while keeping the call.</summary>
        public ICommand StopVideoCommand { get; }

        /// <summary>
        /// Ring: answer-with-camera toggle. Live call: upgrade / stop / enable camera.
        /// </summary>
        public ICommand ToggleVideoCommand { get; }

        public ICommand AcceptVideoUpgradeCommand { get; }

        public ICommand RejectVideoUpgradeCommand { get; }

        public bool IsOpen => _call != null;

        /// <summary>True while the call chrome is in PiP (system or in-app).</summary>
        public bool IsPip => _isPip;

        /// <summary>PiP from ring onward; the mini chrome answers while still ringing.</summary>
        public bool CanUsePip =>
            _call != null &&
            (_call.Phase == ActiveCallPhase.Ringing ||
             _call.Phase == ActiveCallPhase.Dialing ||
             _call.Phase == ActiveCallPhase.Connecting ||
             _call.Phase == ActiveCallPhase.Active);

        public bool IsRinging =>
            _call != null && _call.Phase == ActiveCallPhase.Ringing;

        public bool IsConnected => _call != null && _call.Phase == ActiveCallPhase.Active;

        /// <summary>Mute / bluetooth: same phases CallFacade accepts (not while only ringing).</summary>
        public bool CanUseMediaControls =>
            _call != null &&
            (_call.Phase == ActiveCallPhase.Dialing ||
             _call.Phase == ActiveCallPhase.Connecting ||
             _call.Phase == ActiveCallPhase.Active);

        public bool CanToggleSpeaker =>
            _call != null &&
            (_call.Phase == ActiveCallPhase.Ringing ||
             _call.Phase == ActiveCallPhase.Connecting ||
             _call.Phase == ActiveCallPhase.Dialing ||
             _call.Phase == ActiveCallPhase.Active);

        /// <summary>One-way for the call-dock mute <c>ToggleButton</c> (toggle via <see cref="MuteCommand"/>).</summary>
        public bool IsMuted => _call != null && _call.IsMuted;

        /// <summary>One-way for the call-dock speaker <c>ToggleButton</c> (toggle via <see cref="SpeakerCommand"/>).</summary>
        public bool IsSpeakerOn => _call != null && _call.IsSpeakerOn;

        public bool IsBluetoothOn => _call != null && _call.IsBluetoothOn;

        public bool IsVideo => _call != null && _call.IsVideo;

        /// <summary>Top brand line — voice vs video (WhatsApp Legacy chrome).</summary>
        public string BrandText =>
            IsVideo
                ? Label("CallScreen_BrandVideo", "WHATSAPP VIDEO CALL")
                : Label("CallScreen_Brand", "WHATSAPP CALL");

        public bool ShowsRemoteVideo => _call != null && _call.ShowsRemoteVideo;

        public bool IsSendingVideo => _call != null && _call.IsSendingVideo;

        public bool IsUpgradePending => _call != null && _call.IsUpgradePending;

        public bool IsUpgradeRequested => _call != null && _call.IsUpgradeRequested;

        public int PeerVideoOrientation => _call != null ? _call.PeerVideoOrientation : 0;

        /// <summary>
        /// True when RTP or a video stanza set <see cref="PeerVideoOrientation"/>.
        /// False → remote surface may apply the landscape-buffer −90° fallback.
        /// </summary>
        public bool HasExplicitPeerVideoOrientation =>
            _call != null && _call.HasExplicitPeerVideoOrientation;

        /// <summary>Upgrade button: live audio call without our camera / pending request.</summary>
        public bool CanUpgradeToVideo =>
            CanUseMediaControls &&
            _call != null &&
            !_call.IsSendingVideo &&
            !_call.IsUpgradePending &&
            !_call.IsUpgradeRequested;

        public bool CanStopVideo =>
            CanUseMediaControls && _call != null && _call.IsSendingVideo;

        /// <summary>Ringing video offer — camera toggle beside reply-with-message.</summary>
        public bool ShowRingVideoToggle => IsRinging && IsVideo;

        /// <summary>
        /// Connected video with our camera and/or peer frames — fullscreen stage +
        /// auto-hiding chrome (brand + dock overlay).
        /// </summary>
        public bool UsesFullscreenVideoChrome =>
            !IsRinging && (IsSendingVideo || ShowsRemoteVideo);

        /// <summary>One-way for the ring / dock video <c>ToggleButton</c>.</summary>
        public bool IsVideoToggleOn => IsSendingVideo;

        /// <summary>Ativar vídeo / Desativar vídeo on the ring toggle.</summary>
        public string VideoToggleLabel =>
            IsVideoToggleOn
                ? Label("CallScreen_DisableVideo", "Disable video")
                : Label("CallScreen_EnableVideo", "Enable video");

        public bool CanToggleVideo =>
            ShowRingVideoToggle ||
            CanUpgradeToVideo ||
            CanStopVideo ||
            (CanUseMediaControls && IsVideo && !IsUpgradePending && !IsUpgradeRequested);

        public string StatusText
        {
            get => _statusText;
            private set => Set(ref _statusText, value);
        }

        public string DisplayName
        {
            get => _displayName;
            private set => Set(ref _displayName, value);
        }

        public string PhoneNumber
        {
            get => _phoneNumber;
            private set => Set(ref _phoneNumber, value);
        }

        public string AvatarUrl
        {
            get => _avatarUrl;
            private set
            {
                if (Set(ref _avatarUrl, value))
                {
                    OnPropertyChanged(nameof(HasAvatar));
                }
            }
        }

        public bool HasAvatar => !string.IsNullOrWhiteSpace(_avatarUrl);

        /// <summary>Recomputes the running call time; the view calls this once a second.</summary>
        public void RefreshClock()
        {
            ActiveCallSnapshot call = _call;
            if (call == null)
            {
                return;
            }

            bool video = call.IsVideo;
            StatusText = CallScreenStatusText.For(
                call.Phase,
                call.ConnectedAtUtc,
                _utcNow(),
                video
                    ? Label("CallScreen_DialingVideo", "DIALING VIDEO...")
                    : Label("CallScreen_Dialing", "DIALING..."),
                video
                    ? Label("CallScreen_ReceivingVideo", "RECEIVING VIDEO CALL...")
                    : Label("CallScreen_Receiving", "RECEIVING CALL..."),
                Label("CallScreen_Ended", "CALL ENDED"),
                Label("CallScreen_Connecting", "CONNECTING..."));
        }

        private void ToggleMute() => ApplyMute(!IsMuted);

        private void ApplyMute(bool muted)
        {
            bool current = _call != null && _call.IsMuted;
            if (!CanUseMediaControls || muted == current)
            {
                OnPropertyChanged(nameof(IsMuted));
                return;
            }

            _calls.SetMuted(muted);
            // Re-read before notify — deferred ActiveCallChanged must not leave OneWay
            // IsChecked fighting the ToggleButton with a stale unmuted snapshot (reverb).
            _call = _calls.ActiveCall;
            OnPropertyChanged(nameof(IsMuted));
        }

        private void ToggleSpeaker() => ApplySpeaker(!IsSpeakerOn);

        private void ApplySpeaker(bool on)
        {
            bool current = _call != null && _call.IsSpeakerOn;
            if (!CanToggleSpeaker || on == current)
            {
                // Snap ToggleButton IsChecked back when the change was rejected.
                OnPropertyChanged(nameof(IsSpeakerOn));
                return;
            }

            _calls.SetSpeakerOn(on);
            _call = _calls.ActiveCall;
            _routedSpeakerOn = on;
            SyncPreferredCallRoute(on);
            OnPropertyChanged(nameof(IsSpeakerOn));
        }

        private void OnActiveCallChanged(object sender, EventArgs e)
        {
            // Re-read on the UI hop — a queued Apply that captured Ringing must not
            // overwrite Answer→Active (media-ready RaiseChanged races the tap).
            _ = _ui.RunAsync(() => Apply(_calls.ActiveCall));
        }

        private void Apply(ActiveCallSnapshot call)
        {
            ActiveCallPhase? previousPhase = _call?.Phase;
            bool peerChanged = call == null || _call == null ||
                               !string.Equals(call.PeerJid, _call.PeerJid, StringComparison.Ordinal);
            _call = call;
            if (peerChanged)
            {
                ResolvePeer(call?.PeerJid);
            }

            if (call == null)
            {
                SetPipMode(false);
                _routedSpeakerOn = null;
            }
            else if (_routedSpeakerOn != call.IsSpeakerOn)
            {
                // Seed routing before AudioGraph is live (voice notes leave Speaker as default).
                _routedSpeakerOn = call.IsSpeakerOn;
                SyncPreferredCallRoute(call.IsSpeakerOn);
            }

            SyncCallSounds(previousPhase, call);
            RefreshClock();
            OnPropertyChanged(nameof(IsOpen));
            OnPropertyChanged(nameof(IsRinging));
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(CanUseMediaControls));
            OnPropertyChanged(nameof(CanToggleSpeaker));
            OnPropertyChanged(nameof(CanUsePip));
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(IsSpeakerOn));
            OnPropertyChanged(nameof(IsBluetoothOn));
            OnPropertyChanged(nameof(IsVideo));
            OnPropertyChanged(nameof(BrandText));
            OnPropertyChanged(nameof(ShowsRemoteVideo));
            OnPropertyChanged(nameof(IsSendingVideo));
            OnPropertyChanged(nameof(IsUpgradePending));
            OnPropertyChanged(nameof(IsUpgradeRequested));
            OnPropertyChanged(nameof(PeerVideoOrientation));
            OnPropertyChanged(nameof(HasExplicitPeerVideoOrientation));
            OnPropertyChanged(nameof(CanUpgradeToVideo));
            OnPropertyChanged(nameof(CanStopVideo));
            OnPropertyChanged(nameof(ShowRingVideoToggle));
            OnPropertyChanged(nameof(UsesFullscreenVideoChrome));
            OnPropertyChanged(nameof(IsVideoToggleOn));
            OnPropertyChanged(nameof(VideoToggleLabel));
            OnPropertyChanged(nameof(CanToggleVideo));
            (PipCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ExitPipCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (UpgradeToVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (StopVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ToggleVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (AcceptVideoUpgradeCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (RejectVideoUpgradeCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private void ToggleVideo()
        {
            if (ShowRingVideoToggle)
            {
                _calls.SetAnswerWithVideo(!IsSendingVideo);
                _call = _calls.ActiveCall;
                OnPropertyChanged(nameof(IsSendingVideo));
                OnPropertyChanged(nameof(IsVideoToggleOn));
                return;
            }

            if (CanStopVideo)
            {
                _ = _calls.StopVideoAsync();
                return;
            }

            if (CanUpgradeToVideo)
            {
                _ = _calls.RequestVideoUpgradeAsync();
                return;
            }

            if (CanUseMediaControls && IsVideo)
            {
                _ = _calls.SetVideoEnabledAsync(!IsSendingVideo);
            }
        }

        private void SyncPreferredCallRoute(bool speakerOn)
        {
            _routing?.SetPreferredRoute(
                speakerOn ? VoicePlaybackRoute.Speaker : VoicePlaybackRoute.Earpiece);
        }

        private void RequestPipToggle()
        {
            if (_call == null)
            {
                return;
            }

            PipToggleRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Host applies PiP chrome after CompactOverlay / in-app mini succeeds.</summary>
        public void SetPipMode(bool pip)
        {
            if (_isPip == pip)
            {
                return;
            }

            _isPip = pip;
            OnPropertyChanged(nameof(IsPip));
            (PipCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ExitPipCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private void ResolvePeer(string peerJid)
        {
            if (string.IsNullOrWhiteSpace(peerJid))
            {
                DisplayName = string.Empty;
                PhoneNumber = string.Empty;
                AvatarUrl = null;
                return;
            }

            // Calls often arrive as @lid — resolve to the PN side before reading a phone.
            string phoneLookup = ResolvePhoneLookupJid(peerJid);
            string digits = _contacts?.TryResolvePhone(phoneLookup);
            if (string.IsNullOrWhiteSpace(digits) &&
                !string.Equals(phoneLookup, peerJid, StringComparison.OrdinalIgnoreCase))
            {
                digits = _contacts?.TryResolvePhone(peerJid);
            }

            if (string.IsNullOrWhiteSpace(digits))
            {
                digits = JidHelper.TryPhoneFromJid(phoneLookup);
            }

            if (string.IsNullOrWhiteSpace(digits))
            {
                digits = JidHelper.TryPhoneFromJid(peerJid);
            }

            // Never show a LID address (or LID local-part) as the phone line.
            string phone = string.Empty;
            if (!string.IsNullOrWhiteSpace(digits) &&
                digits.IndexOf('@') < 0 &&
                !JidHelper.IsLidJid(digits))
            {
                phone = "+" + digits;
            }

            ChatItem chat = FindChatFlexible(peerJid) ?? FindChatFlexible(phoneLookup);
            string name = chat?.Name;
            if (string.IsNullOrWhiteSpace(name) && _contacts != null)
            {
                name = _contacts.ResolveDisplayName(peerJid, DisplayNameContext);
                if (string.IsNullOrWhiteSpace(name) &&
                    !string.Equals(phoneLookup, peerJid, StringComparison.OrdinalIgnoreCase))
                {
                    name = _contacts.ResolveDisplayName(phoneLookup, DisplayNameContext);
                }
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                name = phone.Length > 0 ? phone : null;
            }

            // Prefer empty over flashing xxx@lid under the title.
            DisplayName = !string.IsNullOrWhiteSpace(name)
                ? name
                : (JidHelper.IsLidJid(peerJid) ? string.Empty : peerJid);
            PhoneNumber = phone;
            // Prefer high for the full-bleed call photo; GetAvatarUrl falls back either way.
            // Same peer on a later ring keeps the same URL — null first so the Image rebinds
            // (shared BitmapImage after the previous call host Unloaded often stays blank).
            string nextAvatar = chat != null ? chat.GetAvatarUrl(preferHigh: true) : null;
            if (string.Equals(_avatarUrl, nextAvatar, StringComparison.Ordinal))
            {
                _avatarUrl = null;
                OnPropertyChanged(nameof(AvatarUrl));
                OnPropertyChanged(nameof(HasAvatar));
            }

            AvatarUrl = nextAvatar;
        }

        /// <summary>
        /// Ringtone while Dialing/Ringing; hangup cue when the call leaves the screen.
        /// </summary>
        private void SyncCallSounds(ActiveCallPhase? previousPhase, ActiveCallSnapshot call)
        {
            if (_sounds == null)
            {
                return;
            }

            bool shouldRing = call != null &&
                (call.Phase == ActiveCallPhase.Dialing || call.Phase == ActiveCallPhase.Ringing);

            if (shouldRing)
            {
                if (!_ringtoneArmed)
                {
                    _sounds.StartCallRingtone();
                    _ringtoneArmed = true;
                }

                return;
            }

            if (_ringtoneArmed)
            {
                _sounds.StopCallRingtone();
                _ringtoneArmed = false;
            }

            bool wasLive = previousPhase == ActiveCallPhase.Dialing ||
                previousPhase == ActiveCallPhase.Ringing ||
                previousPhase == ActiveCallPhase.Connecting ||
                previousPhase == ActiveCallPhase.Active;
            bool ended = call == null || call.Phase == ActiveCallPhase.Ended;
            if (wasLive && ended)
            {
                _sounds.PlayCallHangup();
            }
        }

        /// <summary>
        /// Prefer the phone-number JID when the peer arrives as @lid (alias / canonical).
        /// </summary>
        private string ResolvePhoneLookupJid(string peerJid)
        {
            if (_jids == null || string.IsNullOrWhiteSpace(peerJid))
            {
                return peerJid;
            }

            string canonical = _jids.GetCanonicalJid(peerJid);
            string lookup = !string.IsNullOrWhiteSpace(canonical) ? canonical : peerJid;
            if (JidHelper.IsPhoneJid(lookup))
            {
                return lookup;
            }

            string alias;
            if (_jids.TryGetAlias(lookup, out alias) &&
                !string.IsNullOrWhiteSpace(alias) &&
                JidHelper.IsPhoneJid(alias))
            {
                return alias;
            }

            if (_jids.TryGetAlias(peerJid, out alias) &&
                !string.IsNullOrWhiteSpace(alias) &&
                JidHelper.IsPhoneJid(alias))
            {
                return alias;
            }

            return lookup;
        }

        private ChatItem FindChatFlexible(string jid)
        {
            ChatItem chat = _chatState.FindChat(jid);
            if (chat != null)
            {
                return chat;
            }

            if (_jids == null)
            {
                return null;
            }

            string canonical = _jids.GetCanonicalJid(jid);
            if (!string.IsNullOrWhiteSpace(canonical) &&
                !string.Equals(canonical, jid, StringComparison.OrdinalIgnoreCase))
            {
                chat = _chatState.FindChat(canonical);
                if (chat != null)
                {
                    return chat;
                }
            }

            string alias;
            if (_jids.TryGetAlias(jid, out alias) && !string.IsNullOrWhiteSpace(alias))
            {
                return _chatState.FindChat(alias);
            }

            return null;
        }

        private async Task EndCallAsync()
        {
            if (_ending)
            {
                return;
            }

            _ending = true;
            try
            {
                await _calls.EndActiveCallAsync().ConfigureAwait(true);
            }
            catch
            {
                // Signaling can fail (no session / reject stanza); façade already cleared ActiveCall.
            }
            finally
            {
                _ending = false;
            }
        }

        private async Task DeclineAndOpenChatAsync()
        {
            ActiveCallSnapshot call = _call;
            string peerJid = call?.PeerJid;
            await EndCallAsync().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(peerJid))
            {
                OpenChatRequested?.Invoke(this, peerJid);
            }
        }

        private string Label(string key, string fallback) =>
            _strings?.Get(key, fallback) ?? fallback;

        private bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
