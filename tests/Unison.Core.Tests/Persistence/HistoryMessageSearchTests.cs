using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>In-chat search and jump-to-day reads over a real temp <c>unison.db</c>.</summary>
    [Collection(TempAppData.Collection)]
    public sealed class HistoryMessageSearchTests : IDisposable
    {
        private const string Pn = "5511999999999@s.whatsapp.net";
        private const string Lid = "123456789@lid";
        private const string Other = "5511888888888@s.whatsapp.net";

        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task Search_is_case_insensitive_newest_first_and_skips_revoked()
        {
            DateTime t0 = DateTime.UtcNow.AddHours(-3);
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                Row(Pn, "old", "Hello world", t0),
                Row(Pn, "new", "say HELLO again", t0.AddMinutes(10)),
                Row(Pn, "gone", "hello revoked", t0.AddMinutes(20), revoked: true),
                Row(Pn, "miss", "nothing here", t0.AddMinutes(30)),
                Row(Other, "elsewhere", "hello other chat", t0.AddMinutes(40)),
            });

            var hits = await store.SearchMessagesInChatAsync(Pn, "  hello ");

            Assert.Equal(new[] { "new", "old" }, hits.Select(h => h.MessageId).ToArray());
        }

        [Fact]
        public async Task Search_treats_like_wildcards_as_literal_text()
        {
            DateTime t0 = DateTime.UtcNow.AddHours(-1);
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                Row(Pn, "pct", "100% sure", t0),
                Row(Pn, "us", "a_b", t0.AddMinutes(1)),
                Row(Pn, "x", "axb", t0.AddMinutes(2)),
                Row(Pn, "bs", @"C:\temp", t0.AddMinutes(3)),
            });

            Assert.Equal("pct", Assert.Single(await store.SearchMessagesInChatAsync(Pn, "%")).MessageId);
            Assert.Equal("us", Assert.Single(await store.SearchMessagesInChatAsync(Pn, "a_b")).MessageId);
            Assert.Equal("bs", Assert.Single(await store.SearchMessagesInChatAsync(Pn, @"\")).MessageId);
        }

        [Fact]
        public async Task Search_blank_query_or_no_keys_returns_nothing_and_limit_applies()
        {
            DateTime t0 = DateTime.UtcNow.AddHours(-1);
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                Row(Pn, "a", "match one", t0),
                Row(Pn, "b", "match two", t0.AddMinutes(1)),
                Row(Pn, "c", "match three", t0.AddMinutes(2)),
            });

            Assert.Empty(await store.SearchMessagesInChatAsync(Pn, "   "));
            Assert.Empty(await store.SearchMessagesInChatKeysAsync(new string[0], "match"));
            var limited = await store.SearchMessagesInChatAsync(Pn, "match", limit: 2);
            Assert.Equal(new[] { "c", "b" }, limited.Select(h => h.MessageId).ToArray());
        }

        [Fact]
        public async Task Search_spans_every_alias_key_of_the_chat()
        {
            DateTime t0 = DateTime.UtcNow.AddHours(-1);
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                Row(Pn, "pn1", "ping", t0),
                Row(Lid, "lid1", "ping", t0.AddMinutes(5)),
            });

            var hits = await store.SearchMessagesInChatKeysAsync(new[] { Pn, Lid }, "ping");

            Assert.Equal(new[] { "lid1", "pn1" }, hits.Select(h => h.MessageId).ToArray());
        }

        [Fact]
        public async Task Day_markers_keep_the_oldest_message_per_local_day_newest_day_first()
        {
            DateTime day1 = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            DateTime day2 = new DateTime(2026, 3, 11, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var store = new HistoryMessageStore(_paths);
            await store.UpsertManyAsync(new[]
            {
                Row(Pn, "d1-late", "x", day1.AddHours(1)),
                Row(Pn, "d1-first", "x", day1),
                Row(Pn, "d2-late", "x", day2.AddHours(2)),
                Row(Lid, "d2-first", "x", day2),
                Row(Pn, "revoked", "x", day2.AddHours(-1), revoked: true),
            });

            IReadOnlyList<ChatMessageDayMarker> markers =
                await store.ListMessageDayMarkersForChatKeysAsync(new[] { Pn, Lid });

            Assert.Equal(2, markers.Count);
            Assert.Equal(new DateTime(2026, 3, 11), markers[0].DayLocalDate);
            Assert.Equal("d2-first", markers[0].FirstMessageId);
            Assert.Equal(new DateTime(2026, 3, 10), markers[1].DayLocalDate);
            Assert.Equal("d1-first", markers[1].FirstMessageId);
        }

        private static HistoryMessage Row(
            string chat,
            string id,
            string body,
            DateTime timestampUtc,
            bool revoked = false)
        {
            return new HistoryMessage
            {
                ChatJid = chat,
                MessageId = id,
                Body = body,
                TimestampUtc = timestampUtc,
                IsRevoked = revoked,
            };
        }
    }
}
