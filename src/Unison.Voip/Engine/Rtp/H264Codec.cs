// =============================================================================
// H264Codec
//
// RFC 6184 H.264 RTP packetization / depacketization for WhatsApp video.
// Ports: meowcaller rtp/h264.go (MIT; WaCalls origin).
// =============================================================================
using System;
using System.Collections.Generic;

namespace Unison.Voip.Engine.Rtp
{
    public static class H264Codec
    {
        public const byte StapAType = 24;
        public const byte FuaType = 28;
        public const int MtuPayloadMax = 800;
        public const int MaxFuReassemblyBytes = 4 << 20;
        public const int MaxAccessUnitBytes = 8 << 20;

        public static bool AccessUnitHasIdr(byte[] accessUnit)
        {
            if (accessUnit == null || accessUnit.Length == 0)
            {
                return false;
            }

            foreach (byte[] nalu in SplitAnnexB(accessUnit))
            {
                if (nalu != null && nalu.Length > 0 && (nalu[0] & 0x1f) == 5)
                {
                    return true;
                }
            }

            return false;
        }

        public static List<byte[]> PackageNalu(byte[] nalu)
        {
            var outPackets = new List<byte[]>();
            if (nalu == null || nalu.Length == 0)
            {
                return outPackets;
            }

            if (nalu.Length <= MtuPayloadMax)
            {
                var single = new byte[nalu.Length];
                Buffer.BlockCopy(nalu, 0, single, 0, nalu.Length);
                outPackets.Add(single);
                return outPackets;
            }

            byte naluHeader = nalu[0];
            byte fbitAndNri = (byte)(naluHeader & 0xE0);
            byte originalType = (byte)(naluHeader & 0x1F);
            byte fuIndicator = (byte)(fbitAndNri | FuaType);
            int fragSize = MtuPayloadMax - 2;
            int offset = 1;
            while (offset < nalu.Length)
            {
                int end = offset + fragSize;
                if (end > nalu.Length)
                {
                    end = nalu.Length;
                }

                int chunkLen = end - offset;
                var pkt = new byte[2 + chunkLen];
                pkt[0] = fuIndicator;
                byte fuHeader = originalType;
                if (offset == 1)
                {
                    fuHeader |= 0x80;
                }

                if (end == nalu.Length)
                {
                    fuHeader |= 0x40;
                }

                pkt[1] = fuHeader;
                Buffer.BlockCopy(nalu, offset, pkt, 2, chunkLen);
                outPackets.Add(pkt);
                offset = end;
            }

            return outPackets;
        }

        public static byte[] PackageStapA(IReadOnlyList<byte[]> nalus)
        {
            if (nalus == null || nalus.Count < 2)
            {
                return null;
            }

            int total = 1;
            byte maxNri = 0;
            for (int i = 0; i < nalus.Count; i++)
            {
                byte[] n = nalus[i];
                if (n == null || n.Length == 0 || n.Length > 0xFFFF)
                {
                    return null;
                }

                total += 2 + n.Length;
                if (total > MtuPayloadMax)
                {
                    return null;
                }

                byte nri = (byte)(n[0] & 0x60);
                if (nri > maxNri)
                {
                    maxNri = nri;
                }
            }

            var output = new byte[total];
            output[0] = (byte)(maxNri | StapAType);
            int offset = 1;
            for (int i = 0; i < nalus.Count; i++)
            {
                byte[] n = nalus[i];
                output[offset] = (byte)(n.Length >> 8);
                output[offset + 1] = (byte)n.Length;
                offset += 2;
                Buffer.BlockCopy(n, 0, output, offset, n.Length);
                offset += n.Length;
            }

            return output;
        }

        public static List<byte[]> SplitAnnexB(byte[] data)
        {
            var nalus = new List<byte[]>();
            if (data == null || data.Length == 0)
            {
                return nalus;
            }

            int start = -1;
            int i = 0;
            while (i < data.Length)
            {
                int sc = AnnexBStartCodeLen(data, i);
                if (sc > 0)
                {
                    if (start >= 0)
                    {
                        int end = i;
                        while (end > start && data[end - 1] == 0)
                        {
                            end--;
                        }

                        if (end > start)
                        {
                            var nalu = new byte[end - start];
                            Buffer.BlockCopy(data, start, nalu, 0, nalu.Length);
                            nalus.Add(nalu);
                        }
                    }

                    i += sc;
                    start = i;
                    continue;
                }

                i++;
            }

            if (start >= 0 && start < data.Length)
            {
                var last = new byte[data.Length - start];
                Buffer.BlockCopy(data, start, last, 0, last.Length);
                nalus.Add(last);
            }

            return nalus;
        }

        public static int AnnexBStartCodeLen(byte[] data, int offset)
        {
            if (data == null)
            {
                return 0;
            }

            if (offset + 3 < data.Length &&
                data[offset] == 0 && data[offset + 1] == 0 &&
                data[offset + 2] == 0 && data[offset + 3] == 1)
            {
                return 4;
            }

            if (offset + 2 < data.Length &&
                data[offset] == 0 && data[offset + 1] == 0 && data[offset + 2] == 1)
            {
                return 3;
            }

            return 0;
        }

        /// <summary>Prepend a 4-byte Annex-B start code to each NAL and concatenate.</summary>
        public static byte[] ToAnnexBAccessUnit(IReadOnlyList<byte[]> nalus)
        {
            if (nalus == null || nalus.Count == 0)
            {
                return Array.Empty<byte>();
            }

            int total = 0;
            for (int i = 0; i < nalus.Count; i++)
            {
                if (nalus[i] != null)
                {
                    total += 4 + nalus[i].Length;
                }
            }

            var output = new byte[total];
            int offset = 0;
            for (int i = 0; i < nalus.Count; i++)
            {
                byte[] n = nalus[i];
                if (n == null || n.Length == 0)
                {
                    continue;
                }

                output[offset] = 0;
                output[offset + 1] = 0;
                output[offset + 2] = 0;
                output[offset + 3] = 1;
                offset += 4;
                Buffer.BlockCopy(n, 0, output, offset, n.Length);
                offset += n.Length;
            }

            if (offset == total)
            {
                return output;
            }

            var trimmed = new byte[offset];
            Buffer.BlockCopy(output, 0, trimmed, 0, offset);
            return trimmed;
        }
    }

    /// <summary>Reassembles NAL units from RFC 6184 RTP payloads.</summary>
    public sealed class H264Depacketizer
    {
        private byte[] _fuBuf = Array.Empty<byte>();
        private bool _fuActive;
        public bool Overflow { get; private set; }

        public void Reset()
        {
            _fuActive = false;
            _fuBuf = Array.Empty<byte>();
            Overflow = false;
        }

        public List<byte[]> Depacketize(byte[] payload)
        {
            var result = new List<byte[]>();
            if (payload == null || payload.Length < 1)
            {
                return result;
            }

            byte naluType = (byte)(payload[0] & 0x1F);
            byte fbitAndNri = (byte)(payload[0] & 0xE0);

            if (naluType >= 1 && naluType <= 23)
            {
                _fuActive = false;
                var single = new byte[payload.Length];
                Buffer.BlockCopy(payload, 0, single, 0, payload.Length);
                result.Add(single);
                return result;
            }

            if (naluType == H264Codec.StapAType)
            {
                _fuActive = false;
                int bodyOffset = 1;
                while (payload.Length - bodyOffset >= 2)
                {
                    int size = (payload[bodyOffset] << 8) | payload[bodyOffset + 1];
                    bodyOffset += 2;
                    if (size <= 0 || size > payload.Length - bodyOffset)
                    {
                        return result;
                    }

                    var nalu = new byte[size];
                    Buffer.BlockCopy(payload, bodyOffset, nalu, 0, size);
                    result.Add(nalu);
                    bodyOffset += size;
                }

                return result;
            }

            if (naluType == H264Codec.FuaType)
            {
                if (payload.Length < 2)
                {
                    _fuActive = false;
                    return result;
                }

                byte fuHeader = payload[1];
                bool startBit = (fuHeader & 0x80) != 0;
                bool endBit = (fuHeader & 0x40) != 0;
                byte origType = (byte)(fuHeader & 0x1F);
                int bodyLen = payload.Length - 2;

                if (startBit)
                {
                    if (1 + bodyLen > H264Codec.MaxFuReassemblyBytes)
                    {
                        _fuActive = false;
                        _fuBuf = Array.Empty<byte>();
                        Overflow = true;
                        return result;
                    }

                    _fuActive = true;
                    _fuBuf = new byte[1 + bodyLen];
                    _fuBuf[0] = (byte)(fbitAndNri | origType);
                    Buffer.BlockCopy(payload, 2, _fuBuf, 1, bodyLen);
                }
                else if (_fuActive)
                {
                    if (_fuBuf.Length + bodyLen > H264Codec.MaxFuReassemblyBytes)
                    {
                        _fuActive = false;
                        _fuBuf = Array.Empty<byte>();
                        Overflow = true;
                        return result;
                    }

                    var grown = new byte[_fuBuf.Length + bodyLen];
                    Buffer.BlockCopy(_fuBuf, 0, grown, 0, _fuBuf.Length);
                    Buffer.BlockCopy(payload, 2, grown, _fuBuf.Length, bodyLen);
                    _fuBuf = grown;
                }
                else
                {
                    return result;
                }

                if (endBit && _fuActive)
                {
                    _fuActive = false;
                    result.Add(_fuBuf);
                    _fuBuf = Array.Empty<byte>();
                }

                return result;
            }

            _fuActive = false;
            return result;
        }
    }

    /// <summary>
    /// Rebuilds Annex-B access units from ordered RTP payloads; after a gap,
    /// waits for an IDR before emitting again (meowcaller H264AccessUnitAssembler).
    /// </summary>
    public sealed class H264AccessUnitAssembler
    {
        private readonly H264Depacketizer _depacketizer = new H264Depacketizer();
        private readonly List<byte> _accessUnit = new List<byte>();
        private ushort _expectedSeq;
        private bool _hasSequence;
        private bool _keyframeNeeded;

        public void Reset()
        {
            _depacketizer.Reset();
            _accessUnit.Clear();
            _hasSequence = false;
            _keyframeNeeded = false;
        }

        /// <returns>
        /// accessUnit (or null), complete (marker closed a frame), recoveryNeeded (gap/overflow).
        /// </returns>
        public Tuple<byte[], bool, bool> Push(ushort sequence, bool marker, byte[] payload)
        {
            bool recoveryNeeded = false;
            if (_hasSequence && sequence != _expectedSeq)
            {
                recoveryNeeded = !_keyframeNeeded;
                _depacketizer.Reset();
                _accessUnit.Clear();
                _keyframeNeeded = true;
            }

            _hasSequence = true;
            _expectedSeq = (ushort)(sequence + 1);

            foreach (byte[] nalu in _depacketizer.Depacketize(payload))
            {
                if (_accessUnit.Count + 4 + nalu.Length > H264Codec.MaxAccessUnitBytes)
                {
                    recoveryNeeded = recoveryNeeded || !_keyframeNeeded;
                    _depacketizer.Reset();
                    _accessUnit.Clear();
                    _keyframeNeeded = true;
                    break;
                }

                _accessUnit.Add(0x00);
                _accessUnit.Add(0x00);
                _accessUnit.Add(0x00);
                _accessUnit.Add(0x01);
                _accessUnit.AddRange(nalu);
            }

            if (_depacketizer.Overflow)
            {
                recoveryNeeded = recoveryNeeded || !_keyframeNeeded;
                _depacketizer.Reset();
                _accessUnit.Clear();
                _keyframeNeeded = true;
            }

            if (!marker)
            {
                return Tuple.Create<byte[], bool, bool>(null, false, recoveryNeeded);
            }

            byte[] accessUnit = _accessUnit.Count == 0 ? null : _accessUnit.ToArray();
            _accessUnit.Clear();
            _depacketizer.Reset();
            if (accessUnit == null || accessUnit.Length == 0)
            {
                return Tuple.Create<byte[], bool, bool>(null, false, recoveryNeeded);
            }

            if (_keyframeNeeded)
            {
                if (!H264Codec.AccessUnitHasIdr(accessUnit))
                {
                    return Tuple.Create<byte[], bool, bool>(null, false, recoveryNeeded);
                }

                _keyframeNeeded = false;
            }

            return Tuple.Create(accessUnit, true, recoveryNeeded);
        }
    }
}
