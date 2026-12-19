// =============================================================================
// WhatsAppInlineMarkup
//
// Strips WhatsApp inline markers (*bold*, _italic_, ~strike~, ```mono```) and
// returns display text plus style spans for rich bubbles. Link detection stays
// with MessageLinkParser at render time; URLs found here are only protected so
// markers inside them are not treated as formatting.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Unison.Core.Helpers
{
    [Flags]
    public enum WhatsAppInlineMarkupFlags
    {
        None = 0,
        Bold = 1,
        Italic = 2,
        Strike = 4,
        Mono = 8,
        /// <summary>A marker character itself (* _ ~ ```) — composer fades these.</summary>
        Marker = 16
    }

    public sealed class WhatsAppInlineMarkupSpan
    {
        public WhatsAppInlineMarkupSpan(int begin, int end, WhatsAppInlineMarkupFlags flags)
        {
            Begin = begin;
            End = end;
            Flags = flags;
        }

        public int Begin { get; }
        public int End { get; }
        public WhatsAppInlineMarkupFlags Flags { get; }

        public string Text { get; set; }
    }

    public sealed class WhatsAppInlineMarkupResult
    {
        public WhatsAppInlineMarkupResult(
            string displayText,
            IReadOnlyList<WhatsAppInlineMarkupSpan> spans,
            WhatsAppInlineMarkupFlags[] displayFlags = null,
            int[] displayToSource = null)
        {
            DisplayText = displayText ?? string.Empty;
            Spans = spans ?? Array.Empty<WhatsAppInlineMarkupSpan>();
            DisplayFlags = displayFlags ?? Array.Empty<WhatsAppInlineMarkupFlags>();
            DisplayToSource = displayToSource ?? Array.Empty<int>();
        }

        public string DisplayText { get; }
        public IReadOnlyList<WhatsAppInlineMarkupSpan> Spans { get; }

        /// <summary>Per display-character style flags (markers already stripped).</summary>
        public WhatsAppInlineMarkupFlags[] DisplayFlags { get; }

        /// <summary>
        /// Source index for each display character — used to rewrite mentions inside markup.
        /// </summary>
        public int[] DisplayToSource { get; }
    }

    /// <summary>
    /// WhatsApp-style inline markup → plain display text + style spans (no WinRT).
    /// </summary>
    public static class WhatsAppInlineMarkup
    {
        public static WhatsAppInlineMarkupResult Parse(string source)
        {
            if (string.IsNullOrEmpty(source))
            {
                return new WhatsAppInlineMarkupResult(string.Empty, Array.Empty<WhatsAppInlineMarkupSpan>());
            }

            var parser = new Parser(source);
            return parser.Run();
        }

        /// <summary>Display text only (markers removed). Useful for list-strip previews.</summary>
        public static string ToPlain(string source)
        {
            return Parse(source).DisplayText;
        }

        /// <summary>
        /// Per-source-character style flags (composer preview). Content carries Bold/Italic/…
        /// marker glyphs carry <see cref="WhatsAppInlineMarkupFlags.Marker"/>.
        /// </summary>
        public static WhatsAppInlineMarkupFlags[] GetSourceFlags(string source)
        {
            if (string.IsNullOrEmpty(source))
            {
                return Array.Empty<WhatsAppInlineMarkupFlags>();
            }

            var parser = new Parser(source, trackSource: true);
            parser.Run();
            return parser.SourceFlags;
        }

        private sealed class Parser
        {
            private readonly string _source;
            private readonly bool[] _inLink;
            private readonly int[] _line;
            private readonly List<int>[] _closings;
            private readonly System.Text.StringBuilder _out = new System.Text.StringBuilder();
            private readonly List<WhatsAppInlineMarkupFlags> _formats = new List<WhatsAppInlineMarkupFlags>();
            private readonly List<int> _displayToSource = new List<int>();
            private readonly WhatsAppInlineMarkupFlags[] _sourceFlags;

            public Parser(string source, bool trackSource = false)
            {
                _source = source;
                _inLink = new bool[source.Length];
                _line = new int[source.Length];
                _closings = new[] { new List<int>(), new List<int>(), new List<int>() };
                _sourceFlags = trackSource ? new WhatsAppInlineMarkupFlags[source.Length] : null;

                MarkLinkRanges();

                int line = 0;
                for (int j = 0; j < source.Length; j++)
                {
                    if (source[j] == '\n')
                    {
                        line++;
                    }

                    _line[j] = line;
                    WhatsAppInlineMarkupFlags format = MarkerFormat(source[j]);
                    if (format != WhatsAppInlineMarkupFlags.None &&
                        j > 0 &&
                        !_inLink[j] &&
                        !IsSpace(source[j - 1]) &&
                        (j + 1 >= source.Length || !IsAlnum(source[j + 1])))
                    {
                        _closings[Slot(format)].Add(j);
                    }
                }
            }

            public WhatsAppInlineMarkupFlags[] SourceFlags =>
                _sourceFlags ?? Array.Empty<WhatsAppInlineMarkupFlags>();

            public WhatsAppInlineMarkupResult Run()
            {
                Emit(0, _source.Length, WhatsAppInlineMarkupFlags.None, markers: true);

                var spans = new List<WhatsAppInlineMarkupSpan>();
                for (int i = 0; i < _out.Length; i++)
                {
                    WhatsAppInlineMarkupFlags flags = _formats[i];
                    if (spans.Count > 0 && spans[spans.Count - 1].Flags == flags)
                    {
                        WhatsAppInlineMarkupSpan last = spans[spans.Count - 1];
                        spans[spans.Count - 1] = new WhatsAppInlineMarkupSpan(last.Begin, i + 1, flags);
                        continue;
                    }

                    spans.Add(new WhatsAppInlineMarkupSpan(i, i + 1, flags));
                }

                string display = _out.ToString();
                for (int i = 0; i < spans.Count; i++)
                {
                    WhatsAppInlineMarkupSpan span = spans[i];
                    spans[i] = new WhatsAppInlineMarkupSpan(span.Begin, span.End, span.Flags)
                    {
                        Text = display.Substring(span.Begin, span.End - span.Begin)
                    };
                }

                // Drop plain spans — callers only need styled runs.
                var styled = new List<WhatsAppInlineMarkupSpan>();
                for (int i = 0; i < spans.Count; i++)
                {
                    if (spans[i].Flags != WhatsAppInlineMarkupFlags.None)
                    {
                        styled.Add(spans[i]);
                    }
                }

                return new WhatsAppInlineMarkupResult(
                    display,
                    styled,
                    _formats.ToArray(),
                    _displayToSource.ToArray());
            }

            private void MarkLinkRanges()
            {
                IReadOnlyList<MessageLinkParser.Segment> segments = MessageLinkParser.Parse(_source);
                int index = 0;
                for (int i = 0; i < segments.Count; i++)
                {
                    MessageLinkParser.Segment segment = segments[i];
                    if (segment.IsLink)
                    {
                        int begin = index;
                        int end = begin + segment.Text.Length;
                        for (int k = begin; k < end && k < _inLink.Length; k++)
                        {
                            _inLink[k] = true;
                        }
                    }

                    index += segment.Text.Length;
                }
            }

            private void Emit(int begin, int end, WhatsAppInlineMarkupFlags formats, bool markers)
            {
                int i = begin;
                while (i < end)
                {
                    // Skip whole protected URL runs when they fit in this emit window.
                    if (_inLink[i])
                    {
                        int k = i;
                        while (k < end && _inLink[k])
                        {
                            Put(k, formats);
                            k++;
                        }

                        i = k;
                        continue;
                    }

                    char c = _source[i];
                    bool opens = markers && (i == 0 || !IsAlnum(_source[i - 1]));

                    if (opens && c == '`' && MatchesFence(i))
                    {
                        int close = ClosingMono(i, end);
                        if (close > 0)
                        {
                            MarkMarkerRange(i, 3);
                            Emit(i + 3, close, formats | WhatsAppInlineMarkupFlags.Mono, markers: false);
                            MarkMarkerRange(close, 3);
                            i = close + 3;
                            continue;
                        }
                    }

                    WhatsAppInlineMarkupFlags format = MarkerFormat(c);
                    if (opens &&
                        format != WhatsAppInlineMarkupFlags.None &&
                        i + 1 < end &&
                        !IsSpace(_source[i + 1]) &&
                        _source[i + 1] != c)
                    {
                        int close = Closing(i, end);
                        if (close > 0)
                        {
                            MarkMarkerRange(i, 1);
                            Emit(i + 1, close, formats | format, markers: true);
                            MarkMarkerRange(close, 1);
                            i = close + 1;
                            continue;
                        }
                    }

                    Put(i, formats);
                    i++;
                }
            }

            private bool MatchesFence(int i)
            {
                return i + 2 < _source.Length &&
                       _source[i] == '`' &&
                       _source[i + 1] == '`' &&
                       _source[i + 2] == '`';
            }

            private int Closing(int i, int end)
            {
                List<int> at = _closings[Slot(MarkerFormat(_source[i]))];
                int lo = 0;
                int hi = at.Count;
                int needle = i + 2;
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo) / 2);
                    if (at[mid] < needle)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                if (lo < at.Count && at[lo] < end && _line[at[lo]] == _line[i])
                {
                    return at[lo];
                }

                return 0;
            }

            private int ClosingMono(int i, int end)
            {
                int j = _source.IndexOf("```", i + 4, StringComparison.Ordinal);
                return j >= 0 && j + 3 <= end ? j : 0;
            }

            private void Put(int sourceIndex, WhatsAppInlineMarkupFlags formats)
            {
                _out.Append(_source[sourceIndex]);
                _formats.Add(formats);
                _displayToSource.Add(sourceIndex);
                if (_sourceFlags != null)
                {
                    _sourceFlags[sourceIndex] = formats;
                }
            }

            private void MarkMarkerRange(int begin, int length)
            {
                if (_sourceFlags == null)
                {
                    return;
                }

                int end = Math.Min(_source.Length, begin + length);
                for (int k = begin; k < end; k++)
                {
                    _sourceFlags[k] = WhatsAppInlineMarkupFlags.Marker;
                }
            }

            private static WhatsAppInlineMarkupFlags MarkerFormat(char c)
            {
                if (c == '*')
                {
                    return WhatsAppInlineMarkupFlags.Bold;
                }

                if (c == '_')
                {
                    return WhatsAppInlineMarkupFlags.Italic;
                }

                if (c == '~')
                {
                    return WhatsAppInlineMarkupFlags.Strike;
                }

                return WhatsAppInlineMarkupFlags.None;
            }

            private static int Slot(WhatsAppInlineMarkupFlags format)
            {
                if (format == WhatsAppInlineMarkupFlags.Bold)
                {
                    return 0;
                }

                if (format == WhatsAppInlineMarkupFlags.Italic)
                {
                    return 1;
                }

                return 2;
            }

            private static bool IsSpace(char c)
            {
                return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\u00A0' ||
                       (c >= '\u2000' && c <= '\u200B') || c == '\u3000';
            }

            private static bool IsAlnum(char c)
            {
                if (c < 0x80)
                {
                    return (c >= 'a' && c <= 'z') ||
                           (c >= 'A' && c <= 'Z') ||
                           (c >= '0' && c <= '9');
                }

                // BMP letters/digits approx.: exclude spaces, punctuation blocks, surrogates, VS.
                return c != '\u00A0' &&
                       !(c >= '\u2000' && c <= '\u206F') &&
                       !(c >= '\u3000' && c <= '\u303F') &&
                       !(c >= '\uD800' && c <= '\uDFFF') &&
                       !(c >= '\uFE00' && c <= '\uFE0F') &&
                       c != '\uFEFF' &&
                       char.GetUnicodeCategory(c) != UnicodeCategory.OtherPunctuation;
            }
        }
    }
}
