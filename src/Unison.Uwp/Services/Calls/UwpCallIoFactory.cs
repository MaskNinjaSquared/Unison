// =============================================================================
// UwpCallIoFactory
//
// Real DatagramSocket UDP + AudioGraph mic/speaker for calls. Sink start/stop
// notifies VoicePlaybackRoutingService so Mobile viva-voz can SetAudioEndpoint
// once the Communications stream is live (same service voice notes use).
// W10M only honours SetAudioEndpoint while a VoipPhoneCall is Active — arm that
// via IVoipSystemCallHost.NotifyMediaActive before NotifyCallAudioActive.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Voip.Abstractions;

namespace Unison.Uwp.Services.Calls
{
    /// <summary>UWP I/O for calls: DatagramSocket UDP and AudioGraph Source/Sink.</summary>
    public sealed class UwpCallIoFactory : ICallIoFactory
    {
        private readonly IVoicePlaybackRoutingService _routing;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IVoipSystemCallHost _systemCalls;
        private readonly Func<ActiveCallSnapshot> _activeCall;
        private readonly UwpCallVideoRenderer _videoRenderer;

        public UwpCallIoFactory(
            IVoicePlaybackRoutingService routing,
            IRuntimeDiagnostics diagnostics,
            IVoipSystemCallHost systemCalls = null,
            Func<ActiveCallSnapshot> activeCall = null,
            UwpCallVideoRenderer videoRenderer = null)
        {
            _routing = routing;
            _diagnostics = diagnostics;
            _systemCalls = systemCalls;
            _activeCall = activeCall;
            _videoRenderer = videoRenderer;
        }

        public ICallAudioSource CreateAudioSource() => new UwpCallAudioSource(LogAudio);

        public ICallAudioSink CreateAudioSink() =>
            new RoutingAwareCallAudioSink(
                new UwpCallAudioSink(LogAudio),
                _routing,
                _systemCalls,
                _activeCall);

        public ICallVideoSink CreateVideoSink() =>
            _videoRenderer ?? (ICallVideoSink)new NullVideoSink();

        public ICallUdpTransport CreateUdpTransport() => new UwpDatagramCallUdpTransport();

        private sealed class NullVideoSink : ICallVideoSink
        {
            public void WriteAccessUnit(byte[] annexB, int? rotationTurns = null)
            {
            }

            public void Dispose()
            {
            }
        }

        private void LogAudio(string line) => _diagnostics?.Write("call", "audio-graph", line);

        /// <summary>
        /// Forwards sink I/O and tells routing when the Communications playback graph is up.
        /// </summary>
        private sealed class RoutingAwareCallAudioSink : ICallAudioSink
        {
            private readonly ICallAudioSink _inner;
            private readonly IVoicePlaybackRoutingService _routing;
            private readonly IVoipSystemCallHost _systemCalls;
            private readonly Func<ActiveCallSnapshot> _activeCall;
            private int _notifiedActive;

            public RoutingAwareCallAudioSink(
                ICallAudioSink inner,
                IVoicePlaybackRoutingService routing,
                IVoipSystemCallHost systemCalls,
                Func<ActiveCallSnapshot> activeCall)
            {
                _inner = inner;
                _routing = routing;
                _systemCalls = systemCalls;
                _activeCall = activeCall;
            }

            public async Task StartAsync(CancellationToken cancellationToken)
            {
                await _inner.StartAsync(cancellationToken).ConfigureAwait(false);
                if (Interlocked.Exchange(ref _notifiedActive, 1) == 0)
                {
                    // Active VoipPhoneCall first — then SetAudioEndpoint can stick on Mobile.
                    EnsureVoipCallActiveForRouting();
                    _routing?.NotifyCallAudioActive();
                }
            }

            public Task WriteAsync(float[] pcm, CancellationToken cancellationToken) =>
                _inner.WriteAsync(pcm, cancellationToken);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _notifiedActive, 0) == 1)
                {
                    _routing?.NotifyCallAudioEnded();
                }

                _inner.Dispose();
            }

            private void EnsureVoipCallActiveForRouting()
            {
                if (_systemCalls == null || !_systemCalls.IsAvailable || _activeCall == null)
                {
                    return;
                }

                ActiveCallSnapshot call;
                try
                {
                    call = _activeCall();
                }
                catch
                {
                    return;
                }

                if (call == null || string.IsNullOrWhiteSpace(call.CallId))
                {
                    return;
                }

                string contact = !string.IsNullOrWhiteSpace(call.PeerJid)
                    ? call.PeerJid
                    : call.CallId;
                try
                {
                    _systemCalls.NotifyMediaActive(call.CallId, contact, contact);
                }
                catch
                {
                    // Routing still attempts SetAudioEndpoint; diagnostics live on the host.
                }
            }
        }
    }
}
