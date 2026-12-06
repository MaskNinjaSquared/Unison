// =============================================================================
// MediaSrtcpSender
//
// Periodic compound SR+SDES under E2E-SRTCP (RFC 3711 labels 0x03/0x04/0x05).
// meowcaller engine_media.go: WhatsApp associates RTP with an SRTCP session;
// without these the peer stays in a transport renegotiation loop even when RTP
// already flows. 1:1 uses senderReport → BuildSenderReportWithSdesAndReception.
// Ports: meowcaller mediaSrtcpSender / sendMediaSrtcpReceptionReports (MIT)
// =============================================================================
using System;
using System.Security.Cryptography;
using Unison.Voip.Engine.Crypto;
using Unison.Voip.Engine.Rtp;

namespace Unison.Voip.Engine.Relay
{
    public sealed class MediaSrtcpSender
    {
        private readonly object _gate = new object();
        private readonly E2eSrtpKeys _keys;
        private readonly uint _ssrc;
        private readonly byte[] _cname;
        private readonly bool _profileExtension;
        private uint _index = 1;

        public MediaSrtcpSender(byte[] callKey, string selfLid, uint ssrc, bool profileExtension = false)
        {
            if (callKey == null)
            {
                throw new ArgumentNullException(nameof(callKey));
            }

            string participant = SsrcDerivation.FormatE2ESrtpParticipantID(selfLid ?? string.Empty);
            _keys = E2eSrtp.DeriveE2eSrtcpKeys(callKey, participant);
            _ssrc = ssrc;
            _profileExtension = profileExtension;

            var entropy = new byte[12];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(entropy);
            }

            _cname = RtcpPacket.BuildWhatsappRtcpCname(entropy);
        }

        /// <summary>
        /// meowcaller <c>mediaSrtcpSender.senderReport</c>: compound SR(+optional RR)+SDES.
        /// Index advances on success.
        /// </summary>
        public byte[] ProtectSenderReport(RtcpSenderStats stats, ulong nowMs, RtcpReceptionReport report = null)
        {
            lock (_gate)
            {
                byte[] plain = RtcpPacket.BuildSenderReportWithSdesAndReception(
                    _ssrc,
                    stats ?? new RtcpSenderStats(),
                    nowMs,
                    _cname,
                    report,
                    _profileExtension);
                return ProtectPlain(plain);
            }
        }

        /// <summary>WACRG REL-04 builders (rtp.BuildCompact*); not sent by meowcaller media loop.</summary>
        public byte[] ProtectCompact208(uint remoteSsrc)
        {
            lock (_gate)
            {
                return ProtectPlain(RtcpPacket.BuildCompactRtcp208(_ssrc, remoteSsrc));
            }
        }

        /// <summary>WACRG REL-04 builders (rtp.BuildCompact*); not sent by meowcaller media loop.</summary>
        public byte[] ProtectCompact209()
        {
            lock (_gate)
            {
                return ProtectPlain(RtcpPacket.BuildCompactRtcp209(_ssrc));
            }
        }

        private byte[] ProtectPlain(byte[] plain)
        {
            byte[] packet = E2eSrtp.ProtectSrtcp(_keys, _ssrc, _index, plain);
            unchecked
            {
                _index++;
            }

            return packet;
        }
    }
}
