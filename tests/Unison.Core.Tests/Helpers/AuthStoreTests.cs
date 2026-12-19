using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Unison.Baileys.Client;
using Unison.Core.Tests.Persistence;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    /// <summary>Credentials in a fake host slot; sender-key memory in a temp local folder.</summary>
    [Collection(TempAppData.Collection)]
    public sealed class AuthStoreTests : IDisposable
    {
        private const string Me = "5511999999999:3@s.whatsapp.net";
        private const string Group = "120363000000000000@g.us";

        private readonly TempAppData _paths = new TempAppData();
        private readonly MemorySlot _slot = new MemorySlot();

        public void Dispose() => _paths.Dispose();

        private AuthStore NewStore() => new AuthStore(_slot, _paths);

        private string SenderKeyMemoryPath => Path.Combine(_paths.LocalFolderPath, "sender-key-memory.json");

        private static AuthState Registered()
        {
            AuthState state = AuthState.Create();
            state.Registered = true;
            state.Me = new UserInfo { Id = Me, Name = "Ana" };
            return state;
        }

        [Fact]
        public async Task Saved_account_loads_back_in_a_new_store()
        {
            AuthState saved = Registered();
            await NewStore().SaveAsync(saved);

            AuthState loaded = await NewStore().LoadAsync();

            Assert.NotNull(loaded);
            Assert.True(loaded.Registered);
            Assert.Equal(saved.NoiseKey.Private, loaded.NoiseKey.Private);
            Assert.Equal(saved.SignedIdentityKey.Public, loaded.SignedIdentityKey.Public);
            Assert.Equal(saved.SignedPreKey.Signature, loaded.SignedPreKey.Signature);
            Assert.Equal(saved.RegistrationId, loaded.RegistrationId);
            Assert.Equal(Me, loaded.Me.Id);
            Assert.Equal("5511999999999", loaded.Me.Phone);
            Assert.True(NewStore().HasSavedState());
        }

        [Fact]
        public async Task Saved_json_keeps_the_fields_the_background_task_peeks()
        {
            await NewStore().SaveAsync(Registered());

            JObject json = JObject.Parse(_slot.Value);

            Assert.True((bool)json["Registered"]);
            Assert.Equal(Me, (string)json["MeId"]);
            Assert.False(string.IsNullOrEmpty((string)json["NoiseKeyPrivate"]));
        }

        [Fact]
        public async Task Unreadable_credentials_are_not_overwritten_by_an_unregistered_state()
        {
            _slot.Value = "{not json";
            var store = NewStore();

            Assert.Null(await store.LoadAsync());
            await store.SaveAsync(AuthState.Create());

            Assert.Equal("{not json", _slot.Value);
        }

        [Fact]
        public async Task Unreachable_slot_blocks_an_unregistered_save_but_not_a_new_pairing()
        {
            _slot.Value = "{\"Registered\":true}";
            _slot.ThrowOnRead = true;
            var store = NewStore();

            Assert.Null(await store.LoadAsync());
            _slot.ThrowOnRead = false;
            await store.SaveAsync(AuthState.Create());
            Assert.Equal("{\"Registered\":true}", _slot.Value);

            await store.SaveAsync(Registered());
            Assert.Contains("NoiseKeyPrivate", _slot.Value);
        }

        [Fact]
        public async Task No_saved_account_allows_saving_a_fresh_state()
        {
            var store = NewStore();

            Assert.Null(await store.LoadAsync());
            await store.SaveAsync(AuthState.Create());

            Assert.NotNull(_slot.Value);
        }

        [Fact]
        public async Task Incomplete_state_is_not_saved()
        {
            AuthState state = Registered();
            state.SignedPreKey.Signature = null;

            await NewStore().SaveAsync(state);

            Assert.Null(_slot.Value);
        }

        [Fact]
        public async Task Sender_key_memory_lives_in_its_own_file()
        {
            AuthState state = Registered();
            state.SenderKeyMemory[Group] = new List<string> { Me };
            await NewStore().SaveAsync(state);

            AuthState loaded = await NewStore().LoadAsync();

            Assert.True(File.Exists(SenderKeyMemoryPath));
            Assert.DoesNotContain(Group, _slot.Value);
            Assert.Equal(new[] { Me }, loaded.SenderKeyMemory[Group]);
        }

        [Fact]
        public async Task Inline_sender_key_memory_from_old_installs_moves_to_the_file()
        {
            await NewStore().SaveAsync(Registered());
            JObject json = JObject.Parse(_slot.Value);
            json["SenderKeyMemory"] = new JObject { [Group] = new JArray(Me) };
            _slot.Value = json.ToString();
            File.Delete(SenderKeyMemoryPath);

            AuthState loaded = await NewStore().LoadAsync();

            Assert.Equal(new[] { Me }, loaded.SenderKeyMemory[Group]);
            Assert.Contains(Group, File.ReadAllText(SenderKeyMemoryPath));
        }

        [Fact]
        public async Task Clear_removes_credentials_and_sender_key_memory()
        {
            AuthState state = Registered();
            state.SenderKeyMemory[Group] = new List<string> { Me };
            var store = NewStore();
            await store.SaveAsync(state);

            await store.ClearAsync();

            Assert.False(store.HasSavedState());
            Assert.False(File.Exists(SenderKeyMemoryPath));
            Assert.Null(await NewStore().LoadAsync());
        }

        private sealed class MemorySlot : IAuthCredentialSlot
        {
            public string Value { get; set; }

            public bool ThrowOnRead { get; set; }

            public bool HasValue
            {
                get
                {
                    if (ThrowOnRead)
                    {
                        throw new InvalidOperationException("settings unavailable");
                    }

                    return Value != null;
                }
            }

            public string Read()
            {
                if (ThrowOnRead)
                {
                    throw new InvalidOperationException("settings unavailable");
                }

                return Value;
            }

            public void Write(string value) => Value = value;

            public void Clear() => Value = null;
        }
    }
}
