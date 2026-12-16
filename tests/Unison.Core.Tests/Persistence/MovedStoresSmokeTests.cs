using System;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Persistence
{
    /// <summary>Each store opens its tables in a fresh unison.db and reads back what it wrote.</summary>
    [Collection(TempAppData.Collection)]
    public sealed class MovedStoresSmokeTests : IDisposable
    {
        private readonly TempAppData _paths = new TempAppData();

        public void Dispose() => _paths.Dispose();

        [Fact]
        public async Task History_migration_state_survives_a_new_store()
        {
            await new HistoryMigrationStore(_paths).MarkSucceededAsync("sync-1", "FULL", 42);

            HistoryMigrationState state = await new HistoryMigrationStore(_paths).GetAsync();

            Assert.Equal(HistoryMigrationStatus.Succeeded, state.Status);
            Assert.Equal("sync-1", state.SyncId);
            Assert.Equal(42, state.ConversationCount);
        }

        [Fact]
        public async Task Person_survives_a_new_store()
        {
            await new PersonStore(_paths).UpsertIfChangedAsync(
                "5511999999999@s.whatsapp.net", "Ana", null, "5511999999999", PersonSource.Observed);

            Person person = await new PersonStore(_paths).GetAsync("5511999999999@s.whatsapp.net");

            Assert.NotNull(person);
            Assert.Equal("Ana", person.Name);
        }

        [Fact]
        public async Task Every_moved_store_opens_its_tables_in_one_database()
        {
            await new HistoryChatPreviewStore(_paths).InitializeAsync();
            await new ChatStore(_paths).InitializeAsync();
            await new HistoryStatusStore(_paths).InitializeAsync();
            await new HistoryMessageStore(_paths).InitializeAsync();
        }
    }
}
