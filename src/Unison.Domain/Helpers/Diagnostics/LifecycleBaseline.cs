using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Unison.Core.Helpers.Diagnostics
{
    /// <summary>
    /// Rolls the runtime journal up into the lifecycle baseline (startup, chat open, list refresh,
    /// UI holds, watchdog, mark-read) so a health dump answers "how slow" without reading raw lines.
    /// Counts and maxima cover the whole process; medians cover the last <see cref="Window"/> samples.
    /// </summary>
    public sealed class LifecycleBaseline
    {
        private const int Window = 64;
        private const int MaxPendingOpens = 16;

        private readonly object _gate = new object();
        private readonly Dictionary<string, DateTime> _openBegins = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Samples _openSql = new Samples();
        private readonly Samples _openSeed = new Samples();
        private readonly Samples _openRendered = new Samples();
        private readonly Samples _markRead = new Samples();
        private readonly Samples _refreshBuild = new Samples();
        private readonly Samples _refreshTotal = new Samples();
        private readonly Samples _stalls = new Samples();
        private readonly Samples _slowWork = new Samples();
        private readonly Dictionary<string, long> _phaseElapsed = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, int> _holdTimeouts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        private int _refreshIncomplete;
        private int _quietWaits;
        private long _quietWaitMs;
        private long _containers;
        private long _containersVisible;
        private long _gcMbMax;
        private bool _callActive;
        private int _duringCallHolds;
        private int _duringCallStalls;
        private int _duringCallSlowWork;

        /// <summary>
        /// Marks whether a call is live so subsequent hold / watchdog samples land in the
        /// during-call bucket. Fed from the attached call diagnostics snapshot (same Phase
        /// source as the health dump's Active call block).
        /// </summary>
        public void SetCallActive(bool active)
        {
            lock (_gate)
            {
                _callActive = active;
            }
        }

        public void Observe(string category, string eventName, string details, DateTime utcNow)
        {
            if (category == null || eventName == null)
            {
                return;
            }

            lock (_gate)
            {
                if (category == "chat-list-ui" || category == "chat-list-lifecycle")
                {
                    _gcMbMax = Math.Max(_gcMbMax, Number(details, "gcMb"));
                }

                switch (category)
                {
                    case "chat-list-ui":
                        if (eventName == "container-changing")
                        {
                            _containers = Math.Max(_containers, Number(details, "n"));
                            _containersVisible = Number(details, "visibleVm");
                        }
                        break;
                    case "chat-open":
                        ObserveChatOpen(eventName, details, utcNow);
                        break;
                    case "ui-hold":
                        if (eventName == "ui-hold-timeout")
                        {
                            string key = (Field(details, "kind") ?? "?") + "/" + (Field(details, "gate") ?? "?");
                            int count;
                            _holdTimeouts.TryGetValue(key, out count);
                            _holdTimeouts[key] = count + 1;
                            if (_callActive)
                            {
                                _duringCallHolds++;
                            }
                        }
                        break;
                    case "chat-list-lifecycle":
                        if (eventName == "refresh-visible-exit")
                        {
                            _refreshBuild.Add(Number(details, "buildMs"));
                            _refreshTotal.Add(Number(details, "totalMs"));
                            if (string.Equals(Field(details, "incomplete"), "True", StringComparison.OrdinalIgnoreCase))
                            {
                                _refreshIncomplete++;
                            }
                        }
                        break;
                    case "ui-watchdog":
                        if (eventName == "ui-stall")
                        {
                            _stalls.Add(Number(details, "waitedMs"));
                            if (_callActive)
                            {
                                _duringCallStalls++;
                            }
                        }
                        else if (eventName == "ui-slow-work")
                        {
                            _slowWork.Add(Number(details, "elapsedMs"));
                            if (_callActive)
                            {
                                _duringCallSlowWork++;
                            }
                        }
                        break;
                    case "startup-phase":
                        ObserveStartup(eventName, details);
                        break;
                }
            }
        }

        public IReadOnlyList<string> ToDisplayLines()
        {
            lock (_gate)
            {
                var lines = new List<string>();
                lines.Add("startup: " + (_phaseElapsed.Count == 0
                    ? "<none>"
                    : string.Join(" ", _phaseElapsed.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value))));
                lines.Add("quiet-wait: n=" + _quietWaits + " totalMs=" + _quietWaitMs);
                lines.Add(_openRendered.Count == 0
                    ? "chat-open: <none>"
                    : "chat-open: n=" + _openRendered.Count +
                      " sql " + _openSql.Describe() +
                      " seed " + _openSeed.Describe() +
                      " rendered " + _openRendered.Describe());
                lines.Add(_markRead.Count == 0
                    ? "mark-read receipts: <none>"
                    : "mark-read receipts: n=" + _markRead.Count + " " + _markRead.Describe());
                lines.Add(_refreshTotal.Count == 0
                    ? "refresh-visible: <none>"
                    : "refresh-visible: n=" + _refreshTotal.Count + " incomplete=" + _refreshIncomplete +
                      " build " + _refreshBuild.Describe() +
                      " total " + _refreshTotal.Describe());
                lines.Add("list: containers=" + _containers +
                          " visible=" + _containersVisible +
                          " gcMbMax=" + _gcMbMax);
                lines.Add("ui-watchdog: ui-stall n=" + _stalls.Count + " max=" + _stalls.Max +
                          " ui-slow-work n=" + _slowWork.Count + " max=" + _slowWork.Max);
                lines.Add("ui-hold timeouts: " + (_holdTimeouts.Count == 0
                    ? "<none>"
                    : string.Join(" ", _holdTimeouts.Select(p => p.Key + "=" + p.Value))));
                lines.Add("during-call: holds=" + _duringCallHolds +
                          " stalls=" + _duringCallStalls +
                          " slow=" + _duringCallSlowWork);
                return lines;
            }
        }

        private void ObserveChatOpen(string eventName, string details, DateTime utcNow)
        {
            string receiptMs = Field(details, "receiptMs");
            if (receiptMs != null)
            {
                _markRead.Add(Parse(receiptMs));
                return;
            }

            string chat = Field(details, "chat");
            if (chat == null)
            {
                return;
            }

            switch (eventName)
            {
                case "load-begin":
                    if (_openBegins.Count >= MaxPendingOpens && !_openBegins.ContainsKey(chat))
                    {
                        _openBegins.Clear();
                    }

                    _openBegins[chat] = utcNow;
                    break;
                case "load-sql":
                    if (_openBegins.ContainsKey(chat))
                    {
                        _openSql.Add(Number(details, "ms"));
                    }
                    break;
                case "load-seed":
                    if (_openBegins.ContainsKey(chat))
                    {
                        _openSeed.Add(Number(details, "ms"));
                    }
                    break;
                case "rendered":
                    DateTime begin;
                    if (_openBegins.TryGetValue(chat, out begin))
                    {
                        _openBegins.Remove(chat);
                        _openRendered.Add((long)Math.Max(0, (utcNow - begin).TotalMilliseconds));
                    }
                    break;
            }
        }

        private void ObserveStartup(string eventName, string details)
        {
            if (eventName == "quiet-wait")
            {
                _quietWaits++;
                _quietWaitMs += Number(details, "waitedMs");
                return;
            }

            const string EndSuffix = ":end";
            if (eventName.EndsWith(EndSuffix, StringComparison.Ordinal))
            {
                _phaseElapsed[eventName.Substring(0, eventName.Length - EndSuffix.Length)] = Number(details, "elapsedMs");
            }
        }

        private static long Number(string details, string key)
        {
            return Parse(Field(details, key));
        }

        private static long Parse(string value)
        {
            long parsed;
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }

        private static string Field(string details, string key)
        {
            if (string.IsNullOrEmpty(details))
            {
                return null;
            }

            string[] parts = details.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length > key.Length &&
                    part[key.Length] == '=' &&
                    part.StartsWith(key, StringComparison.Ordinal))
                {
                    return part.Substring(key.Length + 1).Trim();
                }
            }

            return null;
        }

        private sealed class Samples
        {
            private readonly Queue<long> _recent = new Queue<long>();

            public int Count { get; private set; }

            public long Max { get; private set; }

            public void Add(long value)
            {
                Count++;
                if (value > Max)
                {
                    Max = value;
                }

                _recent.Enqueue(value);
                while (_recent.Count > Window)
                {
                    _recent.Dequeue();
                }
            }

            public string Describe()
            {
                if (_recent.Count == 0)
                {
                    return "med=- max=-";
                }

                long[] sorted = _recent.OrderBy(v => v).ToArray();
                return "med=" + sorted[sorted.Length / 2] + " max=" + Max;
            }
        }
    }
}
