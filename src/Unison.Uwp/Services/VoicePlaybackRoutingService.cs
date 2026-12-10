using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Windows.Devices.Enumeration;
using Windows.Devices.Sensors;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Media.Playback;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace Unison.Uwp.Services
{
    /// <summary>
    /// Mobile routing for voice notes and calls: loudspeaker (notes) / chrome preference
    /// (calls), with earpiece + screen-off while proximity reports near-ear.
    /// Desktop is a no-op (media defaults).
    /// </summary>
    public sealed class VoicePlaybackRoutingService : IVoicePlaybackRoutingService
    {
        private readonly ISystemInfoProvider _systemInfo;
        private readonly object _gate = new object();

        private MediaPlayer _player;
        private bool _sessionActive;
        private bool _callAudioActive;
        /// <summary>True after call chrome set a route (otherwise call audio defaults to earpiece).</summary>
        private bool _callRoutePinned;
        /// <summary>
        /// Call chrome intent (viva-voz toggle). Proximity may force earpiece without
        /// changing this; far restores it.
        /// </summary>
        private VoicePlaybackRoute _callPreferredRoute = VoicePlaybackRoute.Earpiece;
        private int _callReassertGeneration;
        private bool _nearEar;
        private VoicePlaybackRoute _currentRoute = VoicePlaybackRoute.Speaker;

        private ProximitySensor _proximitySensor;
        private TypedEventHandler<ProximitySensor, ProximitySensorReadingChangedEventArgs> _proximityHandler;
        private ProximitySensorDisplayOnOffController _displayController;
        private bool _proximityLookupStarted;
        private CoreDispatcher _dispatcher;

        private readonly IRuntimeDiagnostics _diagnostics;

        public VoicePlaybackRoutingService(
            ISystemInfoProvider systemInfo,
            IRuntimeDiagnostics diagnostics)
        {
            _systemInfo = systemInfo ?? throw new ArgumentNullException(nameof(systemInfo));
            _diagnostics = diagnostics;
        }

        /// <summary>Call-route lines go to the health ring; voice-note chatter stays in Debug.</summary>
        private void TraceCallRoute(string detail)
        {
            Debug.WriteLine("[VoicePlaybackRouting] " + detail);
            if (IsCallAudioActive() || IsCallRoutePinned())
            {
                _diagnostics?.Write("call", "audio-route", detail);
            }
        }

        private bool IsCallRoutePinned()
        {
            lock (_gate)
            {
                return _callRoutePinned;
            }
        }

        public bool IsSupported =>
            _systemInfo.IsMobile() && !_systemInfo.IsContinuum();

        public VoicePlaybackRoute CurrentRoute
        {
            get
            {
                lock (_gate)
                {
                    return _currentRoute;
                }
            }
        }

        public string PreferredAudioCategory =>
            !IsSupported || HasExternalHeadset()
                ? "Media"
                : "Communications";

        public event EventHandler<VoicePlaybackRoute> RouteChanged;

        public void AttachPlayer(object mediaPlayer)
        {
            var player = mediaPlayer as MediaPlayer;
            lock (_gate)
            {
                _player = player;
            }
        }

        public void DetachPlayer()
        {
            EndSession();
            lock (_gate)
            {
                _player = null;
            }
        }

        public void BeginSession()
        {
            if (!IsSupported)
            {
                return;
            }

            CaptureDispatcher();
            bool alreadyActive;
            bool callHoldsRoute;
            lock (_gate)
            {
                alreadyActive = _sessionActive;
                _sessionActive = true;
                _nearEar = false;
                callHoldsRoute = _callAudioActive;
            }

            if (alreadyActive)
            {
                return;
            }

            if (callHoldsRoute)
            {
                // In-call: do not force loudspeaker for a voice note under the call.
                Debug.WriteLine("[VoicePlaybackRouting] session-begin skipped (call audio active)");
                return;
            }

            if (HasExternalHeadset())
            {
                // Wired / Bluetooth headset: leave the OS on the headset. Do not
                // force Speakerphone (or reassert it) — that is what sent voice notes
                // to the loudspeaker while earphones were plugged in.
                ApplyHeadsetPassthrough("session-begin-headset");
                return;
            }

            // Communications defaults to earpiece on Mobile — force speaker now and
            // again shortly after Play when the render graph is live (SetAudioEndpoint
            // is ignored before an active Communications stream exists).
            ApplyRoute(VoicePlaybackRoute.Speaker, "session-begin");
            _ = EnsureProximityAsync();
            _ = ReassertSpeakerAfterStreamStartsAsync();
        }

        public void EndSession()
        {
            if (!IsSupported)
            {
                return;
            }

            // Voice-note teardown must not yank a live call onto speakerphone or
            // drop the call's proximity / screen-off controller.
            if (IsCallAudioActive())
            {
                lock (_gate)
                {
                    _sessionActive = false;
                    // Keep _nearEar — call proximity still owns the override.
                }

                Debug.WriteLine("[VoicePlaybackRouting] session-end skipped (call audio active)");
                return;
            }

            lock (_gate)
            {
                _sessionActive = false;
                _nearEar = false;
            }

            ReleaseDisplayController();
            DetachProximity();
            ApplyRoute(VoicePlaybackRoute.Speaker, "session-end");
        }

        public void SetPreferredRoute(VoicePlaybackRoute route)
        {
            if (!IsSupported)
            {
                return;
            }

            // Call chrome owns this API — pin so NotifyCallAudioActive does not inherit
            // the voice-note Speaker default.
            lock (_gate)
            {
                _callRoutePinned = true;
                _callPreferredRoute = route;
            }

            // Near-ear is a temporary override: remember intent, stay on earpiece until far.
            if (IsCallAudioActive() && IsNearEar())
            {
                TraceCallRoute("preferred deferred (near-ear) " + route);
                return;
            }

            TraceCallRoute("preferred " + route + " callAudio=" + IsCallAudioActive());
            ApplyRoute(route, "preferred");
            if (IsCallAudioActive())
            {
                _ = ReassertPreferredAfterCallStreamAsync("preferred-live");
            }
        }

        public void NotifyCallAudioActive()
        {
            if (!IsSupported)
            {
                _diagnostics?.Write("call", "audio-route", "unsupported (not mobile handset)");
                return;
            }

            CaptureDispatcher();
            VoicePlaybackRoute preferred;
            lock (_gate)
            {
                _callAudioActive = true;
                // Calls default to earpiece (handset). Voice notes leave _currentRoute=Speaker —
                // do not inherit that unless the call chrome already pinned viva-voz.
                if (!_callRoutePinned)
                {
                    _callPreferredRoute = VoicePlaybackRoute.Earpiece;
                    _currentRoute = VoicePlaybackRoute.Earpiece;
                }

                preferred = _callPreferredRoute;
            }

            // Communications stream is up — SetAudioEndpoint can stick now.
            if (!IsNearEar())
            {
                ApplyRoute(preferred, "call-audio-active");
            }
            else
            {
                ApplyRoute(VoicePlaybackRoute.Earpiece, "call-audio-active-near");
                EnsureDisplayController();
            }

            _ = EnsureProximityAsync();
            _ = ReassertPreferredAfterCallStreamAsync("call-audio");
        }

        public void NotifyCallAudioEnded()
        {
            bool voiceSession;
            lock (_gate)
            {
                _callAudioActive = false;
                _callRoutePinned = false;
                _callPreferredRoute = VoicePlaybackRoute.Earpiece;
                _callReassertGeneration++;
                voiceSession = _sessionActive;
            }

            if (voiceSession)
            {
                // Voice note still owns proximity; do not detach.
                TraceCallRoute("call-audio-ended (voice session keeps proximity)");
                return;
            }

            ReleaseDisplayController();
            DetachProximity();
            lock (_gate)
            {
                _nearEar = false;
            }

            TraceCallRoute("call-audio-ended proximity released");
        }

        private async Task ReassertSpeakerAfterStreamStartsAsync()
        {
            try
            {
                // First assert after a tick (Play may not have opened yet).
                await Task.Delay(120).ConfigureAwait(true);
                if (!IsSessionActive() || IsNearEar() || HasExternalHeadset())
                {
                    return;
                }

                ApplyRoute(VoicePlaybackRoute.Speaker, "reassert-early");

                // Second assert once the decoder usually has a live render path.
                await Task.Delay(350).ConfigureAwait(true);
                if (!IsSessionActive() || IsNearEar() || HasExternalHeadset())
                {
                    return;
                }

                ApplyRoute(VoicePlaybackRoute.Speaker, "reassert-late");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] ReassertSpeaker: " + ex.Message);
            }
        }

        /// <summary>
        /// Call AudioGraph: same delayed SetAudioEndpoint pattern as voice notes, but
        /// reapplies the chrome preferred route (not always Speaker). Skips while
        /// near-ear so reassert does not fight proximity.
        /// </summary>
        private async Task ReassertPreferredAfterCallStreamAsync(string reasonPrefix)
        {
            int generation;
            lock (_gate)
            {
                _callReassertGeneration++;
                generation = _callReassertGeneration;
            }

            try
            {
                await Task.Delay(120).ConfigureAwait(true);
                if (!IsCallAudioActive() || !IsReassertCurrent(generation) ||
                    HasExternalHeadset() || IsNearEar())
                {
                    return;
                }

                ApplyRoute(GetCallPreferredRoute(), reasonPrefix + "-reassert-early");

                await Task.Delay(350).ConfigureAwait(true);
                if (!IsCallAudioActive() || !IsReassertCurrent(generation) ||
                    HasExternalHeadset() || IsNearEar())
                {
                    return;
                }

                ApplyRoute(GetCallPreferredRoute(), reasonPrefix + "-reassert-late");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] ReassertCall: " + ex.Message);
            }
        }

        private VoicePlaybackRoute GetCallPreferredRoute()
        {
            lock (_gate)
            {
                return _callPreferredRoute;
            }
        }

        private bool IsSessionActive()
        {
            lock (_gate)
            {
                return _sessionActive;
            }
        }

        private bool IsCallAudioActive()
        {
            lock (_gate)
            {
                return _callAudioActive;
            }
        }

        private bool IsReassertCurrent(int generation)
        {
            lock (_gate)
            {
                return _callReassertGeneration == generation;
            }
        }

        private bool IsNearEar()
        {
            lock (_gate)
            {
                return _nearEar;
            }
        }

        private void CaptureDispatcher()
        {
            try
            {
                _dispatcher = Window.Current?.Dispatcher ?? _dispatcher;
            }
            catch
            {
            }
        }

        private async Task EnsureProximityAsync()
        {
            if (_proximitySensor != null || _proximityLookupStarted)
            {
                return;
            }

            _proximityLookupStarted = true;
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Devices.Sensors.ProximitySensor"))
                {
                    return;
                }

                string selector = ProximitySensor.GetDeviceSelector();
                DeviceInformationCollection devices = await DeviceInformation.FindAllAsync(selector);
                if (devices == null || devices.Count == 0)
                {
                    Debug.WriteLine("[VoicePlaybackRouting] No proximity sensor");
                    return;
                }

                _proximitySensor = ProximitySensor.FromId(devices[0].Id);
                if (_proximitySensor == null)
                {
                    return;
                }

                _proximityHandler = OnProximityReadingChanged;
                _proximitySensor.ReadingChanged += _proximityHandler;
                Debug.WriteLine("[VoicePlaybackRouting] Proximity hooked");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] Proximity: " + ex.Message);
            }
        }

        private void DetachProximity()
        {
            try
            {
                if (_proximitySensor != null && _proximityHandler != null)
                {
                    _proximitySensor.ReadingChanged -= _proximityHandler;
                }
            }
            catch
            {
            }

            _proximitySensor = null;
            _proximityHandler = null;
            _proximityLookupStarted = false;
        }

        private async void OnProximityReadingChanged(
            ProximitySensor sender,
            ProximitySensorReadingChangedEventArgs args)
        {
            bool near = args?.Reading != null && args.Reading.IsDetected;
            try
            {
                var dispatcher = _dispatcher;
                if (dispatcher != null && !dispatcher.HasThreadAccess)
                {
                    await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ApplyProximity(near));
                }
                else
                {
                    ApplyProximity(near);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] Proximity dispatch: " + ex.Message);
            }
        }

        private void ApplyProximity(bool near)
        {
            bool callActive = IsCallAudioActive();
            bool sessionActive = IsSessionActive();
            if ((!sessionActive && !callActive) || HasExternalHeadset())
            {
                return;
            }

            bool changed;
            lock (_gate)
            {
                changed = _nearEar != near;
                _nearEar = near;
            }

            if (!changed)
            {
                return;
            }

            if (near)
            {
                TraceCallRoute("proximity-near earpiece + display-off");
                ApplyRoute(VoicePlaybackRoute.Earpiece, "proximity-near");
                EnsureDisplayController();
                return;
            }

            ReleaseDisplayController();
            if (callActive)
            {
                VoicePlaybackRoute preferred = GetCallPreferredRoute();
                TraceCallRoute("proximity-far restore " + preferred);
                ApplyRoute(preferred, "proximity-far-call");
            }
            else
            {
                ApplyRoute(VoicePlaybackRoute.Speaker, "proximity-far");
            }
        }

        private void ApplyHeadsetPassthrough(string reason)
        {
            MediaPlayer player;
            lock (_gate)
            {
                player = _player;
                _currentRoute = VoicePlaybackRoute.Speaker;
            }

            try
            {
                if (player != null)
                {
                    player.AudioCategory = MediaPlayerAudioCategory.Media;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] Headset Media: " + ex.Message);
            }

            try
            {
                RouteChanged?.Invoke(this, VoicePlaybackRoute.Speaker);
            }
            catch
            {
            }

            TraceCallRoute("headset-passthrough reason=" + (reason ?? string.Empty));
        }

        private void ApplyRoute(VoicePlaybackRoute route, string reason)
        {
            if (HasExternalHeadset())
            {
                ApplyHeadsetPassthrough(reason ?? "headset");
                return;
            }

            MediaPlayer player;
            lock (_gate)
            {
                player = _player;
                _currentRoute = route;
            }

            bool speaker = route == VoicePlaybackRoute.Speaker;
            bool routed = false;

            try
            {
                if (player != null)
                {
                    // Communications is required for AudioRoutingManager endpoints.
                    player.AudioCategory = MediaPlayerAudioCategory.Communications;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] AudioCategory Communications: " + ex.Message);
            }

            routed = TrySetAudioEndpoint(speaker, reason);

            // Fallback when routing APIs/capability are missing: Media = loudspeaker on Mobile.
            // Never use this when a headset is connected — that path is handled above.
            if (speaker && !routed && player != null)
            {
                try
                {
                    player.AudioCategory = MediaPlayerAudioCategory.Media;
                    Debug.WriteLine(
                        "[VoicePlaybackRouting] Fallback AudioCategory=Media (speaker) reason=" +
                        (reason ?? string.Empty));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[VoicePlaybackRouting] Media fallback: " + ex.Message);
                }
            }

            try
            {
                RouteChanged?.Invoke(this, route);
            }
            catch
            {
            }

            Debug.WriteLine(
                "[VoicePlaybackRouting] route=" + route +
                " routed=" + routed +
                " reason=" + (reason ?? string.Empty));
        }

        /// <summary>
        /// <see cref="Windows.Phone.Media.Devices.AvailableAudioRoutingEndpoints"/> only
        /// flags Earpiece / Speakerphone / Bluetooth — wired headset is not listed there.
        /// Detect wired (and active BT) via <c>GetAudioEndpoint()</c>.
        /// </summary>
        private static bool HasExternalHeadset()
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Phone.Media.Devices.AudioRoutingManager"))
                {
                    return false;
                }

                var manager = Windows.Phone.Media.Devices.AudioRoutingManager.GetDefault();
                if (manager == null)
                {
                    return false;
                }

                var available = manager.AvailableAudioEndpoints;
                if ((available & Windows.Phone.Media.Devices.AvailableAudioRoutingEndpoints.Bluetooth) != 0)
                {
                    return true;
                }

                var current = manager.GetAudioEndpoint();
                return current == Windows.Phone.Media.Devices.AudioRoutingEndpoint.WiredHeadset
                    || current == Windows.Phone.Media.Devices.AudioRoutingEndpoint.WiredHeadsetSpeakerOnly
                    || current == Windows.Phone.Media.Devices.AudioRoutingEndpoint.Bluetooth
                    || current == Windows.Phone.Media.Devices.AudioRoutingEndpoint.BluetoothWithNoiseAndEchoCancellation
                    || current == Windows.Phone.Media.Devices.AudioRoutingEndpoint.BluetoothPreferred;
            }
            catch
            {
                return false;
            }
        }

        private bool TrySetAudioEndpoint(bool speakerphone, string reason)
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Phone.Media.Devices.AudioRoutingManager"))
                {
                    return false;
                }

                var manager = Windows.Phone.Media.Devices.AudioRoutingManager.GetDefault();
                if (manager == null)
                {
                    return false;
                }

                if (HasExternalHeadset())
                {
                    TraceCallRoute(
                        "skip-set (headset) current=" + manager.GetAudioEndpoint() +
                        " available=" + manager.AvailableAudioEndpoints +
                        " reason=" + (reason ?? string.Empty));
                    return true;
                }

                var available = manager.AvailableAudioEndpoints;
                var endpoint = speakerphone
                    ? Windows.Phone.Media.Devices.AudioRoutingEndpoint.Speakerphone
                    : Windows.Phone.Media.Devices.AudioRoutingEndpoint.Earpiece;

                if (speakerphone &&
                    (available & Windows.Phone.Media.Devices.AvailableAudioRoutingEndpoints.Speakerphone) == 0)
                {
                    TraceCallRoute("speakerphone unavailable available=" + available + " reason=" + reason);
                    return false;
                }

                if (!speakerphone &&
                    (available & Windows.Phone.Media.Devices.AvailableAudioRoutingEndpoints.Earpiece) == 0)
                {
                    TraceCallRoute("earpiece unavailable available=" + available + " reason=" + reason);
                    return false;
                }

                var before = manager.GetAudioEndpoint();
                manager.SetAudioEndpoint(endpoint);
                TraceCallRoute(
                    "set " + endpoint +
                    " before=" + before +
                    " after=" + manager.GetAudioEndpoint() +
                    " available=" + available +
                    " reason=" + (reason ?? string.Empty));
                return true;
            }
            catch (Exception ex)
            {
                TraceCallRoute("set failed: " + ex.GetType().Name + " " + ex.Message + " reason=" + reason);
                return false;
            }
        }

        private void EnsureDisplayController()
        {
            if (_displayController != null || _proximitySensor == null)
            {
                return;
            }

            try
            {
                if (!ApiInformation.IsTypePresent(
                        "Windows.Devices.Sensors.ProximitySensorDisplayOnOffController"))
                {
                    return;
                }

                _displayController = _proximitySensor.CreateDisplayOnOffController();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[VoicePlaybackRouting] DisplayOnOff: " + ex.Message);
            }
        }

        private void ReleaseDisplayController()
        {
            if (_displayController == null)
            {
                return;
            }

            try
            {
                _displayController.Dispose();
            }
            catch
            {
            }

            _displayController = null;
        }
    }
}
