// =============================================================================
// MediaSrtcpReceiver
//
// Authenticates inbound peer SRTCP under E2E labels 0x03/0x04/0x05 so reception
// stats can carry LSR/DLSR into our compound SR+SDES. Without this the phone
// keeps transport type=3 / "reconectando" even when RTP already flows.
// Ports: meowcaller mediaSrtcpReceiver (MIT)
// =============================================================================
using System;
using Unison.Voip.Engine.Crypto;
using Unison.Voip.Engine.Rtp;

namespace Unison.Voip.Engine.Relay
{
    public sealed class MediaSrtcpReceiver
    {
        private readonly object _gate = new object();
        private E2eSrtpKeys _keys;

        public MediaSrtcpReceiver(byte[] callKey, string peerLid)
        {
            if (callKey == null)
            {
                throw new ArgumentNullException(nameof(callKey));
            }

            Rekey(callKey, peerLid);
        }

        /// <summary>meowcaller mediaSrtcpReceiver.rekey — peer LID (or call key) changed.</summary>
        public void Rekey(byte[] callKey, string peerLid)
        {
            if (callKey == null)
            {
                throw new ArgumentNullException(nameof(callKey));
            }

            string participant = SsrcDerivation.FormatE2ESrtpParticipantID(peerLid ?? string.Empty);
            E2eSrtpKeys keys = E2eSrtp.DeriveE2eSrtcpKeys(callKey, participant);
            lock (_gate)
            {
                _keys = keys;
            }
        }

        /// <summary>True when the packet authenticates; plain RTCP and SRTCP index out.</summary>
        public bool TryUnprotect(uint senderSsrc, byte[] packet, out byte[] plain, out uint index)
        {
            E2eSrtpKeys keys;
            lock (_gate)
            {
                keys = _keys;
            }

            return E2eSrtp.TryUnprotectSrtcp(keys, senderSsrc, packet, out plain, out index);
        }
    }
}
