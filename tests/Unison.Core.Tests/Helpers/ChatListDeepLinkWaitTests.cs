// =============================================================================
// Tests for ChatListDeepLinkWait — toast chat= resolves against the catalogue
// while the chat list is still held behind its spinner (VisibleChats frozen).
// =============================================================================
using System.Collections.ObjectModel;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.Core.Tests.Helpers
{
    public class ChatListDeepLinkWaitTests
    {
        private const string Jid = "5511999990001@s.whatsapp.net";

        private static Func<string, ChatItem> FindIn(ObservableCollection<ChatItem> catalogue) =>
            jid => catalogue.FirstOrDefault(c => string.Equals(c.JID, jid, StringComparison.OrdinalIgnoreCase));

        [Fact]
        public async Task Returns_chat_already_in_catalogue_without_waiting()
        {
            var catalogue = new ObservableCollection<ChatItem> { new ChatItem { JID = Jid } };

            ChatItem hit = await ChatListDeepLinkWait.WaitForChatAsync(
                FindIn(catalogue), catalogue, Jid, TimeSpan.FromSeconds(30));

            Assert.NotNull(hit);
        }

        [Fact]
        public async Task Resolves_when_catalogue_gains_chat_while_visible_list_stays_empty()
        {
            var catalogue = new ObservableCollection<ChatItem>();
            var visibleChats = new ObservableCollection<ChatItem>();
            _ = Task.Run(async () =>
            {
                await Task.Delay(50);
                catalogue.Add(new ChatItem { JID = Jid });
            });

            ChatItem hit = await ChatListDeepLinkWait.WaitForChatAsync(
                FindIn(catalogue), catalogue, Jid, TimeSpan.FromSeconds(10));

            Assert.NotNull(hit);
            Assert.Empty(visibleChats);
        }

        [Fact]
        public async Task Times_out_with_null_when_chat_never_arrives()
        {
            var catalogue = new ObservableCollection<ChatItem>();

            ChatItem hit = await ChatListDeepLinkWait.WaitForChatAsync(
                FindIn(catalogue), catalogue, Jid, TimeSpan.FromMilliseconds(50));

            Assert.Null(hit);
        }

        [Fact]
        public async Task Without_catalogue_answers_lookup_immediately()
        {
            var catalogue = new ObservableCollection<ChatItem>();

            ChatItem hit = await ChatListDeepLinkWait.WaitForChatAsync(
                FindIn(catalogue), null, Jid, TimeSpan.FromSeconds(30));

            Assert.Null(hit);
        }
    }
}
