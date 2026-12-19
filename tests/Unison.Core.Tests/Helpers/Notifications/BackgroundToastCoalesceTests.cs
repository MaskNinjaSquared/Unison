using Unison.Core.Helpers.Notifications;
using Xunit;

namespace Unison.Core.Tests.Helpers.Notifications
{
    public class BackgroundToastCoalesceTests
    {
        [Fact]
        public void BuildChatTag_is_stable_and_within_w10m_limit()
        {
            const string jid = "120363000000000000@g.us";
            string a = BackgroundToastCoalesce.BuildChatTag(jid);
            string b = BackgroundToastCoalesce.BuildChatTag("  " + jid.ToUpperInvariant() + "  ");

            Assert.Equal(a, b);
            Assert.Equal(BackgroundToastCoalesce.MaxTagLength, a.Length);
        }

        [Fact]
        public void BuildChatTag_differs_across_chats()
        {
            string group = BackgroundToastCoalesce.BuildChatTag("111@g.us");
            string direct = BackgroundToastCoalesce.BuildChatTag("5511988887777@s.whatsapp.net");

            Assert.NotEqual(group, direct);
        }

        [Fact]
        public void BuildChatTag_empty_is_short_sentinel()
        {
            string tag = BackgroundToastCoalesce.BuildChatTag(null);
            Assert.True(tag.Length <= BackgroundToastCoalesce.MaxTagLength);
            Assert.Equal("cunknown", tag);
        }

        [Fact]
        public void Decide_first_message_keeps_preview_and_sound()
        {
            BackgroundToastCoalesceDecision d = BackgroundToastCoalesce.Decide(
                1,
                isGroup: false,
                "Maria",
                "Oi",
                "Has new messages",
                "Has new messages");

            Assert.False(d.Aggregated);
            Assert.False(d.SilentAudio);
            Assert.Equal("Maria", d.Title);
            Assert.Equal("Oi", d.Preview);
        }

        [Fact]
        public void Decide_second_message_aggregates_group_silently()
        {
            BackgroundToastCoalesceDecision d = BackgroundToastCoalesce.Decide(
                2,
                isGroup: true,
                "Família",
                "última",
                "Has new messages",
                "Has new messages");

            Assert.True(d.Aggregated);
            Assert.True(d.SilentAudio);
            Assert.Equal("Família", d.Title);
            Assert.Contains("Has new messages", d.Preview);
            Assert.Contains("última", d.Preview);
        }

        [Fact]
        public void Decide_second_message_aggregates_direct()
        {
            BackgroundToastCoalesceDecision d = BackgroundToastCoalesce.Decide(
                3,
                isGroup: false,
                "Maria",
                "ping",
                "Group has new messages",
                "Has new messages");

            Assert.True(d.Aggregated);
            Assert.Equal("Maria", d.Title);
            Assert.StartsWith("Has new messages", d.Preview);
        }
    }
}
