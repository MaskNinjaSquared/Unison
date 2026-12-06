// =============================================================================
// RtcpReceptionStatsSet
//
// Independent RTCP reception state per inbound media SSRC. Once Retain has
// supplied an authoritative roster, packets from SSRCs outside it are ignored.
// Peer SRTCP often arrives before the first bridged RTP — stash SR timing and
// apply it on the first Observe for that SSRC so LSR/DLSR is not lost.
// Ports: meowcaller rtp/rtcp_reception_set.go (MIT)
// =============================================================================
using System.Collections.Generic;

namespace Unison.Voip.Engine.Rtp
{
    public sealed class RtcpReceptionStatsSet
    {
        private readonly object _gate = new object();
        private readonly Dictionary<uint, RtcpReceptionStats> _streams = new Dictionary<uint, RtcpReceptionStats>();
        private readonly Dictionary<uint, PendingSenderReport> _pendingSenderReports =
            new Dictionary<uint, PendingSenderReport>();
        private HashSet<uint> _allowedSsrcs;
        private bool _authoritative;

        /// <summary>Records one authenticated RTP packet in its SSRC-specific state.</summary>
        public void Observe(uint ssrc, ushort sequence, uint rtpTimestamp, ulong arrivalMs, uint clockRate)
        {
            RtcpReceptionStats stream;
            PendingSenderReport stashed = default(PendingSenderReport);
            bool hasPending = false;
            lock (_gate)
            {
                if (_authoritative && !_allowedSsrcs.Contains(ssrc))
                {
                    return;
                }
                if (!_streams.TryGetValue(ssrc, out stream))
                {
                    stream = new RtcpReceptionStats();
                    _streams[ssrc] = stream;
                }

                if (_pendingSenderReports.TryGetValue(ssrc, out stashed))
                {
                    _pendingSenderReports.Remove(ssrc);
                    hasPending = true;
                }
            }
            stream.Observe(ssrc, sequence, rtpTimestamp, arrivalMs, clockRate);
            if (hasPending)
            {
                stream.ObserveSenderReport(ssrc, stashed.NtpSeconds, stashed.NtpFraction, stashed.ArrivalMs);
            }
        }

        /// <summary>
        /// Records sender timing for an SSRC. Returns true when applied immediately;
        /// false when stashed until the first RTP Observe (or ignored under Retain).
        /// </summary>
        public bool ObserveSenderReport(uint senderSsrc, uint ntpSeconds, uint ntpFraction, ulong arrivalMs)
        {
            RtcpReceptionStats stream;
            lock (_gate)
            {
                if (_authoritative && (_allowedSsrcs == null || !_allowedSsrcs.Contains(senderSsrc)))
                {
                    return false;
                }

                if (!_streams.TryGetValue(senderSsrc, out stream))
                {
                    _pendingSenderReports[senderSsrc] = new PendingSenderReport(
                        ntpSeconds,
                        ntpFraction,
                        arrivalMs);
                    return false;
                }
            }
            stream.ObserveSenderReport(senderSsrc, ntpSeconds, ntpFraction, arrivalMs);
            return true;
        }

        /// <summary>Removes reception state for SSRCs absent from the authoritative active roster.</summary>
        public void Retain(IEnumerable<uint> ssrcs)
        {
            var active = ssrcs == null ? new HashSet<uint>() : new HashSet<uint>(ssrcs);
            lock (_gate)
            {
                _allowedSsrcs = active;
                _authoritative = true;
                var departed = new List<uint>();
                foreach (uint ssrc in _streams.Keys)
                {
                    if (!active.Contains(ssrc))
                    {
                        departed.Add(ssrc);
                    }
                }
                foreach (uint ssrc in departed)
                {
                    _streams.Remove(ssrc);
                }

                var pendingGone = new List<uint>();
                foreach (uint ssrc in _pendingSenderReports.Keys)
                {
                    if (!active.Contains(ssrc))
                    {
                        pendingGone.Add(ssrc);
                    }
                }
                foreach (uint ssrc in pendingGone)
                {
                    _pendingSenderReports.Remove(ssrc);
                }
            }
        }

        /// <summary>Snapshots every tracked stream in ascending SSRC order.</summary>
        public IReadOnlyList<RtcpReceptionReport> Reports(ulong nowMs)
        {
            var snapshot = new List<KeyValuePair<uint, RtcpReceptionStats>>();
            lock (_gate)
            {
                snapshot.AddRange(_streams);
            }
            snapshot.Sort((a, b) => a.Key.CompareTo(b.Key));

            var reports = new List<RtcpReceptionReport>(snapshot.Count);
            foreach (var entry in snapshot)
            {
                RtcpReceptionReport report = entry.Value.Report(nowMs);
                if (report != null)
                {
                    reports.Add(report);
                }
            }
            return reports;
        }

        private readonly struct PendingSenderReport
        {
            public PendingSenderReport(uint ntpSeconds, uint ntpFraction, ulong arrivalMs)
            {
                NtpSeconds = ntpSeconds;
                NtpFraction = ntpFraction;
                ArrivalMs = arrivalMs;
            }

            public uint NtpSeconds { get; }

            public uint NtpFraction { get; }

            public ulong ArrivalMs { get; }
        }
    }
}
