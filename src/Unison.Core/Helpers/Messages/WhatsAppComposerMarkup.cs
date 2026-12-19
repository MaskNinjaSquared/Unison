// =============================================================================
// WhatsAppComposerMarkup
//
// Composer shows rich runs without markers; Serialize rebuilds *bold* / _italic_ /
// ~strike~ / ```mono``` for the WA wire. ToggleFlags flips styles on a display
// range (RTF layer). Pure string/flag edits — no WinRT.
// =============================================================================
using System;
using System.Text;

namespace Unison.Core.Helpers
{
    /// <summary>Display-flag ↔ WhatsApp marker helpers for the chat composer.</summary>
    public static class WhatsAppComposerMarkup
    {
        private static readonly WhatsAppInlineMarkupFlags[] EmitOrder =
        {
            WhatsAppInlineMarkupFlags.Mono,
            WhatsAppInlineMarkupFlags.Bold,
            WhatsAppInlineMarkupFlags.Italic,
            WhatsAppInlineMarkupFlags.Strike
        };

        public static string MarkerFor(WhatsAppInlineMarkupFlags style)
        {
            if (style == WhatsAppInlineMarkupFlags.Bold)
            {
                return "*";
            }

            if (style == WhatsAppInlineMarkupFlags.Italic)
            {
                return "_";
            }

            if (style == WhatsAppInlineMarkupFlags.Strike)
            {
                return "~";
            }

            if (style == WhatsAppInlineMarkupFlags.Mono)
            {
                return "```";
            }

            return null;
        }

        /// <summary>
        /// Rebuilds WhatsApp markup from display text + per-character style flags.
        /// </summary>
        public static string Serialize(string displayText, WhatsAppInlineMarkupFlags[] flags)
        {
            string display = displayText ?? string.Empty;
            if (display.Length == 0)
            {
                return string.Empty;
            }

            if (flags == null || flags.Length == 0)
            {
                return display;
            }

            var sb = new StringBuilder(display.Length + 8);
            int i = 0;
            while (i < display.Length)
            {
                WhatsAppInlineMarkupFlags run =
                    i < flags.Length
                        ? flags[i] & ~WhatsAppInlineMarkupFlags.Marker
                        : WhatsAppInlineMarkupFlags.None;
                int j = i + 1;
                while (j < display.Length &&
                       j < flags.Length &&
                       (flags[j] & ~WhatsAppInlineMarkupFlags.Marker) == run)
                {
                    j++;
                }

                AppendWrapped(sb, display, i, j, run);
                i = j;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Toggles <paramref name="style"/> on <paramref name="flags"/>[<paramref name="start"/>..<paramref name="end"/>).
        /// If every character already has the style, clears it; otherwise sets it.
        /// </summary>
        public static bool TryToggleFlags(
            WhatsAppInlineMarkupFlags[] flags,
            int start,
            int end,
            WhatsAppInlineMarkupFlags style)
        {
            if (flags == null || flags.Length == 0)
            {
                return false;
            }

            if (style == WhatsAppInlineMarkupFlags.None ||
                style == WhatsAppInlineMarkupFlags.Marker)
            {
                return false;
            }

            if (start > end)
            {
                int swap = start;
                start = end;
                end = swap;
            }

            start = Math.Max(0, Math.Min(start, flags.Length));
            end = Math.Max(0, Math.Min(end, flags.Length));
            if (start == end)
            {
                return false;
            }

            bool allOn = true;
            for (int i = start; i < end; i++)
            {
                if ((flags[i] & style) == 0)
                {
                    allOn = false;
                    break;
                }
            }

            for (int i = start; i < end; i++)
            {
                if (allOn)
                {
                    flags[i] &= ~style;
                }
                else
                {
                    flags[i] |= style;
                }
            }

            return true;
        }

        /// <summary>
        /// Legacy string wrap (markers visible). Prefer <see cref="TryToggleFlags"/> +
        /// <see cref="Serialize"/> for the composer.
        /// </summary>
        public static bool TryToggle(
            string text,
            int start,
            int end,
            WhatsAppInlineMarkupFlags style,
            out string nextText,
            out int nextStart,
            out int nextEnd)
        {
            nextText = text ?? string.Empty;
            nextStart = start;
            nextEnd = end;

            string mark = MarkerFor(style);
            if (mark == null || string.IsNullOrEmpty(text))
            {
                return false;
            }

            if (start > end)
            {
                int swap = start;
                start = end;
                end = swap;
            }

            start = Math.Max(0, Math.Min(start, text.Length));
            end = Math.Max(0, Math.Min(end, text.Length));
            if (start == end)
            {
                return false;
            }

            int m = mark.Length;

            if (end - start >= 2 * m &&
                string.Equals(text.Substring(start, m), mark, StringComparison.Ordinal) &&
                string.Equals(text.Substring(end - m, m), mark, StringComparison.Ordinal))
            {
                nextText = text.Substring(0, start) +
                           text.Substring(start + m, end - start - 2 * m) +
                           text.Substring(end);
                nextStart = start;
                nextEnd = end - 2 * m;
                return true;
            }

            if (start >= m &&
                end + m <= text.Length &&
                string.Equals(text.Substring(start - m, m), mark, StringComparison.Ordinal) &&
                string.Equals(text.Substring(end, m), mark, StringComparison.Ordinal))
            {
                nextText = text.Substring(0, start - m) +
                           text.Substring(start, end - start) +
                           text.Substring(end + m);
                nextStart = start - m;
                nextEnd = end - m;
                return true;
            }

            string inner = text.Substring(start, end - start);
            nextText = text.Substring(0, start) + mark + inner + mark + text.Substring(end);
            nextStart = start + m;
            nextEnd = end + m;
            return true;
        }

        private static void AppendWrapped(
            StringBuilder sb,
            string display,
            int begin,
            int end,
            WhatsAppInlineMarkupFlags flags)
        {
            if (flags == WhatsAppInlineMarkupFlags.None)
            {
                sb.Append(display, begin, end - begin);
                return;
            }

            // Open outer → inner (Mono first so ``` wraps the rest).
            for (int o = 0; o < EmitOrder.Length; o++)
            {
                WhatsAppInlineMarkupFlags bit = EmitOrder[o];
                if ((flags & bit) != 0)
                {
                    sb.Append(MarkerFor(bit));
                }
            }

            sb.Append(display, begin, end - begin);

            for (int o = EmitOrder.Length - 1; o >= 0; o--)
            {
                WhatsAppInlineMarkupFlags bit = EmitOrder[o];
                if ((flags & bit) != 0)
                {
                    sb.Append(MarkerFor(bit));
                }
            }
        }
    }
}
