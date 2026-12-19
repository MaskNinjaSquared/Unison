// =============================================================================
// UwpVoipSystemCallHost
//
// VoipCallCoordinator adapter. Raises the system incoming-call UI so Mobile can
// bring Unison forward on Answer. Keeps VoipPhoneCall Active for the call lifetime
// so AudioRoutingManager.SetAudioEndpoint (earpiece / viva-voz) sticks on W10M.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Unison.Uwp.Services;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Calls;
using Windows.Foundation.Metadata;
using Windows.System;
using Windows.UI.Xaml;

namespace Unison.Uwp.Services.Calls
{
    internal sealed class UwpVoipSystemCallHost : IVoipSystemCallHost
    {
        public const string CallTaskEntryPoint = "Unison.Background.VoipCallResourceTask";

        /// <summary>System VoIP scheme (Unigram RS2); used as RequestNewIncomingCall context.</summary>
        public const string SystemProtocolScheme = "ms-voip-call";

        /// <summary>App-owned deep link; also accepted in OnActivated.</summary>
        public const string ProtocolScheme = VoipCallActivationUri.AppScheme;

        private readonly ILocalSettings _localSettings;
        private readonly object _gate = new object();
        private VoipPhoneCall _current;
        private string _currentCallId;
        private bool _accepted;
        private bool _mediaActive;
        private bool _resourcesReserved;
        private bool _reserveAttempted;

        public UwpVoipSystemCallHost(ILocalSettings localSettings)
        {
            _localSettings = localSettings;
        }

        public bool IsAvailable =>
            ApiInformation.IsTypePresent("Windows.ApplicationModel.Calls.VoipCallCoordinator");

        public string CurrentCallId
        {
            get
            {
                lock (_gate)
                {
                    return _currentCallId;
                }
            }
        }

        public event EventHandler<VoipSystemCallIdEventArgs> AnswerRequested;

        public event EventHandler<VoipSystemCallIdEventArgs> RejectRequested;

        public async Task EnsureResourcesReservedAsync()
        {
            if (!IsAvailable || _resourcesReserved || _reserveAttempted)
            {
                return;
            }

            _reserveAttempted = true;
            try
            {
                await VoipCallCoordinator.GetDefault()
                    .ReserveCallResourcesAsync(CallTaskEntryPoint);
                _resourcesReserved = true;
            }
            catch
            {
                // Slot / task registration may fail on Desktop; RingIncoming still tried.
            }
        }

        public void RingIncoming(VoipSystemIncomingRequest request)
        {
            if (!IsAvailable || request == null || string.IsNullOrWhiteSpace(request.CallId))
            {
                return;
            }

            try
            {
                VoipPhoneCallMedia media = request.IsVideo
                    ? (VoipPhoneCallMedia.Audio | VoipPhoneCallMedia.Video)
                    : VoipPhoneCallMedia.Audio;

                string context = SystemProtocolScheme + ":incoming?callId=" +
                    Uri.EscapeDataString(request.CallId);
                string contactName = string.IsNullOrWhiteSpace(request.ContactName)
                    ? request.ContactNumber
                    : request.ContactName;
                string contactNumber = string.IsNullOrWhiteSpace(request.ContactNumber)
                    ? request.CallId
                    : request.ContactNumber;

                Uri ringtoneUri = ResolveSystemRingtoneUri();
                VoipPhoneCall call = VoipCallCoordinator.GetDefault().RequestNewIncomingCall(
                    context,
                    contactName ?? string.Empty,
                    contactNumber ?? string.Empty,
                    contactImage: null,
                    serviceName: "Unison",
                    brandingImage: null,
                    callDetails: request.IsVideo ? "Video call" : "Voice call",
                    ringtone: ringtoneUri,
                    media,
                    request.RingTimeout <= TimeSpan.Zero
                        ? TimeSpan.FromSeconds(45)
                        : request.RingTimeout);

                call.AnswerRequested += OnAnswerRequested;
                call.RejectRequested += OnRejectRequested;
                call.EndRequested += OnEndRequested;

                lock (_gate)
                {
                    DetachCurrent_NoLock(notifyEnded: true);
                    _current = call;
                    _currentCallId = request.CallId;
                    _accepted = false;
                    _mediaActive = false;
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-ring",
                    "callId=" + request.CallId +
                    "; ringtone=" + (ringtoneUri == null ? "windows-default" : "whatsapp"));
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-ring-failed",
                    ex.Message);
            }
        }

        /// <summary>
        /// WhatsApp → packaged asset Uri; WindowsDefault → null (OS VoIP ringtone).
        /// </summary>
        private Uri ResolveSystemRingtoneUri()
        {
            CallRingtone choice = CallRingtonePreference.Resolve(_localSettings);
            if (choice != CallRingtone.WhatsApp)
            {
                return null;
            }

            return new Uri(CallRingtonePreference.WhatsAppAssetUri);
        }

        public void NotifyMediaActive(string callId, string contactName, string contactNumber)
        {
            if (!IsAvailable || string.IsNullOrWhiteSpace(callId))
            {
                return;
            }

            VoipPhoneCall call;
            bool needAccept;
            bool alreadyActive;
            lock (_gate)
            {
                if (_current != null &&
                    string.Equals(_currentCallId, callId, StringComparison.Ordinal))
                {
                    call = _current;
                    needAccept = !_accepted;
                    alreadyActive = _mediaActive;
                }
                else
                {
                    call = null;
                    needAccept = false;
                    alreadyActive = false;
                }
            }

            if (call == null)
            {
                call = TryCreateOutgoingMediaCall(callId, contactName, contactNumber);
                if (call == null)
                {
                    return;
                }

                needAccept = false;
                alreadyActive = false;
            }

            if (needAccept)
            {
                try
                {
                    call.NotifyCallAccepted(VoipPhoneCallMedia.Audio);
                    lock (_gate)
                    {
                        if (ReferenceEquals(_current, call))
                        {
                            _accepted = true;
                        }
                    }

                    RuntimeDiagnosticsService.Instance.Write(
                        "call",
                        "voip-system-accepted",
                        "callId=" + callId);
                }
                catch (Exception ex)
                {
                    RuntimeDiagnosticsService.Instance.Write(
                        "call",
                        "voip-system-accepted-failed",
                        ex.Message);
                }
            }

            if (alreadyActive)
            {
                return;
            }

            try
            {
                call.NotifyCallActive();
                lock (_gate)
                {
                    if (ReferenceEquals(_current, call))
                    {
                        _mediaActive = true;
                        _accepted = true;
                    }
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-active",
                    "callId=" + callId);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-active-failed",
                    ex.Message);
            }
        }

        public void NotifyEnded(string callId)
        {
            VoipPhoneCall ending;
            lock (_gate)
            {
                if (_current == null)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(callId) &&
                    !string.Equals(_currentCallId, callId, StringComparison.Ordinal))
                {
                    return;
                }

                ending = _current;
                DetachCurrent_NoLock(notifyEnded: false);
            }

            try
            {
                ending.NotifyCallEnded();
            }
            catch
            {
            }

            RuntimeDiagnosticsService.Instance.Write(
                "call",
                "voip-system-ended",
                "callId=" + (callId ?? string.Empty));
        }

        /// <summary>
        /// Foregrounds Unison after a system Answer via own-protocol activation (Mobile-safe).
        /// </summary>
        public static async Task ActivateAppForAnswerAsync(string callId)
        {
            string uri = VoipCallActivationUri.ForAnswer(callId);
            RuntimeDiagnosticsService.Instance.Write("call", "activate-launch", "uri=" + uri);

            try
            {
                var options = new LauncherOptions();
                try
                {
                    options.TargetApplicationPackageFamilyName = Package.Current.Id.FamilyName;
                }
                catch
                {
                }

                await Launcher.LaunchUriAsync(new Uri(uri), options);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "activate-launch-failed",
                    ex.Message);
            }

            try
            {
                Window.Current?.Activate();
            }
            catch
            {
            }
        }

        private VoipPhoneCall TryCreateOutgoingMediaCall(
            string callId,
            string contactName,
            string contactNumber)
        {
            try
            {
                string name = string.IsNullOrWhiteSpace(contactName)
                    ? (contactNumber ?? callId)
                    : contactName;
                string number = string.IsNullOrWhiteSpace(contactNumber)
                    ? callId
                    : contactNumber;
                string context = ProtocolScheme + ":media?callId=" +
                    Uri.EscapeDataString(callId);

                VoipPhoneCall call = VoipCallCoordinator.GetDefault().RequestNewOutgoingCall(
                    context,
                    name ?? string.Empty,
                    "Unison",
                    VoipPhoneCallMedia.Audio);

                call.EndRequested += OnEndRequested;
                call.RejectRequested += OnRejectRequested;

                lock (_gate)
                {
                    DetachCurrent_NoLock(notifyEnded: true);
                    _current = call;
                    _currentCallId = callId;
                    _accepted = true;
                    _mediaActive = false;
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-outgoing",
                    "callId=" + callId);
                return call;
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-outgoing-failed",
                    ex.Message);
                return null;
            }
        }

        private void OnAnswerRequested(VoipPhoneCall sender, CallAnswerEventArgs args)
        {
            string callId;
            lock (_gate)
            {
                callId = _currentCallId;
                // Keep the VoipPhoneCall — NotifyCallActive (via NotifyMediaActive) needs it
                // for AudioRoutingManager on Mobile.
            }

            try
            {
                sender.NotifyCallAccepted(VoipPhoneCallMedia.Audio);
                lock (_gate)
                {
                    if (ReferenceEquals(_current, sender))
                    {
                        _accepted = true;
                    }
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-accepted",
                    "callId=" + (callId ?? string.Empty) + "; source=system-answer");
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "call",
                    "voip-system-accepted-failed",
                    ex.Message);
            }

            AnswerRequested?.Invoke(this, new VoipSystemCallIdEventArgs(callId));
        }

        private void OnRejectRequested(VoipPhoneCall sender, CallRejectEventArgs args)
        {
            string callId;
            lock (_gate)
            {
                callId = _currentCallId;
                DetachCurrent_NoLock(notifyEnded: false);
            }

            try
            {
                sender.NotifyCallEnded();
            }
            catch
            {
            }

            RejectRequested?.Invoke(this, new VoipSystemCallIdEventArgs(callId));
        }

        private void OnEndRequested(VoipPhoneCall sender, CallStateChangeEventArgs args)
        {
            string callId;
            lock (_gate)
            {
                callId = _currentCallId;
                DetachCurrent_NoLock(notifyEnded: false);
            }

            try
            {
                sender.NotifyCallEnded();
            }
            catch
            {
            }

            RejectRequested?.Invoke(this, new VoipSystemCallIdEventArgs(callId));
        }

        private void DetachCurrent_NoLock(bool notifyEnded)
        {
            if (_current == null)
            {
                return;
            }

            VoipPhoneCall ending = _current;
            try
            {
                ending.AnswerRequested -= OnAnswerRequested;
                ending.RejectRequested -= OnRejectRequested;
                ending.EndRequested -= OnEndRequested;
            }
            catch
            {
            }

            _current = null;
            _currentCallId = null;
            _accepted = false;
            _mediaActive = false;

            if (!notifyEnded)
            {
                return;
            }

            try
            {
                ending.NotifyCallEnded();
            }
            catch
            {
            }
        }
    }
}
