// =============================================================================
// RelayMediaOptions
//
// Optional media stages for RelayMediaLoop. With no encoder the loop only holds
// the allocation (allocate + ping + keepalive); with no decoder/sink inbound
// RTP is only unprotected (media-ready signal) and then dropped.
// =============================================================================
using System;
using Unison.Voip.Abstractions;
using Unison.Voip.Engine.Media;

namespace Unison.Voip.Engine.Relay
{
    public sealed class RelayMediaOptions
    {
        public TimeSpan KeepalivePeriod { get; set; } = RelayMediaLoop.DefaultKeepalive;

        /// <summary>meowcaller SRTCP SR+SDES ticker (default 1.5 s).</summary>
        public TimeSpan SrtcpPeriod { get; set; } = RelayMediaLoop.DefaultSrtcpPeriod;

        public TimeSpan FrameInterval { get; set; } = RelayMediaLoop.DefaultFrameInterval;

        public IAudioFrameEncoder Encoder { get; set; }

        /// <summary>
        /// Capture device. When set and <see cref="NextFrame"/> is null, each send tick
        /// pulls <see cref="ICallAudioSource.TryReadFrame"/> (null → silence).
        /// </summary>
        public ICallAudioSource Source { get; set; }

        /// <summary>
        /// Override for the next captured frame (tests / mute). Null → silence for this tick.
        /// Wins over <see cref="Source"/> when set.
        /// </summary>
        public Func<float[]> NextFrame { get; set; }

        public IAudioFrameDecoder Decoder { get; set; }

        public ICallAudioSink Sink { get; set; }

        /// <summary>Optional lifecycle notes (CallFacade → runtime journal).</summary>
        public Action<string> Log { get; set; }

        /// <summary>
        /// Fired once when inbound RTP unprotects and decodes — or only unprotects when there
        /// is no decoder/sink (meowcaller first_rtp_in → Active).
        /// </summary>
        public Action OnFirstDecodedAudio { get; set; }

        /// <summary>Packets received from the relay (allocate success, pong, RTP). Interlocked.</summary>
        public int RelayRxPackets;

        /// <summary>RTP packets that failed WARP/unprotect or payload check. Interlocked.</summary>
        public int UnprotectFailCount;

        /// <summary>Successfully decoded inbound audio frames. Interlocked.</summary>
        public int DecodedAudioFrames;

        /// <summary>Authenticated RTP the decoder threw on (packet skipped). Interlocked.</summary>
        public int DecodeFailCount;
    }
}
