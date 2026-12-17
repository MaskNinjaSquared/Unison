using Unison.Core.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class WhatsAppComposerMarkupTests
    {
        [Fact]
        public void Serialize_wraps_bold_run()
        {
            var flags = new WhatsAppInlineMarkupFlags[5];
            for (int i = 0; i < 5; i++)
            {
                flags[i] = WhatsAppInlineMarkupFlags.Bold;
            }

            Assert.Equal("*hello*", WhatsAppComposerMarkup.Serialize("hello", flags));
        }

        [Fact]
        public void Serialize_nests_bold_and_italic()
        {
            var flags = new[]
            {
                WhatsAppInlineMarkupFlags.Bold | WhatsAppInlineMarkupFlags.Italic
            };

            Assert.Equal("*_x_*", WhatsAppComposerMarkup.Serialize("x", flags));
        }

        [Fact]
        public void Serialize_round_trips_simple_parse()
        {
            const string source = "*bold* and _italic_";
            WhatsAppInlineMarkupResult parsed = WhatsAppInlineMarkup.Parse(source);
            string rebuilt = WhatsAppComposerMarkup.Serialize(parsed.DisplayText, parsed.DisplayFlags);

            Assert.Equal("bold and italic", parsed.DisplayText);
            Assert.Equal(source, rebuilt);
        }

        [Fact]
        public void ToggleFlags_adds_then_clears_bold()
        {
            var flags = new WhatsAppInlineMarkupFlags[5];
            Assert.True(WhatsAppComposerMarkup.TryToggleFlags(
                flags, 0, 5, WhatsAppInlineMarkupFlags.Bold));
            Assert.Equal(WhatsAppInlineMarkupFlags.Bold, flags[0]);
            Assert.True(WhatsAppComposerMarkup.TryToggleFlags(
                flags, 0, 5, WhatsAppInlineMarkupFlags.Bold));
            Assert.Equal(WhatsAppInlineMarkupFlags.None, flags[0]);
        }

        [Fact]
        public void Toggle_wraps_selection_in_bold_markers()
        {
            Assert.True(WhatsAppComposerMarkup.TryToggle(
                "say hello now",
                4,
                9,
                WhatsAppInlineMarkupFlags.Bold,
                out string next,
                out int start,
                out int end));

            Assert.Equal("say *hello* now", next);
            Assert.Equal(5, start);
            Assert.Equal(10, end);
        }

        [Fact]
        public void Toggle_unwraps_when_markers_are_outside()
        {
            Assert.True(WhatsAppComposerMarkup.TryToggle(
                "say *hello* now",
                5,
                10,
                WhatsAppInlineMarkupFlags.Bold,
                out string next,
                out int start,
                out int end));

            Assert.Equal("say hello now", next);
            Assert.Equal(4, start);
            Assert.Equal(9, end);
        }

        [Fact]
        public void Empty_selection_is_a_no_op()
        {
            Assert.False(WhatsAppComposerMarkup.TryToggle(
                "hello",
                2,
                2,
                WhatsAppInlineMarkupFlags.Bold,
                out _,
                out _,
                out _));
        }
    }
}
