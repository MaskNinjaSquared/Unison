using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Unison.WhatsAppClient.Io.Messages;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    [Collection(ConnectionStabilityExperimentCollection.Name)]
    public sealed class OutgoingPendingResendTests : IDisposable
    {
        private readonly bool _wasEnabled;

        public OutgoingPendingResendTests()
        {
            _wasEnabled = ConnectionStabilityExperiment.Enabled;
            ConnectionStabilityExperiment.Enabled = false;
        }

        public void Dispose()
        {
            ConnectionStabilityExperiment.Enabled = _wasEnabled;
        }

        [Fact]
        public async Task Drain_resends_sql_pending_text_with_the_same_id()
        {
            var chatState = new ChatStateStore(new ImmediateDispatcher());
            var history = new FakeHistory
            {
                Pending =
                {
                    new PendingOutgoingText
                    {
                        ChatJid = "555@s.whatsapp.net",
                        MessageId = "3EB0PEND",
                        Body = "queued",
                        TimestampUtc = DateTime.UtcNow
                    }
                }
            };
            var host = new FakeHost();
            host.Outcomes.Enqueue(new OutgoingSendAttempt
            {
                Outcome = OutgoingSendAttemptOutcome.Accepted
            });
            var jids = new PassthroughJids();
            var textSend = new OutgoingTextSend(
                host,
                jids,
                _ => { },
                (_, __) => { },
                (_, __, ___) => Task.CompletedTask,
                () => "unused",
                () => DateTime.UtcNow,
                _ => Task.CompletedTask);

            var resend = new OutgoingPendingResend(chatState, history, textSend, jids);
            int settled = await resend.DrainAsync("test");

            Assert.Equal(1, settled);
            Assert.Equal("3EB0PEND", host.Requests[0].MessageId);
            Assert.Equal("queued", host.Requests[0].Text);
        }

        private sealed class ImmediateDispatcher : IDispatcher
        {
            public Task RunAsync(
                Action action,
                string caller = null,
                string callerFile = null)
            {
                action();
                return Task.CompletedTask;
            }
        }

        private sealed class PassthroughJids : IJidResolver
        {
            public Profile Self { get; } = new Profile { Id = "me@s.whatsapp.net" };

            public string GetCanonicalJid(string jid) => jid;

            public string PeekCanonicalJid(string jid) => jid;

            public bool TryGetAlias(string jid, out string alias)
            {
                alias = null;
                return false;
            }

            public bool IsSelfLinked(string jid) => false;
        }

        private sealed class FakeHistory : IHistoryMessageStore
        {
            public List<PendingOutgoingText> Pending { get; } = new List<PendingOutgoingText>();

            public int SchemaVersion => 1;

            public event EventHandler<HistoryMessageChunkEventArgs> ChunkPersisted
            {
                add { }
                remove { }
            }

            public Task<IReadOnlyList<PendingOutgoingText>> ListPendingOutgoingTextsAsync(
                int limit = 200) =>
                Task.FromResult<IReadOnlyList<PendingOutgoingText>>(Pending);

            public Task InitializeAsync() => Task.CompletedTask;
            public void InterruptOpenReads() { }
            public Task UpsertManyAsync(IReadOnlyList<HistoryMessage> rows) => Task.CompletedTask;
            public Task<HistoryWriteBatchResult> PersistWriteBatchAsync(HistoryMessageWriteBatch batch) =>
                Task.FromResult(new HistoryWriteBatchResult());
            public Task UpsertLiveMessagesAsync(string chatJid, IReadOnlyList<ChatMessage> messages) =>
                Task.CompletedTask;
            public Task UpsertReactionsAsync(IReadOnlyList<HistoryMessageReaction> reactions) =>
                Task.CompletedTask;
            public Task UpsertPinsAsync(IReadOnlyList<HistoryMessagePinUpdate> pins) =>
                Task.CompletedTask;
            public Task<HistoryMessage> GetAsync(string chatJid, string messageId) =>
                Task.FromResult<HistoryMessage>(null);
            public Task<byte[]> GetMessageSecretAsync(string messageId) =>
                Task.FromResult<byte[]>(null);
            public Task<IReadOnlyList<HistoryMessage>> GetForChatAsync(
                string chatJid, int limit = 100, DateTime? beforeUtc = null, string beforeMessageId = null) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<HistoryMessage>> GetForChatKeysAsync(
                IReadOnlyList<string> chatJids, int limit = 100, DateTime? beforeUtc = null, string beforeMessageId = null) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<HistoryMessage>> GetTimelineExtrasForChatKeysAsync(
                IReadOnlyList<string> chatJids, int maxPinned = 3) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<HistoryMessage>> SearchMessagesInChatKeysAsync(
                IReadOnlyList<string> chatJids, string query, int limit = 200) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<HistoryMessage>> SearchMessagesInChatAsync(
                string chatJid, string query, int limit = 200) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<ChatMessageDayMarker>> ListMessageDayMarkersForChatKeysAsync(
                IReadOnlyList<string> chatJids, int limit = 400) =>
                Task.FromResult<IReadOnlyList<ChatMessageDayMarker>>(Array.Empty<ChatMessageDayMarker>());
            public Task<IReadOnlyList<HistoryMessage>> GetMediaForChatAsync(string chatJid, int limit = 400) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<HistoryMessage>> GetNewestPerChatAsync(IReadOnlyList<string> chatJids = null) =>
                Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
            public Task<IReadOnlyList<HistoryMessageReaction>> GetReactionsForMessageAsync(
                string chatJid, string messageId) =>
                Task.FromResult<IReadOnlyList<HistoryMessageReaction>>(Array.Empty<HistoryMessageReaction>());
            public Task<IReadOnlyList<HistoryMessageReaction>> GetReactionsForMessageAsync(
                IReadOnlyList<string> chatJids, string messageId) =>
                Task.FromResult<IReadOnlyList<HistoryMessageReaction>>(Array.Empty<HistoryMessageReaction>());
            public Task<int> CountAsync(string syncId = null) => Task.FromResult(0);
            public Task ClearAsync(string reason = null) => Task.CompletedTask;
            public Task<int> DeleteForChatKeysAsync(IReadOnlyList<string> chatJids) => Task.FromResult(0);
            public Task<int> DeleteMessageAsync(IReadOnlyList<string> chatJids, string messageId) =>
                Task.FromResult(0);
            public Task<IReadOnlyList<CachedMediaEntry>> ListCachedMediaAsync() =>
                Task.FromResult<IReadOnlyList<CachedMediaEntry>>(Array.Empty<CachedMediaEntry>());
            public Task MarkMediaDeletedAsync(IReadOnlyList<CachedMediaEntry> entries) => Task.CompletedTask;
            public Task<bool> IsMediaDeletedAsync(string chatJid, string messageId) => Task.FromResult(false);
            public Task MarkInboundReadAsync(IReadOnlyList<string> chatJids) => Task.CompletedTask;
            public Task<int> PromoteOutgoingSendStatesAsync(
                IReadOnlyList<KeyValuePair<string, MessageSendState>> states) => Task.FromResult(0);
        }

        private sealed class FakeHost : IOutgoingMessageHost
        {
            public Queue<OutgoingSendAttempt> Outcomes { get; } = new Queue<OutgoingSendAttempt>();
            public List<OutgoingTextAttempt> Requests { get; } = new List<OutgoingTextAttempt>();

            public Task EnsureConnectedAsync() => throw new NotSupportedException();
            public Task SendImageAsync(string jid, byte[] imageBytes, string caption, string messageId) =>
                throw new NotSupportedException();
            public Task SendAudioAsync(string jid, OutgoingAudio audio, string messageId) =>
                throw new NotSupportedException();
            public Task SendDocumentAsync(string jid, OutgoingDocument document, string messageId) =>
                throw new NotSupportedException();
            public Task PersistLiveAsync(string chatJid, ChatMessage message) => Task.CompletedTask;
            public void QueueForPersist(string chatJid, ChatMessage message) { }
            public Task<OutgoingSendAttempt> TrySendTextOnceAsync(OutgoingTextAttempt request)
            {
                Requests.Add(request);
                return Task.FromResult(Outcomes.Dequeue());
            }
            public void InvalidateTransport(OutgoingSendAttempt attempt, string reason) { }
            public void RecordSendAttempt(string messageId) { }
            public void RecordSendSuccess(string messageId) { }
            public void RecordSendFailure(string messageId, Exception error) { }
            public void RecordSendParked(string messageId, Exception error) { }
            public void ReportError(Exception error) { }
        }
    }
}
