// =============================================================================
// PcmFrameRebuffer
//
// The decoder's output length follows the peer's frames (20 ms SID, 60 ms,
// 0x92 multi-frame containers); ICallAudioSink takes fixed 960-sample frames.
// Carries the remainder between packets.
// =============================================================================
using System;
using System.Collections.Generic;

namespace Unison.Voip.Engine.Media
{
    public sealed class PcmFrameRebuffer
    {
        private static readonly IReadOnlyList<float[]> NoFrames = new float[0][];

        private readonly int _frameSamples;
        private float[] _pending;
        private int _pendingCount;

        public PcmFrameRebuffer(int frameSamples)
        {
            if (frameSamples < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(frameSamples));
            }

            _frameSamples = frameSamples;
        }

        /// <summary>Adds decoded PCM; returns every frame completed by it, in order.</summary>
        public IReadOnlyList<float[]> Push(float[] pcm)
        {
            if (pcm == null || pcm.Length == 0)
            {
                return NoFrames;
            }

            if (_pendingCount == 0 && pcm.Length == _frameSamples)
            {
                return new[] { pcm };
            }

            var frames = new List<float[]>();
            int offset = 0;
            while (offset < pcm.Length)
            {
                if (_pending == null)
                {
                    _pending = new float[_frameSamples];
                }

                int take = Math.Min(_frameSamples - _pendingCount, pcm.Length - offset);
                Array.Copy(pcm, offset, _pending, _pendingCount, take);
                _pendingCount += take;
                offset += take;
                if (_pendingCount == _frameSamples)
                {
                    frames.Add(_pending);
                    _pending = null;
                    _pendingCount = 0;
                }
            }

            return frames;
        }
    }
}
