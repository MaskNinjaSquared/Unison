using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Baileys.Crypto;
using Unison.Core.Tests.Persistence;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    /// <summary>Signal keys under a temp local folder; each "restart" is a new store on the same folder.</summary>
    [Collection(TempAppData.Collection)]
    public sealed class FileKeyStoreTests : IDisposable
    {
        private const string Contact = "5511988887777@s.whatsapp.net";
        private const string ContactDevice = "5511988887777:2@s.whatsapp.net";
        private const string Group = "120363000000000000@g.us";

        private readonly TempAppData _paths = new TempAppData();
        private readonly RecordingRuntimeDiagnostics _diagnostics = new RecordingRuntimeDiagnostics();

        public void Dispose() => _paths.Dispose();

        private string Root => Path.Combine(_paths.LocalFolderPath, "SignalKeys");

        private async Task<FileKeyStore> OpenAsync()
        {
            var store = new FileKeyStore(_paths, _diagnostics);
            await store.InitializeAsync();
            return store;
        }

        private static byte[] Bytes(byte seed, int length = 32) =>
            Enumerable.Range(0, length).Select(i => (byte)(seed + i)).ToArray();

        private static PreKeyData PreKey(int id) =>
            new PreKeyData { Id = id, KeyPair = new KeyPair(Bytes((byte)id), Bytes((byte)(id + 100))) };

        private IEnumerable<string> TempFiles() =>
            Directory.Exists(Root)
                ? Directory.GetFiles(Root, "*.tmp", SearchOption.AllDirectories)
                : Enumerable.Empty<string>();

        [Fact]
        public async Task Fresh_store_creates_the_folder_tree()
        {
            await OpenAsync();

            foreach (string folder in new[] { "sessions", "prekeys", "sender-keys", "tctokens", "app-state-sync-keys", "app-state-sync-state" })
            {
                Assert.True(Directory.Exists(Path.Combine(Root, folder)), folder);
            }
        }

        [Fact]
        public async Task Session_loads_back_after_restart()
        {
            var store = await OpenAsync();
            await store.SetSessionAsync(ContactDevice, Bytes(1));

            var reopened = await OpenAsync();

            Assert.True(reopened.HasSession(ContactDevice));
            Assert.Equal(Bytes(1), await reopened.GetSessionAsync(ContactDevice));
            Assert.Empty(TempFiles());
        }

        [Fact]
        public async Task Overwritten_session_keeps_only_the_latest_and_no_temp_file()
        {
            var store = await OpenAsync();
            await store.SetSessionAsync(ContactDevice, Bytes(1));
            await store.SetSessionAsync(ContactDevice, Bytes(9));

            var reopened = await OpenAsync();

            Assert.Equal(Bytes(9), await reopened.GetSessionAsync(ContactDevice));
            Assert.Single(Directory.GetFiles(Path.Combine(Root, "sessions")));
            Assert.Empty(TempFiles());
        }

        [Fact]
        public async Task Session_file_is_utf8_without_bom()
        {
            var store = await OpenAsync();
            await store.SetSessionAsync(ContactDevice, Bytes(1));

            byte[] raw = File.ReadAllBytes(Directory.GetFiles(Path.Combine(Root, "sessions")).Single());

            Assert.Equal((byte)'{', raw[0]);
        }

        [Fact]
        public async Task Removed_session_does_not_come_back()
        {
            var store = await OpenAsync();
            await store.SetSessionAsync(ContactDevice, Bytes(1));
            await store.RemoveSessionAsync(ContactDevice);

            var reopened = await OpenAsync();

            Assert.False(reopened.HasSession(ContactDevice));
        }

        [Fact]
        public async Task Prekey_batch_and_removal_survive_restart_and_fold_into_the_snapshot()
        {
            var store = await OpenAsync();
            await store.SetPreKeysAsync(new[] { PreKey(1), PreKey(2), PreKey(3) });
            await store.RemovePreKeyAsync(2);
            Assert.True(File.Exists(Path.Combine(Root, "prekeys-delta.jsonl")));

            var reopened = await OpenAsync();

            Dictionary<int, PreKeyData> keys = await reopened.GetAllPreKeysAsync();
            Assert.Equal(new[] { 1, 3 }, keys.Keys.OrderBy(id => id));
            Assert.Equal(Bytes(3), keys[3].KeyPair.Private);
            Assert.Equal(Bytes(103), keys[3].KeyPair.Public);
            Assert.True(File.Exists(Path.Combine(Root, "prekeys-cache.json")));
            Assert.False(File.Exists(Path.Combine(Root, "prekeys-delta.jsonl")));
        }

        [Fact]
        public async Task Account_loads_back_after_restart()
        {
            var store = await OpenAsync();
            await store.SetAccountAsync(new AccountInfo
            {
                Details = Bytes(10),
                AccountSignatureKey = Bytes(20),
                AccountSignature = Bytes(30, 64),
                DeviceSignature = Bytes(40, 64)
            });

            AccountInfo account = await (await OpenAsync()).GetAccountAsync();

            Assert.NotNull(account);
            Assert.Equal(Bytes(10), account.Details);
            Assert.Equal(Bytes(20), account.AccountSignatureKey);
            Assert.Equal(Bytes(30, 64), account.AccountSignature);
            Assert.Equal(Bytes(40, 64), account.DeviceSignature);
        }

        [Fact]
        public async Task Sender_key_loads_back_after_restart()
        {
            var store = await OpenAsync();
            await store.SetSenderKeyAsync(Group, ContactDevice, Bytes(5));

            var reopened = await OpenAsync();

            Assert.Equal(Bytes(5), await reopened.GetSenderKeyAsync(Group, ContactDevice));
        }

        [Fact]
        public async Task Tc_token_loads_back_after_its_delta_is_flushed()
        {
            var store = await OpenAsync();
            await store.SetTcTokenAsync(ContactDevice, new TcTokenData { Token = Bytes(7), Timestamp = 1700000000 });
            string delta = Path.Combine(Root, "tctokens-delta.jsonl");
            for (int i = 0; i < 40 && !File.Exists(delta); i++)
            {
                await Task.Delay(50);
            }

            TcTokenData token = await (await OpenAsync()).GetTcTokenAsync(Contact);

            Assert.NotNull(token);
            Assert.Equal(Bytes(7), token.Token);
            Assert.Equal(1700000000, token.Timestamp);
        }

        [Fact]
        public async Task App_state_collection_loads_back_after_restart()
        {
            var store = await OpenAsync();
            await store.SetAppStateCollectionStateAsync("regular", new AppStateCollectionState
            {
                Name = "regular",
                Version = 42,
                Hash = Bytes(1, 128),
                IndexValueMap = new Dictionary<string, byte[]> { ["aW5kZXg="] = Bytes(50) }
            });

            AppStateCollectionState state = await (await OpenAsync()).GetAppStateCollectionStateAsync("regular");

            Assert.NotNull(state);
            Assert.Equal(42, state.Version);
            Assert.Equal(Bytes(1, 128), state.Hash);
            Assert.Equal(Bytes(50), state.IndexValueMap["aW5kZXg="]);
        }

        [Fact]
        public async Task Clear_all_wipes_disk_and_leaves_an_empty_tree()
        {
            var store = await OpenAsync();
            await store.SetSessionAsync(ContactDevice, Bytes(1));
            await store.SetPreKeysAsync(new[] { PreKey(1) });

            await store.ClearAllAsync();

            Assert.Empty(Directory.GetFiles(Root, "*", SearchOption.AllDirectories));
            var reopened = await OpenAsync();
            Assert.False(reopened.HasSession(ContactDevice));
            Assert.Empty(await reopened.GetAllPreKeysAsync());
        }

        [Fact]
        public async Task Leftover_temp_file_from_a_killed_write_is_ignored()
        {
            var store = await OpenAsync();
            await store.SetSessionAsync(ContactDevice, Bytes(1));
            string sessionFile = Directory.GetFiles(Path.Combine(Root, "sessions")).Single();
            File.WriteAllText(sessionFile + ".tmp", "{\"trunc", new UTF8Encoding(false));

            var reopened = await OpenAsync();

            Assert.Equal(Bytes(1), await reopened.GetSessionAsync(ContactDevice));
            Assert.Equal(new[] { ContactDevice }, await reopened.GetAllSessionJidsAsync());
        }
    }
}
