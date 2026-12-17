// =============================================================================
// ICallVideoSink
//
// Peer H.264 Annex-B access units (meowcaller VideoSink.WriteVideo). Host owns
// decode/display (UWP: MediaStreamSource). Voip stays free of WinRT.
// =============================================================================
using System;

namespace Unison.Voip.Abstractions
{
    /// <summary>
    /// Consumes one decoded peer video access unit. Attach via
    /// <see cref="ICallIoFactory.CreateVideoSink"/> before the relay media loop.
    /// </summary>
    public interface ICallVideoSink : IDisposable
    {
        /// <summary>
        /// One Annex-B access unit (SPS/PPS/IDR or delta).
        /// <paramref name="rotationTurns"/> is the completing packet's CVO
        /// (0..3 clockwise quarter turns) when the RTP extension carried it.
        /// </summary>
        void WriteAccessUnit(byte[] annexB, int? rotationTurns = null);
    }
}
