using Unison.Core.Helpers;
using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class ChatInfoLinkFilterTests
    {
        [Fact]
        public void Detects_url_in_body()
        {
            var message = new ChatMessage { Content = "see https://example.com/a" };
            Assert.True(ChatInfoLinkFilter.ContainsLink(message));
        }

        [Fact]
        public void Detects_url_in_caption()
        {
            var message = new ChatMessage { Caption = "www.github.com/x" };
            Assert.True(ChatInfoLinkFilter.ContainsLink(message));
        }

        [Fact]
        public void Plain_text_is_not_a_link()
        {
            var message = new ChatMessage { Content = "hello there" };
            Assert.False(ChatInfoLinkFilter.ContainsLink(message));
        }
    }
}
