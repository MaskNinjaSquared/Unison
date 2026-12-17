using System.Linq;
using Unison.Core.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class WhatsAppInlineMarkupTests
    {
        [Fact]
        public void Bold_italic_strike_strip_markers_and_set_flags()
        {
            WhatsAppInlineMarkupResult result = WhatsAppInlineMarkup.Parse("*bold* _italic_ ~strike~");

            Assert.Equal("bold italic strike", result.DisplayText);
            Assert.True(result.Spans.Any(s => s.Flags == WhatsAppInlineMarkupFlags.Bold && s.Text == "bold"));
            Assert.True(result.Spans.Any(s => s.Flags == WhatsAppInlineMarkupFlags.Italic && s.Text == "italic"));
            Assert.True(result.Spans.Any(s => s.Flags == WhatsAppInlineMarkupFlags.Strike && s.Text == "strike"));
        }

        [Fact]
        public void Nested_bold_italic_combine_flags()
        {
            WhatsAppInlineMarkupResult result = WhatsAppInlineMarkup.Parse("*_both_*");

            Assert.Equal("both", result.DisplayText);
            Assert.Single(result.Spans);
            Assert.Equal(
                WhatsAppInlineMarkupFlags.Bold | WhatsAppInlineMarkupFlags.Italic,
                result.Spans[0].Flags);
        }

        [Fact]
        public void Monospace_fence_strips_backticks_and_may_span_lines()
        {
            WhatsAppInlineMarkupResult result = WhatsAppInlineMarkup.Parse("pre ```a\nb``` post");

            Assert.Equal("pre a\nb post", result.DisplayText);
            Assert.True(result.Spans.Any(s =>
                s.Flags == WhatsAppInlineMarkupFlags.Mono && s.Text == "a\nb"));
        }

        [Fact]
        public void Unclosed_marker_stays_literal()
        {
            WhatsAppInlineMarkupResult result = WhatsAppInlineMarkup.Parse("hello *world");

            Assert.Equal("hello *world", result.DisplayText);
            Assert.Empty(result.Spans.Where(s => s.Flags != WhatsAppInlineMarkupFlags.None));
        }

        [Fact]
        public void Markers_inside_url_are_left_as_url_text()
        {
            WhatsAppInlineMarkupResult result = WhatsAppInlineMarkup.Parse("see https://ex.com/*path*_ok");

            Assert.Contains("https://ex.com/*path*", result.DisplayText);
            Assert.DoesNotContain(result.Spans, s => s.Flags == WhatsAppInlineMarkupFlags.Bold);
        }

        [Fact]
        public void Null_or_empty_returns_empty()
        {
            Assert.Equal(string.Empty, WhatsAppInlineMarkup.Parse(null).DisplayText);
            Assert.Equal(string.Empty, WhatsAppInlineMarkup.Parse(string.Empty).DisplayText);
        }

        [Fact]
        public void Source_flags_mark_content_and_markers()
        {
            WhatsAppInlineMarkupFlags[] flags = WhatsAppInlineMarkup.GetSourceFlags("*bold*");

            Assert.Equal(6, flags.Length);
            Assert.Equal(WhatsAppInlineMarkupFlags.Marker, flags[0]);
            Assert.Equal(WhatsAppInlineMarkupFlags.Bold, flags[1]);
            Assert.Equal(WhatsAppInlineMarkupFlags.Bold, flags[4]);
            Assert.Equal(WhatsAppInlineMarkupFlags.Marker, flags[5]);
        }
    }
}
