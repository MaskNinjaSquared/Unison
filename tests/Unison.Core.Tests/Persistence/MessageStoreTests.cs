using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Unison.Core.Constants;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>The JSON message store over a throwaway LocalFolder.</summary>
    [Collection(TempAppData.Collection)]
    public sealed class MessageStoreTests : IDisposable
    {
        private const string Chat = "5511999999999@s.whatsapp.net";
        private const string OtherChat = "5511888888888@s.whatsapp.net";

        private readonly TempAppData _paths = new TempAppData();
        private readonly MemoryLocalSettings _settings = new MemoryLocalSettings();
        private readonly RecordingRuntimeDiagnostics _diagnostics = new RecordingRuntimeDiagnostics();

        public void Dispose() => _paths.Dispose();

        private MessageStore NewStore(Func<string> selfName = null) =>
            new MessageStore(_paths, _settings, _diagnostics, null, selfName);

        private string EpochRoot =>
            Path.Combine(
                _paths.LocalFolderPath,
                "MessageStore",
                _settings.Get<string>(LocalSettingsConstants.MessageStoreSyncId));

        private static ChatMessage Message(string id, int minute, string content = "hi") =>
            new ChatMessage
            {
                Id = id,
                Content = content,
                Timestamp = new DateTime(2026, 1, 1, 12, minute, 0, DateTimeKind.Utc)
            };

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++)
            {
                await Task.Delay(50);
            }

            Assert.True(condition());
        }

        [Fact]
        public async Task Init_creates_epoch_folders_under_local_folder()
        {
            await NewStore().InitializeAsync();

            string syncId = _settings.Get<string>(LocalSettingsConstants.MessageStoreSyncId);
            Assert.False(string.IsNullOrWhiteSpace(syncId));
            Assert.True(Directory.Exists(Path.Combine(EpochRoot, "Messages")));
            Assert.True(Directory.Exists(Path.Combine(EpochRoot, "Outbox")));
        }

        [Fact]
        public async Task Messages_survive_a_new_store_upserted_and_ordered()
        {
            var store = NewStore();
            await store.SaveMessagesAsync(Chat, new[] { Message("b", 2), Message("a", 1) });
            await store.SaveMessageAsync(Chat, Message("a", 1, "edited"));

            List<ChatMessage> loaded = await NewStore().LoadMessagesAsync(Chat);

            Assert.Equal(new[] { "a", "b" }, loaded.Select(m => m.Id));
            Assert.Equal("edited", loaded[0].Content);
            Assert.Empty(await NewStore().LoadMessagesAsync(OtherChat));
        }

        [Fact]
        public async Task Message_file_is_written_without_bom_and_temp_is_removed()
        {
            await NewStore().SaveMessagesAsync(Chat, new[] { Message("a", 1) });

            string main = Path.Combine(EpochRoot, "Messages", Chat + ".json");
            Assert.Equal((byte)'[', File.ReadAllBytes(main)[0]);
            Assert.False(File.Exists(main + ".tmp"));
        }

        [Fact]
        public async Task Unreadable_message_file_falls_back_to_backup()
        {
            await NewStore().SaveMessagesAsync(Chat, new[] { Message("a", 1), Message("b", 2) });
            string main = Path.Combine(EpochRoot, "Messages", Chat + ".json");
            File.Copy(main, main + ".bak", true);
            File.WriteAllText(main, "{not json");

            List<ChatMessage> loaded = await NewStore().LoadMessagesAsync(Chat);

            Assert.Equal(new[] { "a", "b" }, loaded.Select(m => m.Id));
        }

        [Fact]
        public async Task Chats_survive_and_second_save_keeps_previous_as_backup()
        {
            var store = NewStore();
            await store.SaveChatsAsync(new[] { new ChatItem { JID = Chat, Name = "Ana" } });
            await store.SaveChatsAsync(new[]
            {
                new ChatItem { JID = Chat, Name = "Ana" },
                new ChatItem { JID = OtherChat, Name = "Bia" }
            });

            List<ChatItem> loaded = await NewStore().LoadChatsAsync();

            Assert.Equal(2, loaded.Count);
            Assert.Contains("Ana", File.ReadAllText(Path.Combine(EpochRoot, "chats.bak.json")));
            Assert.False(File.Exists(Path.Combine(EpochRoot, "chats.tmp.json")));
        }

        [Fact]
        public async Task Empty_chats_file_is_restored_from_backup()
        {
            var store = NewStore();
            await store.SaveChatsAsync(new[] { new ChatItem { JID = Chat, Name = "Ana" } });
            await store.SaveChatsAsync(new[] { new ChatItem { JID = Chat, Name = "Ana" } });
            File.WriteAllText(Path.Combine(EpochRoot, "chats.json"), string.Empty);

            List<ChatItem> loaded = await NewStore().LoadChatsAsync();

            Assert.Single(loaded);
            Assert.True(new FileInfo(Path.Combine(EpochRoot, "chats.json")).Length > 0);
        }

        [Fact]
        public async Task Outbox_items_are_per_chat_and_removable()
        {
            var store = NewStore();
            await store.SavePendingOutgoingAsync(Chat, Message("out-1", 1));
            await store.SavePendingOutgoingAsync(OtherChat, Message("out-2", 2));

            var reopened = NewStore();
            Assert.Equal(new[] { "out-1" }, (await reopened.LoadPendingOutgoingForChatAsync(Chat)).Select(m => m.Id));

            await reopened.RemovePendingOutgoingAsync(new[] { "out-1" });

            Assert.Empty(await NewStore().LoadPendingOutgoingForChatAsync(Chat));
            Assert.Single(await NewStore().LoadPendingOutgoingForChatAsync(OtherChat));
        }

        [Fact]
        public async Task Incoming_journal_appends_dedupes_and_compacts()
        {
            var store = NewStore();
            store.QueuePendingIncoming(Chat, new[] { Message("in-1", 1), Message("in-2", 2) });
            await store.FlushPendingIncomingJournalAsync();
            store.QueuePendingIncoming(Chat, new[] { Message("in-1", 1, "again") });
            await store.FlushPendingIncomingJournalAsync();

            List<PendingIncomingRecord> pending = await NewStore().LoadPendingIncomingAsync();
            Assert.Equal(2, pending.Count);

            await store.RemovePendingIncomingAsync(new[] { "in-1" });
            Assert.Equal(new[] { "in-2" }, (await NewStore().LoadPendingIncomingAsync()).Select(r => r.Message.Id));

            await store.RemovePendingIncomingAsync(new[] { "in-2" });
            Assert.False(File.Exists(Path.Combine(EpochRoot, "incoming_pending.jsonl")));
        }

        [Fact]
        public async Task Chats_wipe_rotates_epoch_keeps_identity_sidecars_and_deletes_old_tree()
        {
            var store = NewStore();
            await store.SaveMessagesAsync(Chat, new[] { Message("a", 1) });
            await store.SaveContactNamesAsync(new Dictionary<string, string> { { Chat, "Ana" } }, new[] { Chat });
            await store.SaveJidAliasesAsync(new Dictionary<string, string> { { "1@lid", Chat } }, new[] { Chat });
            string oldRoot = EpochRoot;

            await store.WipeChatsAndMessagesAsync();

            Assert.NotEqual(oldRoot, EpochRoot);
            Assert.Empty(await store.LoadMessagesAsync(Chat));
            Assert.Equal("Ana", (await NewStore().LoadContactNamesAsync())[Chat]);
            Assert.Equal(Chat, (await NewStore().LoadJidAliasesAsync())["1@lid"]);
            Assert.True(_settings.Get<bool>(LocalSettingsConstants.MessageStoreForceHistoryRepair));
            await WaitUntilAsync(() => !Directory.Exists(oldRoot));
        }

        [Fact]
        public async Task Full_wipe_drops_identity_sidecars()
        {
            var store = NewStore();
            await store.SaveContactNamesAsync(new Dictionary<string, string> { { Chat, "Ana" } }, new[] { Chat });

            await store.WipeAllDataAsync();

            Assert.Empty(await NewStore().LoadContactNamesAsync());
        }

        [Fact]
        public async Task Legacy_root_store_arms_repair_and_is_deleted()
        {
            string legacyMessages = Path.Combine(_paths.LocalFolderPath, "Messages");
            Directory.CreateDirectory(legacyMessages);
            File.WriteAllText(Path.Combine(legacyMessages, Chat + ".json"), "[]");
            File.WriteAllText(Path.Combine(_paths.LocalFolderPath, "chats.json"), "[]");

            await NewStore().InitializeAsync();

            Assert.True(_settings.Get<bool>(LocalSettingsConstants.MessageStoreForceHistoryRepair));
            await WaitUntilAsync(() =>
                !Directory.Exists(legacyMessages) &&
                !File.Exists(Path.Combine(_paths.LocalFolderPath, "chats.json")));
        }

        [Fact]
        public async Task Orphan_epoch_folders_are_cleaned_but_current_is_kept()
        {
            await NewStore().InitializeAsync();
            string orphan = Path.Combine(_paths.LocalFolderPath, "MessageStore", "deadbeef");
            Directory.CreateDirectory(orphan);

            await NewStore().InitializeAsync();

            await WaitUntilAsync(() => !Directory.Exists(orphan));
            Assert.True(Directory.Exists(EpochRoot));
        }

        [Fact]
        public async Task Recovered_chats_use_injected_self_name_for_own_messages()
        {
            const string group = "120363000000000000@g.us";
            var mine = Message("a", 1, "sent");
            mine.IsFromMe = true;
            await NewStore().SaveMessagesAsync(group, new[] { mine });

            List<ChatItem> recovered = await NewStore(() => "Eu").RecoverChatsFromMessageFilesAsync();

            ChatItem chat = Assert.Single(recovered);
            Assert.Equal(group, chat.JID);
            Assert.Equal("Eu: ", chat.LastMessageAuthor);
        }

        [Fact]
        public async Task Journal_and_sidecars_are_utf8_without_bom()
        {
            var store = NewStore();
            store.QueuePendingIncoming(Chat, new[] { Message("in-1", 1, "ção") });
            await store.FlushPendingIncomingJournalAsync();
            await store.SaveContactNamesAsync(new Dictionary<string, string> { { Chat, "João" } }, new[] { Chat });

            byte[] journal = File.ReadAllBytes(Path.Combine(EpochRoot, "incoming_pending.jsonl"));
            byte[] names = File.ReadAllBytes(Path.Combine(EpochRoot, "contact_names.json"));
            Assert.Equal((byte)'{', journal[0]);
            Assert.Equal((byte)'{', names[0]);
            Assert.Contains("João", Encoding.UTF8.GetString(names));
        }
    }
}
