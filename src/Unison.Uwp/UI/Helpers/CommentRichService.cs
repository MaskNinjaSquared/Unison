using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.UI.Helpers
{
    /// <summary>
    /// Rich bubbles: URLs as hyperlinks + @digits mentions resolved to contact names.
    /// </summary>
    public static class CommentRichService
    {
        private static readonly Regex MentionRegex = new Regex(
            @"@((?:\d{5,24})(?:@(?:s\.whatsapp\.net|lid|hosted\.lid))?)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly SolidColorBrush DefaultMentionBrush =
            new SolidColorBrush(Color.FromArgb(0xFF, 0x25, 0xD3, 0x66));

        public static readonly DependencyProperty TextProperty =
            DependencyProperty.RegisterAttached(
                "Text",
                typeof(string),
                typeof(CommentRichService),
                new PropertyMetadata(null, OnTextOrMentionsChanged));

        public static readonly DependencyProperty MentionedJidsProperty =
            DependencyProperty.RegisterAttached(
                "MentionedJids",
                typeof(object),
                typeof(CommentRichService),
                new PropertyMetadata(null, OnTextOrMentionsChanged));

        public static readonly DependencyProperty MentionLookupProperty =
            DependencyProperty.RegisterAttached(
                "MentionLookup",
                typeof(object),
                typeof(CommentRichService),
                new PropertyMetadata(null, OnTextOrMentionsChanged));

        public static readonly DependencyProperty RefreshKeyProperty =
            DependencyProperty.RegisterAttached(
                "RefreshKey",
                typeof(int),
                typeof(CommentRichService),
                new PropertyMetadata(0, OnTextOrMentionsChanged));

        /// <summary>
        /// Theme resource key for URL/mention link color (e.g. ChatDetailSentLinkBrush).
        /// </summary>
        public static readonly DependencyProperty LinkBrushKeyProperty =
            DependencyProperty.RegisterAttached(
                "LinkBrushKey",
                typeof(string),
                typeof(CommentRichService),
                new PropertyMetadata(null, OnTextOrMentionsChanged));

        public static void SetText(DependencyObject element, string value)
        {
            element.SetValue(TextProperty, value);
        }

        public static string GetText(DependencyObject element)
        {
            return (string)element.GetValue(TextProperty);
        }

        public static void SetMentionedJids(DependencyObject element, object value)
        {
            element.SetValue(MentionedJidsProperty, value);
        }

        public static object GetMentionedJids(DependencyObject element)
        {
            return element.GetValue(MentionedJidsProperty);
        }

        public static void SetMentionLookup(DependencyObject element, object value)
        {
            element.SetValue(MentionLookupProperty, value);
        }

        public static object GetMentionLookup(DependencyObject element)
        {
            return element.GetValue(MentionLookupProperty);
        }

        public static void SetRefreshKey(DependencyObject element, int value)
        {
            element.SetValue(RefreshKeyProperty, value);
        }

        public static int GetRefreshKey(DependencyObject element)
        {
            return (int)element.GetValue(RefreshKeyProperty);
        }

        public static void SetLinkBrushKey(DependencyObject element, string value)
        {
            element.SetValue(LinkBrushKeyProperty, value);
        }

        public static string GetLinkBrushKey(DependencyObject element)
        {
            return (string)element.GetValue(LinkBrushKeyProperty);
        }

        /// <summary>What the block last rendered (resolved text + link brush key).</summary>
        private static readonly DependencyProperty RenderedSignatureProperty =
            DependencyProperty.RegisterAttached(
                "RenderedSignature",
                typeof(string),
                typeof(CommentRichService),
                new PropertyMetadata(null));

        private static void OnTextOrMentionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var block = d as RichTextBlock;
            if (block == null)
            {
                return;
            }

            string text = GetText(block);
            var mentionedJids = GetMentionedJids(block) as IEnumerable<string>;
            var lookup = GetMentionLookup(block) as IReadOnlyDictionary<string, string>;

            // Roster flushes bump lookup + refresh key together; re-rendering identical runs
            // (Blocks.Clear) is what made every mention bubble blink.
            string signature = (GetLinkBrushKey(block) ?? string.Empty) + "\u0001" +
                FormatMentionsPlain(text, mentionedJids, lookup);
            if (block.Blocks.Count > 0 &&
                string.Equals(signature, block.GetValue(RenderedSignatureProperty) as string, StringComparison.Ordinal))
            {
                return;
            }

            Apply(block, text, mentionedJids, lookup);
            block.SetValue(RenderedSignatureProperty, signature);
        }

        /// <summary>
        /// Resolves @digits mentions to display names for chat-list strip previews.
        /// The strip paints the result with <c>EmojiRichRuns</c> (WhatsApp Color Emoji).
        /// </summary>
        public static string FormatMentionsPlain(
            string text,
            IEnumerable<string> mentionedJids = null,
            IReadOnlyDictionary<string, string> mentionLookup = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            // Strip WA markers so list previews do not show literal *bold*.
            text = WhatsAppInlineMarkup.ToPlain(text);

            MentionResolvers mentions = ResolveMentionServices();
            IReadOnlyDictionary<string, string> lookup = BindLookup(mentionLookup, mentionedJids, mentions);
            if ((lookup == null || lookup.Count == 0) && mentions.IsEmpty)
            {
                return text;
            }

            MatchCollection matches = MentionRegex.Matches(text);
            if (matches.Count == 0)
            {
                return text;
            }

            var sb = new System.Text.StringBuilder(text.Length + 16);
            int index = 0;
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                if (m.Index > index)
                {
                    sb.Append(text, index, m.Index - index);
                }

                string token = m.Groups[1].Value;
                string digits = MentionLookupBuilder.ExtractUserDigits(token);
                string displayName = ResolveMentionDisplayName(digits, lookup, mentions);
                if (MentionLookupBuilder.IsUsableName(displayName, digits))
                {
                    sb.Append('@');
                    sb.Append(MentionLookupBuilder.CleanLabel(displayName));
                }
                else
                {
                    sb.Append(m.Value);
                }

                index = m.Index + m.Length;
            }

            if (index < text.Length)
            {
                sb.Append(text, index, text.Length - index);
            }

            return sb.ToString();
        }

        public static void Apply(
            RichTextBlock block,
            string text,
            IEnumerable<string> mentionedJids = null,
            IReadOnlyDictionary<string, string> mentionLookup = null)
        {
            if (block == null)
            {
                return;
            }

            block.Blocks.Clear();
            var paragraph = new Paragraph();

            if (string.IsNullOrEmpty(text))
            {
                block.Blocks.Add(paragraph);
                return;
            }

            Brush linkBrush = ResolveLinkBrush(block);
            Brush mentionBrush = ResolveMentionBrush(block);

            WhatsAppInlineMarkupResult markup = WhatsAppInlineMarkup.Parse(text);
            string display = markup.DisplayText;
            WhatsAppInlineMarkupFlags[] charFlags = BuildCharFlags(display.Length, markup.Spans);

            MentionResolvers mentions = ResolveMentionServices();
            IReadOnlyDictionary<string, string> lookup = BindLookup(mentionLookup, mentionedJids, mentions);
            var segments = MessageLinkParser.Parse(display);
            int absolute = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                MessageLinkParser.Segment segment = segments[i];
                if (segment.IsLink)
                {
                    Uri uri;
                    if (!Uri.TryCreate(segment.NavigateUrl, UriKind.Absolute, out uri))
                    {
                        AppendPlainWithMentions(
                            paragraph,
                            segment.Text,
                            lookup,
                            mentions,
                            mentionBrush,
                            charFlags,
                            absolute);
                        absolute += segment.Text.Length;
                        continue;
                    }

                    var hyperlink = new Hyperlink
                    {
                        NavigateUri = uri,
                        UnderlineStyle = UnderlineStyle.Single,
                        Foreground = linkBrush
                    };
                    EmojiRichRuns.AppendToHyperlink(hyperlink, segment.Text);
                    paragraph.Inlines.Add(hyperlink);
                }
                else
                {
                    AppendPlainWithMentions(
                        paragraph,
                        segment.Text,
                        lookup,
                        mentions,
                        mentionBrush,
                        charFlags,
                        absolute);
                }

                absolute += segment.Text.Length;
            }

            block.Blocks.Add(paragraph);
        }

        private static WhatsAppInlineMarkupFlags[] BuildCharFlags(
            int length,
            IReadOnlyList<WhatsAppInlineMarkupSpan> spans)
        {
            var flags = new WhatsAppInlineMarkupFlags[length];
            if (spans == null)
            {
                return flags;
            }

            for (int i = 0; i < spans.Count; i++)
            {
                WhatsAppInlineMarkupSpan span = spans[i];
                int begin = Math.Max(0, span.Begin);
                int end = Math.Min(length, span.End);
                for (int k = begin; k < end; k++)
                {
                    flags[k] |= span.Flags;
                }
            }

            return flags;
        }

        private static Brush ResolveThemeBrush(string key, Brush fallback)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return fallback;
            }

            try
            {
                var themed = Application.Current.Resources[key] as Brush;
                if (themed != null)
                {
                    return themed;
                }
            }
            catch
            {
            }

            return fallback;
        }

        private static Brush ResolveLinkBrush(RichTextBlock block)
        {
            Brush fallback = block.Foreground;
            try
            {
                var accent = Application.Current.Resources["SystemControlHyperlinkTextBrush"] as Brush;
                if (accent != null)
                {
                    fallback = accent;
                }
            }
            catch
            {
            }

            return ResolveThemeBrush(GetLinkBrushKey(block), fallback);
        }

        private static Brush ResolveMentionBrush(RichTextBlock block)
        {
            string linkKey = GetLinkBrushKey(block);
            string mentionKey = null;
            if (!string.IsNullOrWhiteSpace(linkKey) &&
                linkKey.EndsWith("LinkBrush", StringComparison.Ordinal))
            {
                mentionKey = linkKey.Substring(0, linkKey.Length - "LinkBrush".Length) + "MentionBrush";
            }

            return ResolveThemeBrush(mentionKey, DefaultMentionBrush);
        }

        /// <summary>
        /// What the app can offer for turning a mention token into a name. Both are absent before
        /// the container is built, which is why every field is optional rather than required.
        /// </summary>
        private sealed class MentionResolvers
        {
            public IJidResolver Jids { get; set; }

            public IContactService Contacts { get; set; }

            public bool IsEmpty => Jids == null && Contacts == null;
        }

        // Both are DI singletons: once found they never change, and every bubble render asked again.
        private static MentionResolvers _mentionResolvers;

        private static MentionResolvers ResolveMentionServices()
        {
            MentionResolvers cached = Volatile.Read(ref _mentionResolvers);
            if (cached != null)
            {
                return cached;
            }

            var resolvers = new MentionResolvers();
            try
            {
                IServiceProvider services = App.Services;
                if (services != null)
                {
                    resolvers.Jids = services.GetService<IJidResolver>();
                    resolvers.Contacts = services.GetService<IContactService>();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[CommentRichService] Mention services unavailable: " + ex.Message);
            }

            if (resolvers.Jids != null && resolvers.Contacts != null)
            {
                Volatile.Write(ref _mentionResolvers, resolvers);
            }

            return resolvers;
        }

        private static IReadOnlyDictionary<string, string> BindLookup(
            IReadOnlyDictionary<string, string> rosterLookup,
            IEnumerable<string> mentionedJids,
            MentionResolvers mentions)
        {
            IReadOnlyDictionary<string, string> roster = rosterLookup ?? MentionLookupBuilder.Empty;
            if (mentionedJids == null)
            {
                return roster;
            }

            bool any = false;
            foreach (string unused in mentionedJids)
            {
                any = true;
                break;
            }

            if (!any)
            {
                return roster;
            }

            Func<string, string> canonical = null;
            IJidResolver jids = mentions?.Jids;
            if (jids != null)
            {
                canonical = jid =>
                {
                    try
                    {
                        // Row binding runs inside UI hops: promoting a LidMapping miss here
                        // mutates the alias table and invalidates ChatRowIndex mid-hop.
                        return jids.PeekCanonicalJid(jid);
                    }
                    catch
                    {
                        return null;
                    }
                };
            }

            return MentionLookupBuilder.OverlayMentionedJids(roster, mentionedJids, canonical);
        }

        private static string ResolveMentionDisplayName(
            string digits,
            IReadOnlyDictionary<string, string> mentionLookup,
            MentionResolvers mentions)
        {
            string fromLookup = MentionLookupBuilder.FindName(mentionLookup, digits);
            if (MentionLookupBuilder.IsUsableName(fromLookup, digits))
            {
                return MentionLookupBuilder.CleanLabel(fromLookup);
            }

            IContactService contacts = mentions?.Contacts;
            if (contacts == null || string.IsNullOrEmpty(digits))
            {
                return null;
            }

            string fromPn = SafeResolveName(contacts, digits + "@s.whatsapp.net");
            if (MentionLookupBuilder.IsUsableName(fromPn, digits))
            {
                return MentionLookupBuilder.CleanLabel(fromPn);
            }

            string fromLid = SafeResolveName(contacts, digits + "@lid");
            if (MentionLookupBuilder.IsUsableName(fromLid, digits))
            {
                return MentionLookupBuilder.CleanLabel(fromLid);
            }

            return null;
        }

        private static void AppendPlainWithMentions(
            Paragraph paragraph,
            string text,
            IReadOnlyDictionary<string, string> mentionLookup,
            MentionResolvers mentions,
            Brush mentionBrush,
            WhatsAppInlineMarkupFlags[] charFlags = null,
            int absoluteOffset = 0)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            Brush brush = mentionBrush ?? DefaultMentionBrush;
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            MatchCollection matches = MentionRegex.Matches(normalized);
            int index = 0;
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                if (m.Index > index)
                {
                    AppendPlainWithBreaks(
                        paragraph,
                        normalized.Substring(index, m.Index - index),
                        charFlags,
                        absoluteOffset + index);
                }

                string token = m.Groups[1].Value;
                string digits = MentionLookupBuilder.ExtractUserDigits(token);
                string displayName = ResolveMentionDisplayName(digits, mentionLookup, mentions);
                if (MentionLookupBuilder.IsUsableName(displayName, digits))
                {
                    EmojiRichRuns.Append(
                        paragraph,
                        "@" + MentionLookupBuilder.CleanLabel(displayName),
                        FontWeights.SemiBold,
                        brush);
                }
                else
                {
                    AppendPlainWithBreaks(
                        paragraph,
                        m.Value,
                        charFlags,
                        absoluteOffset + m.Index);
                }

                index = m.Index + m.Length;
            }

            if (index < normalized.Length)
            {
                AppendPlainWithBreaks(
                    paragraph,
                    normalized.Substring(index),
                    charFlags,
                    absoluteOffset + index);
            }
        }

        private static string SafeResolveName(IContactService contacts, string jid)
        {
            try
            {
                return contacts.ResolveDisplayName(jid, "mention");
            }
            catch
            {
                return null;
            }
        }

        private static void AppendPlainWithBreaks(
            Paragraph paragraph,
            string text,
            WhatsAppInlineMarkupFlags[] charFlags = null,
            int absoluteOffset = 0)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            int start = 0;
            for (int i = 0; i < normalized.Length; i++)
            {
                if (normalized[i] != '\n')
                {
                    continue;
                }

                if (i > start)
                {
                    AppendStyledRuns(
                        paragraph,
                        normalized.Substring(start, i - start),
                        charFlags,
                        absoluteOffset + start);
                }

                paragraph.Inlines.Add(new LineBreak());
                start = i + 1;
            }

            if (start < normalized.Length)
            {
                AppendStyledRuns(
                    paragraph,
                    normalized.Substring(start),
                    charFlags,
                    absoluteOffset + start);
            }
        }

        private static void AppendStyledRuns(
            Paragraph paragraph,
            string text,
            WhatsAppInlineMarkupFlags[] charFlags,
            int absoluteOffset)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            if (charFlags == null || charFlags.Length == 0)
            {
                EmojiRichRuns.Append(paragraph, text);
                return;
            }

            int local = 0;
            while (local < text.Length)
            {
                int abs = absoluteOffset + local;
                WhatsAppInlineMarkupFlags flags =
                    abs >= 0 && abs < charFlags.Length
                        ? charFlags[abs]
                        : WhatsAppInlineMarkupFlags.None;

                int runEnd = local + 1;
                while (runEnd < text.Length)
                {
                    int nextAbs = absoluteOffset + runEnd;
                    WhatsAppInlineMarkupFlags next =
                        nextAbs >= 0 && nextAbs < charFlags.Length
                            ? charFlags[nextAbs]
                            : WhatsAppInlineMarkupFlags.None;
                    if (next != flags)
                    {
                        break;
                    }

                    runEnd++;
                }

                string slice = text.Substring(local, runEnd - local);
                FontWeight? weight = (flags & WhatsAppInlineMarkupFlags.Bold) != 0
                    ? FontWeights.Bold
                    : (FontWeight?)null;
                FontStyle? style = (flags & WhatsAppInlineMarkupFlags.Italic) != 0
                    ? FontStyle.Italic
                    : (FontStyle?)null;
                TextDecorations? decorations = (flags & WhatsAppInlineMarkupFlags.Strike) != 0
                    ? TextDecorations.Strikethrough
                    : (TextDecorations?)null;
                bool mono = (flags & WhatsAppInlineMarkupFlags.Mono) != 0;

                EmojiRichRuns.Append(paragraph, slice, weight, null, style, decorations, mono);
                local = runEnd;
            }
        }
    }
}
