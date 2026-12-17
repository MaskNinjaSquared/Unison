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
        private readonly Func<DateTime> _utcNow;

        private ActiveCallSnapshot _call;
        private string _statusText = string.Empty;
        private string _displayName = string.Empty;
        private string _phoneNumber = string.Empty;
        private string _avatarUrl;
        private bool _ending;
        private bool _isPip;
        private bool? _routedSpeakerOn;

        public CallScreenViewModel(
            ICallService calls,
            ChatStateStore chatState,
            IDispatcher ui,
            IStringResources strings = null,
            IContactService contacts = null,
            IVoicePlaybackRoutingService routing = null,
            Func<DateTime> utcNow = null,
            IJidResolver jids = null)
        {
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
            _chatState = chatState ?? throw new ArgumentNullException(nameof(chatState));
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _strings = strings;
            _contacts = contacts;
            _routing = routing;
            _jids = jids;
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
            UpgradeToVideoCommand = new RelayCommand(
                () => _ = _calls.RequestVideoUpgradeAsync(),
                () => CanUpgradeToVideo);
            StopVideoCommand = new RelayCommand(
                () => _ = _calls.StopVideoAsync(),
                () => CanStopVideo);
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

        /// <summary>Audio→video upgrade request (meowcaller StartVideo).</summary>
        public ICommand UpgradeToVideoCommand { get; }

        /// <summary>Stop our outbound camera while keeping the call.</summary>
        public ICommand StopVideoCommand { get; }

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

        public bool ShowsRemoteVideo => _call != null && _call.ShowsRemoteVideo;

        public bool IsSendingVideo => _call != null && _call.IsSendingVideo;

        public bool IsUpgradePending => _call != null && _call.IsUpgradePending;

        public bool IsUpgradeRequested => _call != null && _call.IsUpgradeRequested;

        public int PeerVideoOrientation => _call != null ? _call.PeerVideoOrientation : 0;

        /// <summary>Upgrade button: live audio call without our camera / pending request.</summary>
        public bool CanUpgradeToVideo =>
            CanUseMediaControls &&
            _call != null &&
            !_call.IsSendingVideo &&
            !_call.IsUpgradePending &&
            !_call.IsUpgradeRequested;

        public bool CanStopVideo =>
            CanUseMediaControls && _call != null && _call.IsSendingVideo;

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

            StatusText = CallScreenStatusText.For(
                call.Phase,
                call.ConnectedAtUtc,
                _utcNow(),
                Label("CallScreen_Dialing", "DIALING..."),
                Label("CallScreen_Receiving", "RECEIVING CALL..."),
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
            OnPropertyChanged(nameof(ShowsRemoteVideo));
            OnPropertyChanged(nameof(IsSendingVideo));
            OnPropertyChanged(nameof(IsUpgradePending));
            OnPropertyChanged(nameof(IsUpgradeRequested));
            OnPropertyChanged(nameof(PeerVideoOrientation));
            OnPropertyChanged(nameof(CanUpgradeToVideo));
            OnPropertyChanged(nameof(CanStopVideo));
            (PipCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (UpgradeToVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (StopVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (AcceptVideoUpgradeCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (RejectVideoUpgradeCommand as RelayCommand)?.RaiseCanExecuteChanged();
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

            string digits = _contacts?.TryResolvePhone(peerJid);
            if (string.IsNullOrWhiteSpace(digits))
            {
                digits = JidHelper.TryPhoneFromJid(peerJid);
            }

            string phone = string.IsNullOrWhiteSpace(digits) ? string.Empty : "+" + digits;
            ChatItem chat = FindChatFlexible(peerJid);
            string name = chat?.Name;
            if (string.IsNullOrWhiteSpace(name) && _contacts != null)
            {
                name = _contacts.ResolveDisplayName(peerJid, DisplayNameContext);
            }

            DisplayName = !string.IsNullOrWhiteSpace(name) ? name : (phone.Length > 0 ? phone : peerJid);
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
