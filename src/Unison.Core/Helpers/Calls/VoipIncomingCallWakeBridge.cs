// =============================================================================
// VoipIncomingCallWakeBridge
//
// Keeps VoipCallCoordinator in sync with ICallService.ActiveCall when the app
// window is hidden, and routes system Answer/Reject back to the call façade.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;

namespace Unison.Core.Helpers.Calls
{
    public sealed class VoipIncomingCallWakeBridge
    {
        private readonly ICallService _calls;
        private readonly IVoipSystemCallHost _systemCalls;
        private readonly IAppVisibility _visibility;
        private readonly Func<ActiveCallSnapshot, string> _resolveContactName;
        private readonly Func<ActiveCallSnapshot, string> _resolveContactNumber;
        private readonly Func<string, Task> _bringToForeground;
        private readonly Func<Task> _ensureProcessKeepAlive;
        private bool _started;

        public VoipIncomingCallWakeBridge(
            ICallService calls,
            IVoipSystemCallHost systemCalls,
            IAppVisibility visibility,
            Func<ActiveCallSnapshot, string> resolveContactName,
            Func<string, Task> bringToForeground,
            Func<Task> ensureProcessKeepAlive = null,
            Func<ActiveCallSnapshot, string> resolveContactNumber = null)
        {
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
            _systemCalls = systemCalls ?? throw new ArgumentNullException(nameof(systemCalls));
            _visibility = visibility ?? throw new ArgumentNullException(nameof(visibility));
            _resolveContactName = resolveContactName ?? throw new ArgumentNullException(nameof(resolveContactName));
            _bringToForeground = bringToForeground ?? throw new ArgumentNullException(nameof(bringToForeground));
            _ensureProcessKeepAlive = ensureProcessKeepAlive;
            _resolveContactNumber = resolveContactNumber;
        }

        public void Start()
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _calls.ActiveCallChanged += (s, e) => _ = SyncAsync();
            _visibility.Changed += (s, e) => _ = SyncAsync();
            _systemCalls.AnswerRequested += OnAnswerRequested;
            _systemCalls.RejectRequested += OnRejectRequested;
            _ = SyncAsync();
        }

        private async Task SyncAsync()
        {
            if (!_systemCalls.IsAvailable)
            {
                return;
            }

            await _systemCalls.EnsureResourcesReservedAsync().ConfigureAwait(false);

            ActiveCallSnapshot call = _calls.ActiveCall;
            VoipSystemCallSyncAction action = VoipSystemCallWakePolicy.Decide(
                call,
                _systemCalls.CurrentCallId,
                _visibility.IsWindowVisible);

            if (action == VoipSystemCallSyncAction.End)
            {
                _systemCalls.NotifyEnded(_systemCalls.CurrentCallId);
                return;
            }

            // Audio and video — system UI was gated to audio-only and skipped video rings.
            if (action == VoipSystemCallSyncAction.Ring && call != null)
            {
                // Unigram RS2: Location ExtendedExecution keeps the process (and socket) alive
                // while a call update is handled. Re-apply config so a mid-ring revoke is rare.
                if (_ensureProcessKeepAlive != null)
                {
                    try
                    {
                        await _ensureProcessKeepAlive().ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                if (!string.IsNullOrWhiteSpace(_systemCalls.CurrentCallId) &&
                    !string.Equals(_systemCalls.CurrentCallId, call.CallId, StringComparison.Ordinal))
                {
                    _systemCalls.NotifyEnded(_systemCalls.CurrentCallId);
                }

                string ringName = ResolveContactName(call);
                _systemCalls.RingIncoming(new VoipSystemIncomingRequest(
                    call.CallId,
                    ringName,
                    ResolveContactNumber(call),
                    call.IsVideo,
                    ActiveCallEventPolicy.RingFreshWindow));
            }

            // Dialing / Connecting / Active: VoipPhoneCall must stay Active so Mobile
            // AudioRoutingManager.SetAudioEndpoint sticks (earpiece / viva-voz / proximity).
            if (call != null &&
                !string.IsNullOrWhiteSpace(call.CallId) &&
                VoipSystemCallWakePolicy.IsLiveMediaPhase(call.Phase))
            {
                string mediaName = ResolveContactName(call);
                _systemCalls.NotifyMediaActive(
                    call.CallId,
                    mediaName,
                    ResolveContactNumber(call));
            }
        }

        private string ResolveContactName(ActiveCallSnapshot call)
        {
            string name = _resolveContactName(call);
            if (CallPeerPhone.IsUsableDisplayName(name, call?.PeerJid))
            {
                return name.Trim();
            }

            string phone = ResolveContactNumber(call);
            if (!string.IsNullOrWhiteSpace(phone) &&
                !string.Equals(phone, call?.CallId, StringComparison.Ordinal))
            {
                return phone;
            }

            // Never surface raw xxx@lid as the system contact name.
            return call?.CallId ?? string.Empty;
        }

        private string ResolveContactNumber(ActiveCallSnapshot call)
        {
            if (_resolveContactNumber != null)
            {
                string resolved = _resolveContactNumber(call);
                if (!string.IsNullOrWhiteSpace(resolved) && resolved.IndexOf('@') < 0)
                {
                    return resolved.Trim();
                }
            }

            // Prefer empty over flashing a LID JID under the system call name.
            return call?.CallId ?? string.Empty;
        }

        private void OnAnswerRequested(object sender, VoipSystemCallIdEventArgs e)
        {
            _ = AnswerFromSystemAsync(e?.CallId);
        }

        private async Task AnswerFromSystemAsync(string callId)
        {
            ActiveCallSnapshot active = _calls.ActiveCall;
            string resolvedId = !string.IsNullOrWhiteSpace(callId)
                ? callId
                : active?.CallId;

            if (active != null &&
                active.Phase == ActiveCallPhase.Ringing &&
                (string.IsNullOrWhiteSpace(callId) ||
                 string.Equals(active.CallId, callId, StringComparison.Ordinal)))
            {
                await _calls.AnswerActiveCallAsync().ConfigureAwait(false);
            }

            // Mobile: protocol LaunchUri foregrounds the app; Window.Activate alone does not.
            try
            {
                await _bringToForeground(resolvedId ?? string.Empty).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        private void OnRejectRequested(object sender, VoipSystemCallIdEventArgs e)
        {
            _ = RejectFromSystemAsync(e?.CallId);
        }

        private async Task RejectFromSystemAsync(string callId)
        {
            ActiveCallSnapshot active = _calls.ActiveCall;
            if (active != null &&
                (string.IsNullOrWhiteSpace(callId) ||
                 string.Equals(active.CallId, callId, StringComparison.Ordinal)))
            {
                await _calls.EndActiveCallAsync().ConfigureAwait(false);
            }

            _systemCalls.NotifyEnded(callId);
        }
    }
}
