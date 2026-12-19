// =============================================================================
// CallEngine
//
// meowcaller engine/Call media lifecycle (netstandard2.0). Signaling stays on
// ICallSignalingChannel; this owns phase + hooks until MLow/IO are wired.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Engine.Media;
using Unison.Voip.Engine.Relay;

namespace Unison.Voip.Engine
{
    public enum CallEnginePhase
    {
        Idle = 0,
        Ringing = 1,
        Connecting = 2,
        Active = 3,
        Ended = 4
    }

    /// <summary>
    /// Portable media coordinator for one call. <see cref="IsMediaReady"/> flips on the
    /// first successfully decoded inbound RTP (meowcaller first_rtp_in → Active/ready).
    /// </summary>
    public sealed class CallEngine
    {
        private readonly object _gate = new object();
        private int _userStop;
        private bool _mediaReady;
        private Action _mediaLost;
        private string _relayHint;
        private CancellationTokenSource _mediaCts;
        private Task _mediaTask;
        private IRelayMediaPipe _mediaPipe;
        private RelayMediaOptions _mediaOptions;
        private MediaPipeline _mediaPipeline;
        private VideoSender _videoSender;

        public CallEngine(string callId, bool inbound)
        {
            if (string.IsNullOrWhiteSpace(callId))
            {
                throw new ArgumentException("call id is required", nameof(callId));
            }

            CallId = callId.Trim();
            IsInbound = inbound;
            Phase = inbound ? CallEnginePhase.Ringing : CallEnginePhase.Connecting;
        }

        public string CallId { get; }

        public bool IsInbound { get; }

        public CallEnginePhase Phase { get; private set; }

        /// <summary>
        /// Fired when the relay media loop stops on its own (not via <see cref="Hangup"/>).
        /// The host should terminate the call so the peer does not sit on reconnecting.
        /// </summary>
        public Action MediaLost
        {
            get
            {
                lock (_gate)
                {
                    return _mediaLost;
                }
            }

            set
            {
                lock (_gate)
                {
                    _mediaLost = value;
                }
            }
        }

        public string RelayHint
        {
            get
            {
                lock (_gate)
                {
                    return _relayHint;
                }
            }
        }

        /// <summary>True after the first inbound RTP frame unprotects and decodes.</summary>
        public bool IsMediaReady
        {
            get
            {
                lock (_gate)
                {
                    return _mediaReady;
                }
            }
        }

        /// <summary>True while a relay media loop task is running.</summary>
        public bool IsMediaLoopRunning
        {
            get
            {
                lock (_gate)
                {
                    return _mediaTask != null;
                }
            }
        }

        /// <summary>Inbound RTP that failed WARP/unprotect (from the live media options).</summary>
        public int UnprotectFailCount
        {
            get
            {
                lock (_gate)
                {
                    return _mediaOptions != null ? _mediaOptions.UnprotectFailCount : 0;
                }
            }
        }

        /// <summary>Successfully decoded inbound audio frames.</summary>
        public int DecodedAudioFrames
        {
            get
            {
                lock (_gate)
                {
                    return _mediaOptions != null ? _mediaOptions.DecodedAudioFrames : 0;
                }
            }
        }

        /// <summary>Outbound RTP packets sent on the live media pipeline.</summary>
        public long PacketsSent
        {
            get
            {
                lock (_gate)
                {
                    return _mediaPipeline != null ? _mediaPipeline.PacketsSent : 0;
                }
            }
        }

        public void OnOfferMediaHints()
        {
            lock (_gate)
            {
                EnsureNotEnded();
                if (Phase == CallEnginePhase.Idle)
                {
                    Phase = CallEnginePhase.Ringing;
                }
            }
        }

        /// <summary>Local or peer accept: phase moves to Connecting. The accept stanza is the façade's.</summary>
        public void MarkConnecting()
        {
            lock (_gate)
            {
                EnsureNotEnded();
                Phase = CallEnginePhase.Connecting;
            }
        }

        public void OnRelayHint(string hint)
        {
            lock (_gate)
            {
                EnsureNotEnded();
                if (!string.IsNullOrWhiteSpace(hint))
                {
                    _relayHint = hint.Trim();
                }
            }
        }

        public void MarkActive()
        {
            lock (_gate)
            {
                EnsureNotEnded();
                Phase = CallEnginePhase.Active;
            }
        }

        public void Hangup()
        {
            // Before the media task can complete, so its continuation does not look like media loss.
            Interlocked.Exchange(ref _userStop, 1);
            StopRelayMedia();
            lock (_gate)
            {
                Phase = CallEnginePhase.Ended;
            }
        }

        /// <summary>
        /// Starts the relay media loop over an already-open DataChannel. Without an
        /// encoder in <paramref name="options"/> it only holds the allocation.
        /// Returns false when a loop is already running (caller must dispose
        /// <paramref name="pipe"/>); throws when the engine has ended.
        /// </summary>
        public bool StartRelayMedia(
            IRelayMediaPipe pipe,
            RelayMediaConfig config,
            RelayMediaOptions options = null)
        {
            if (pipe == null)
            {
                throw new ArgumentNullException(nameof(pipe));
            }

            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            lock (_gate)
            {
                EnsureNotEnded();
                if (_mediaTask != null)
                {
                    return false;
                }

                _mediaPipe = pipe;
                _mediaReady = false;
                RelayMediaOptions effective = options ?? new RelayMediaOptions();
                Action priorReady = effective.OnFirstDecodedAudio;
                effective.OnFirstDecodedAudio = () =>
                {
                    MarkMediaReady();
                    if (priorReady != null)
                    {
                        priorReady();
                    }
                };
                _mediaOptions = effective;
                _mediaPipeline = RelayMediaLoop.CreateMediaPipeline(config);
                if (effective.VideoSender == null)
                {
                    effective.VideoSender = RelayMediaLoop.CreateVideoSender(
                        config,
                        effective.Log);
                }

                _videoSender = effective.VideoSender;
                _mediaCts = new CancellationTokenSource();
                CancellationToken ct = _mediaCts.Token;
                MediaPipeline media = _mediaPipeline;
                Task task = Task.Run(
                    () => RelayMediaLoop.RunAsync(pipe, config, effective, ct, media));
                _mediaTask = task;
                task.ContinueWith(
                    _ => NotifyMediaLost(),
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default);
                return true;
            }
        }

        /// <summary>meowcaller first decoded RTP — media is actually flowing.</summary>
        public void MarkMediaReady()
        {
            lock (_gate)
            {
                if (Phase == CallEnginePhase.Ended)
                {
                    return;
                }

                _mediaReady = true;
                if (Phase == CallEnginePhase.Connecting || Phase == CallEnginePhase.Idle)
                {
                    Phase = CallEnginePhase.Active;
                }
            }
        }

        /// <summary>Enable/gate outbound H.264 (meowcaller videoSender.enable).</summary>
        public void SetLocalVideoSendEnabled(bool enabled)
        {
            VideoSender sender;
            lock (_gate)
            {
                sender = _videoSender;
            }

            sender?.SetEnabled(enabled);
        }

        /// <summary>
        /// Push one Annex-B access unit to the peer (meowcaller Call.SendVideo).
        /// No-op when the media loop is down or local video send is disabled.
        /// </summary>
        public bool TrySendVideo(byte[] accessUnit, TimeSpan duration)
        {
            VideoSender sender;
            lock (_gate)
            {
                sender = _videoSender;
            }

            return sender != null && sender.TrySend(accessUnit, duration);
        }

        /// <summary>meowcaller RekeyRecv while the media loop is live; no-op before start.</summary>
        public bool TryRekeyRecv(string peerLid)
        {
            if (string.IsNullOrWhiteSpace(peerLid))
            {
                return false;
            }

            MediaPipeline media;
            lock (_gate)
            {
                media = _mediaPipeline;
            }

            if (media == null)
            {
                return false;
            }

            return media.RekeyRecv(peerLid.Trim());
        }

        public void StopRelayMedia()
        {
            CancellationTokenSource cts;
            Task task;
            IRelayMediaPipe pipe;
            RelayMediaOptions options;
            lock (_gate)
            {
                cts = _mediaCts;
                task = _mediaTask;
                pipe = _mediaPipe;
                options = _mediaOptions;
                _mediaCts = null;
                _mediaTask = null;
                _mediaPipe = null;
                _mediaOptions = null;
                _mediaPipeline = null;
                _videoSender = null;
                _mediaReady = false;
            }

            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                }

                cts.Dispose();
            }

            if (pipe != null)
            {
                try
                {
                    pipe.Dispose();
                }
                catch
                {
                }
            }

            if (task != null)
            {
                try
                {
                    task.GetAwaiter().GetResult();
                }
                catch
                {
                }
            }

            DisposeAudio(options);
        }

        private static void DisposeAudio(RelayMediaOptions options)
        {
            if (options == null)
            {
                return;
            }

            try
            {
                if (options.Source != null)
                {
                    options.Source.Dispose();
                }
            }
            catch
            {
            }

            try
            {
                if (options.Sink != null)
                {
                    options.Sink.Dispose();
                }
            }
            catch
            {
            }

            // VideoSink is host-owned (often a shared renderer); do not Dispose here.
        }

        private void NotifyMediaLost()
        {
            if (Volatile.Read(ref _userStop) != 0)
            {
                return;
            }

            Action lost;
            lock (_gate)
            {
                if (Phase == CallEnginePhase.Ended)
                {
                    return;
                }

                lost = _mediaLost;
            }

            if (lost == null)
            {
                return;
            }

            try
            {
                lost();
            }
            catch
            {
            }
        }

        private void EnsureNotEnded()
        {
            if (Phase == CallEnginePhase.Ended)
            {
                throw new InvalidOperationException("Call engine already ended.");
            }
        }
    }
}
