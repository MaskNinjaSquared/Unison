using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// SQLite history messages + per-reactor reactions (<c>history_message</c> / <c>history_message_reaction</c>).
    /// </summary>
    public interface IHistoryMessageStore
    {
        int SchemaVersion { get; }

        Task InitializeAsync();

        /// <summary>
        /// Stops the timeline reader query in flight. Chat open calls this when the user
        /// leaves or opens another chat so the next read is not queued behind the abandoned one.
        /// </summary>
        void InterruptOpenReads();

        Task UpsertManyAsync(IReadOnlyList<HistoryMessage> rows);

        /// <summary>
        /// Persists a history/live write batch. <see cref="HistoryWriteBatchResult.UpsertedCount"/>
        /// counts new/rewritten bodies only (skipped existing under
        /// <see cref="HistoryMessageWriteBatch.PreferDeltaSkipExistingBodies"/> do not count).
        /// <see cref="HistoryWriteBatchResult.ChatJids"/> are chats that got a body write or a
        /// pin/reaction/revoke side effect.
        /// </summary>
        Task<HistoryWriteBatchResult> PersistWriteBatchAsync(HistoryMessageWriteBatch batch);

        /// <summary>Live send/receive/outbox: upsert bodies and replace reactions for those ids.</summary>
        Task UpsertLiveMessagesAsync(string chatJid, IReadOnlyList<ChatMessage> messages);

        /// <summary>
        /// Additive reactor rows, no message bodies (live reaction envelope). An empty emoji removes
        /// that reactor. Needed because a chip-summary bubble cannot carry the rows through
        /// <see cref="UpsertLiveMessagesAsync"/>.
        /// </summary>
        Task UpsertReactionsAsync(IReadOnlyList<HistoryMessageReaction> reactions);

        /// <summary>
        /// Pin/unpin flags on existing <c>history_message</c> rows (live pin envelope or local
        /// long-press). Does not insert missing bodies — only updates rows that already exist.
        /// </summary>
        Task UpsertPinsAsync(IReadOnlyList<HistoryMessagePinUpdate> pins);

        Task<HistoryMessage> GetAsync(string chatJid, string messageId);

        /// <summary>
        /// The <c>messageSecret</c> stored for an original message, or null. Keyed by message id
        /// only: the edit that needs it may route under the other half of a PN/LID pair.
        /// </summary>
        Task<byte[]> GetMessageSecretAsync(string messageId);

        /// <summary>
        /// Newest-first page, returned chronological. When <paramref name="beforeUtc"/> is set,
        /// rows strictly older than that cursor (load-more).
        /// </summary>
        Task<IReadOnlyList<HistoryMessage>> GetForChatAsync(
            string chatJid,
            int limit = 100,
            DateTime? beforeUtc = null,
            string beforeMessageId = null);

        /// <summary>
        /// Same as <see cref="GetForChatAsync"/> but for every SQLite key a conversation may use
        /// (PN / LID / canonical). One query with <c>ChatJid IN (...)</c> instead of N round-trips.
        /// </summary>
        Task<IReadOnlyList<HistoryMessage>> GetForChatKeysAsync(
            IReadOnlyList<string> chatJids,
            int limit = 100,
            DateTime? beforeUtc = null,
            string beforeMessageId = null);

        /// <summary>
        /// Case-insensitive substring search over message bodies across every alias key of a chat,
        /// newest first. Revoked rows are skipped. Blank query → empty. Reactions are not attached.
        /// </summary>
        Task<IReadOnlyList<HistoryMessage>> SearchMessagesInChatKeysAsync(
            IReadOnlyList<string> chatJids,
            string query,
            int limit = 200);

        /// <summary>Single-key convenience over <see cref="SearchMessagesInChatKeysAsync"/>.</summary>
        Task<IReadOnlyList<HistoryMessage>> SearchMessagesInChatAsync(
            string chatJid,
            string query,
            int limit = 200);

        /// <summary>
        /// First message of each local calendar day among the newest <paramref name="limit"/>
        /// stored rows of the chat (all alias keys), newest day first.
        /// </summary>
        Task<IReadOnlyList<ChatMessageDayMarker>> ListMessageDayMarkersForChatKeysAsync(
            IReadOnlyList<string> chatJids,
            int limit = 400);

        /// <summary>
        /// Pins and unsent outgoing rows across every alias key of a chat in one read;
        /// selection follows <c>TimelineExtrasSelector</c>.
        /// </summary>
        Task<IReadOnlyList<HistoryMessage>> GetTimelineExtrasForChatKeysAsync(
            IReadOnlyList<string> chatJids,
            int maxPinned = 3);

        /// <summary>
        /// Media and document rows only (no text / reactions / stickers), newest first.
        /// Feeds the chat-info Media / Files panes, which must not be crowded out by text rows.
        /// </summary>
        Task<IReadOnlyList<HistoryMessage>> GetMediaForChatAsync(string chatJid, int limit = 400);

        /// <summary>
        /// Newest listable row per chat (no reactions). When <paramref name="chatJids"/> is null
        /// or empty, every chat in SQLite is considered — used to repair list previews on startup.
        /// </summary>
        Task<IReadOnlyList<HistoryMessage>> GetNewestPerChatAsync(IReadOnlyList<string> chatJids = null);

        /// <summary>
        /// Full reactor rows for one message (reactions dialog). Uses explicit columns — not <c>SELECT *</c>.
        /// </summary>
        Task<IReadOnlyList<HistoryMessageReaction>> GetReactionsForMessageAsync(
            string chatJid,
            string messageId);

        /// <summary>
        /// Same as the single-key overload, but <paramref name="chatJids"/> covers PN/LID/canonical
        /// twins so a reaction written under one spelling still appears in the dialog.
        /// </summary>
        Task<IReadOnlyList<HistoryMessageReaction>> GetReactionsForMessageAsync(
            IReadOnlyList<string> chatJids,
            string messageId);

        Task<int> CountAsync(string syncId = null);

        Task ClearAsync(string reason = null);

        /// <summary>
        /// Drops every row for the given conversation keys (PN / LID / canonical) and their
        /// reactions. Used when a chat is deleted: the preview tombstone hides the conversation,
        /// this is what stops the messages from being reachable again if it returns.
        /// </summary>
        Task<int> DeleteForChatKeysAsync(IReadOnlyList<string> chatJids);

        /// <summary>
        /// Account-side delete-for-me: remove one message id under every conversation key
        /// (PN / LID / canonical) plus its reaction rows.
        /// </summary>
        Task<int> DeleteMessageAsync(IReadOnlyList<string> chatJids, string messageId);

        /// <summary>Local media still on disk. Rows already marked deleted are omitted.</summary>
        Task<IReadOnlyList<CachedMediaEntry>> ListCachedMediaAsync();

        /// <summary>Sets flag_deleted. Does not remove the conversation row.</summary>
        Task MarkMediaDeletedAsync(IReadOnlyList<CachedMediaEntry> entries);

        /// <summary>True when cache cleanup already marked this message's file deleted.</summary>
        Task<bool> IsMediaDeletedAsync(string chatJid, string messageId);

        /// <summary>
        /// Marks inbound rows for these conversation keys as read (<c>IsRead = 1</c>).
        /// Null / missing column is a no-op after ensure. Avoids a schema migration.
        /// </summary>
        Task MarkInboundReadAsync(IReadOnlyList<string> chatJids);

        /// <summary>
        /// Raises <c>SendState</c> on outgoing rows by message id, in one transaction. Only moves
        /// forward (a late receipt may also lift a failed row). Missing rows are ignored.
        /// </summary>
        /// <returns>Rows changed.</returns>
        Task<int> PromoteOutgoingSendStatesAsync(IReadOnlyList<KeyValuePair<string, MessageSendState>> states);

        /// <summary>
        /// From-me text rows still on <see cref="MessageSendState.Pending"/>, oldest first.
        /// Used by the reconnect outbox drain.
        /// </summary>
        Task<IReadOnlyList<PendingOutgoingText>> ListPendingOutgoingTextsAsync(int limit = 200);

        event EventHandler<HistoryMessageChunkEventArgs> ChunkPersisted;
    }
}
