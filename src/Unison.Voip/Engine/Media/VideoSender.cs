// =============================================================================
// VideoSender
//
// Packetizes Annex-B H.264 into PT-97 RTP, E2E-SRTP protects on the video SSRC
// pipeline, and sends to the relay (meowcaller videoSender).
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Engine.Relay;
using Unison.Voip.Engine.Rtp;

namespace Unison.Voip.Engine.Media
{
    public sealed class VideoSender
    {
        public const uint DefaultRtpStepSamples = 90000 / 30;

        private readonly object _gate = new object();
        private readonly MediaPipeline _pipe;
        private readonly VideoRtpStream _stream;
        private readonly Action<string> _log;
        private IRelayMediaPipe _channel;
        private bool _active;
        private bool _keyframeRequired = true;
        private bool _loggedFirst;
        private long _frames;

        public VideoSender(MediaPipeline pipe, uint ssrc, Action<string> log = null)
        {
            _pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
            _stream = new VideoRtpStream(ssrc, DefaultRtpStepSamples);
            _log = log;
        }

        public uint Ssrc => _pipe.Ssrc;

        public void BindChannel(IRelayMediaPipe channel)
        {
            lock (_gate)
            {
                _channel = channel;
            }
        }

        public void SetEnabled(bool enabled)
        {
            lock (_gate)
            {
                _active = enabled;
                if (enabled)
                {
                    _keyframeRequired = true;
                }
            }
        }

        public void RequestKeyframe()
        {
            lock (_gate)
            {
                _keyframeRequired = true;
            }
        }

        /// <summary>
        /// Packetize + protect + send one access unit. Returns false when gated,
        /// disabled, or the channel is gone.
        /// </summary>
        public bool TrySend(byte[] accessUnit, TimeSpan duration)
        {
            IRelayMediaPipe channel;
            List<byte[]> packets;
            lock (_gate)
            {
                if (!_active || _channel == null || accessUnit == null || accessUnit.Length == 0)
                {
                    return false;
                }

                packets = ProtectAccessUnitLocked(accessUnit, duration);
                channel = _channel;
            }

            if (packets == null || packets.Count == 0 || channel == null)
            {
                return false;
            }

            for (int i = 0; i < packets.Count; i++)
            {
                try
                {
                    channel.SendAsync(packets[i], CancellationToken.None).GetAwaiter().GetResult();
                }
                catch
                {
                    return false;
                }
            }

            long frame = Interlocked.Increment(ref _frames);
            if (!_loggedFirst)
            {
                _loggedFirst = true;
                Note("first video RTP sent packets=" + packets.Count);
            }
            else if (frame <= 10 || (frame % 30) == 0)
            {
                Note("video frame n=" + frame + " packets=" + packets.Count);
            }

            return true;
        }

        public Task<bool> SendAsync(byte[] accessUnit, TimeSpan duration, CancellationToken cancellationToken)
        {
            return Task.Run(() => TrySend(accessUnit, duration), cancellationToken);
        }

        private List<byte[]> ProtectAccessUnitLocked(byte[] accessUnit, TimeSpan duration)
        {
            bool idr = H264Codec.AccessUnitHasIdr(accessUnit);
            if (_keyframeRequired && !idr)
            {
                return null;
            }

            byte[] packed = PackAccessUnitForRtp(accessUnit);
            if (packed == null || packed.Length == 0)
            {
                return null;
            }

            List<byte[]> payloads = H264Codec.PackageNalu(packed);
            _stream.SetTimestampStride(VideoRtpDurationSamples(duration));
            byte mediaFrameInfo = idr
                ? RtpPacket.VideoMediaFrameInfoIDR
                : RtpPacket.VideoMediaFrameInfoDelta;
            var packets = new List<byte[]>(payloads.Count);
            for (int i = 0; i < payloads.Count; i++)
            {
                RtpHeader header = _stream.NextPacket(i == payloads.Count - 1, mediaFrameInfo);
                packets.Add(_pipe.ProtectRtp(header, payloads[i]));
            }

            if (packets.Count > 0 && idr)
            {
                _keyframeRequired = false;
            }

            return packets;
        }

        /// <summary>
        /// meowcaller: drop AUD (type 9), join NALs with 4-byte start codes between them,
        /// then treat the blob as one NAL for FU-A.
        /// </summary>
        internal static byte[] PackAccessUnitForRtp(byte[] accessUnit)
        {
            List<byte[]> nalus = H264Codec.SplitAnnexB(accessUnit);
            if (nalus.Count == 0)
            {
                return null;
            }

            int total = 0;
            var kept = new List<byte[]>(nalus.Count);
            for (int i = 0; i < nalus.Count; i++)
            {
                byte[] n = nalus[i];
                if (n == null || n.Length == 0 || (n[0] & 0x1f) == 9)
                {
                    continue;
                }

                if (kept.Count > 0)
                {
                    total += 4;
                }

                total += n.Length;
                kept.Add(n);
            }

            if (kept.Count == 0)
            {
                return null;
            }

            var packed = new byte[total];
            int offset = 0;
            for (int i = 0; i < kept.Count; i++)
            {
                if (i > 0)
                {
                    packed[offset++] = 0;
                    packed[offset++] = 0;
                    packed[offset++] = 0;
                    packed[offset++] = 1;
                }

                Buffer.BlockCopy(kept[i], 0, packed, offset, kept[i].Length);
                offset += kept[i].Length;
            }

            return packed;
        }

        internal static uint VideoRtpDurationSamples(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
            {
                return DefaultRtpStepSamples;
            }

            // meowcaller: (ns*90000 + 0.5s) / 1s; TimeSpan ticks are 100 ns.
            long samples = (duration.Ticks * 9 + 500) / 1000;
            if (samples <= 0 || samples > uint.MaxValue)
            {
                return DefaultRtpStepSamples;
            }

            return (uint)samples;
        }

        private void Note(string detail)
        {
            if (_log == null || string.IsNullOrEmpty(detail))
            {
                return;
            }

            try
            {
                _log(detail);
            }
            catch
            {
            }
        }
    }
}
