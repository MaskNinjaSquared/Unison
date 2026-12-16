using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Core.Tests.Persistence;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class ChatOpenMetadataProbeTests
    {
        [Fact]
        public void Write_null_chat_is_a_no_op()
        {
            var diagnostics = new RecordingRuntimeDiagnostics();
            var probe = new ChatOpenMetadataProbe(diagnostics, new StubPreviewStore(null));

            probe.Write(null);

            Assert.Empty(diagnostics.Events);
        }

        [Fact]
        public async Task Write_emits_meta_ram_then_meta_sql()
        {
            var diagnostics = new RecordingRuntimeDiagnostics();
            var probe = new ChatOpenMetadataProbe(diagnostics, new StubPreviewStore(null));
            var chat = new ChatItem
            {
                JID = "5511999999999@s.whatsapp.net",
                Name = "Ana"
            };

            probe.Write(chat);

            Assert.Contains("meta-ram", diagnostics.Events);
            for (int i = 0; i < 40 && !diagnostics.Events.Contains("meta-sql"); i++)
            {
                await Task.Delay(25);
            }

            Assert.Contains("meta-sql", diagnostics.Events);
        }

        private sealed class StubPreviewStore : IHistoryChatPreviewStore
        {
            private readonly HistoryChatPreview _row;

            public StubPreviewStore(HistoryChatPreview row) => _row = row;

            public int SchemaVersion => 1;

            public event EventHandler<HistoryChatPreviewChunkEventArgs> ChunkPersisted
            {
                add { }
                remove { }
            }

            public Task InitializeAsync() => Task.CompletedTask;

            public Task UpsertManyAsync(IReadOnlyList<HistoryChatPreview> rows, bool notifyChunk = true) =>
                Task.CompletedTask;

            public Task<IReadOnlyList<HistoryChatPreview>> GetAllAsync(string syncId = null) =>
                Task.FromResult<IReadOnlyList<HistoryChatPreview>>(Array.Empty<HistoryChatPreview>());

            public Task<HistoryChatPreview> TryGetAsync(string jid) => Task.FromResult(_row);

            public Task<int> CountAsync(string syncId = null) => Task.FromResult(0);

            public Task ClearAsync(string reason = null) => Task.CompletedTask;

            public Task MarkDeletedAsync(IReadOnlyList<string> jids, DateTime deletedAtUtc) =>
                Task.CompletedTask;

            public Task SetStatusAsync(IReadOnlyList<string> jids, ChatStatus status) =>
                Task.CompletedTask;
        }
    }
}
