using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Mappers;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Persistence.Entities;

namespace Unison.Persistence
{
    /// <summary>
    /// SQLite <c>history_message</c> + <c>history_message_reaction</c> (same <c>unison.db</c>).
    /// </summary>
    public sealed class HistoryMessageStore : IHistoryMessageStore
    {
        private readonly IAppDataPaths _paths;

        public HistoryMessageStore(IAppDataPaths paths)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        }


        public const int CurrentSchemaVersion = 11;

        /// <summary>
        /// Timeline open / load-more: protocol thumbs live on disk (<c>MediaLocalUri</c> / poster).
        /// </summary>
        private const string TimelineSelectSql =
            "SELECT Id, ChatJid, MessageId, IsFromMe, IsRead, ParticipantJid, SenderName, Body, Kind, SendState, LocalMediaBatchId, LocalMediaBatchIndex, LocalMediaBatchCount, " +
            "MediaUrl, MediaDirectPath, MediaKeyBase64, MediaFileEncSha256Base64, MediaMimeType, " +
            "MediaDurationSeconds, MediaFileName, MediaFileLengthBytes, IsVoiceNote, IsAnimated, IsRevoked, IsEdited, IsForwarded, IsPinned, " +
            "PinnedAtUtc, PinExpiresAtUtc, QuotedMessageId, QuotedChatJid, QuotedParticipantJid, " +
            "QuotedSenderName, QuotedBody, QuotedKind, MediaLocalUri, MediaPosterUri, MentionedJids, " +
            "TimestampUtc, SyncId, SyncType, UpdatedAtUtc FROM history_message ";

        private const string ReactionDetailSelectSql =
            "SELECT ChatJid, MessageId, ReactorJid, ReactorName, Emoji, FromMe, ReactionMessageId, TimestampUtc " +
            "FROM history_message_reaction ";

        private readonly SemaphoreSlim _initLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

        private SQLiteAsyncConnection _connection;
        private SQLiteAsyncConnection _reader;
        private bool _initialized;

        private SQLiteAsyncConnection Reader => _reader ?? _connection;

        public int SchemaVersion => CurrentSchemaVersion;

        public void InterruptOpenReads()
        {
            SQLiteAsyncConnection reader = _reader;
            if (reader == null)
            {
                return;
            }

            try
            {
                SQLiteConnectionWithLock conn = reader.GetConnection();
                if (conn?.Handle != null)
                {
                    SQLitePCL.raw.sqlite3_interrupt(conn.Handle);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] InterruptOpenReads: " + ex.Message);
            }
        }

        public event EventHandler<HistoryMessageChunkEventArgs> ChunkPersisted;

        public async Task InitializeAsync()
        {
            if (_initialized)
            {
                return;
            }

            await _initLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_initialized)
                {
                    return;
                }

                string dbPath = UnisonDatabase.PathIn(_paths);
                _connection = UnisonDatabase.OpenWriter(dbPath);
                await UnisonDatabase.PrepareWriterAsync(_connection).ConfigureAwait(false);
                await _connection.CreateTableAsync<HistoryMessageRow>().ConfigureAwait(false);
                await _connection.CreateTableAsync<HistoryMessageReactionRow>().ConfigureAwait(false);
                await _connection.CreateTableAsync<HistoryPendingEditRow>().ConfigureAwait(false);
                await _connection.CreateTableAsync<MessageSecretRow>().ConfigureAwait(false);
                await PrunePendingEditsAsync().ConfigureAwait(false);
                await EnsureMediaBatchColumnsAsync().ConfigureAwait(false);
                await EnsureFlagDeletedColumnAsync().ConfigureAwait(false);
                await EnsureIsAnimatedColumnAsync().ConfigureAwait(false);
                await EnsureIsReadColumnAsync().ConfigureAwait(false);
                await AddColumnIfMissingAsync("IsEdited", "INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
                await DropLegacyThumbnailColumnAsync().ConfigureAwait(false);
                await EnsureIndexesAsync().ConfigureAwait(false);
                await StaleOutgoingSweep.EnsureRanAsync(_connection).ConfigureAwait(false);
                _reader = UnisonDatabase.OpenReader(dbPath);
                await UnisonDatabase.PrepareReaderAsync(_reader).ConfigureAwait(false);
                _initialized = true;
                Debug.WriteLine("[HistoryMessageStore] Initialized schema=" + CurrentSchemaVersion + " at " + dbPath);
            }
            finally
            {
                _initLock.Release();
            }
        }

        public async Task UpsertManyAsync(IReadOnlyList<HistoryMessage> rows)
        {
            var batch = new HistoryMessageWriteBatch();
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i] != null)
                    {
                        batch.Messages.Add(rows[i]);
                    }
                }
            }

            await PersistWriteBatchAsync(batch).ConfigureAwait(false);
        }

        public async Task UpsertLiveMessagesAsync(string chatJid, IReadOnlyList<ChatMessage> messages)
        {
            HistoryMessageWriteBatch batch = HistoryLiveMessageMapper.ToWriteBatch(chatJid, messages);
            await PersistWriteBatchAsync(batch).ConfigureAwait(false);
        }

        public async Task UpsertReactionsAsync(IReadOnlyList<HistoryMessageReaction> reactions)
        {
            var batch = new HistoryMessageWriteBatch();
            if (reactions != null)
            {
                for (int i = 0; i < reactions.Count; i++)
                {
                    if (reactions[i] != null)
                    {
                        batch.Reactions.Add(reactions[i]);
                    }
                }
            }

            await PersistWriteBatchAsync(batch).ConfigureAwait(false);
        }

        public async Task UpsertPinsAsync(IReadOnlyList<HistoryMessagePinUpdate> pins)
        {
            var batch = new HistoryMessageWriteBatch();
            if (pins != null)
            {
                for (int i = 0; i < pins.Count; i++)
                {
                    if (pins[i] != null)
                    {
                        batch.Pins.Add(pins[i]);
                    }
                }
            }

            await PersistWriteBatchAsync(batch).ConfigureAwait(false);
        }

        public async Task<HistoryMessage> GetAsync(string chatJid, string messageId)
        {
            string key = JidHelper.Normalize(chatJid);
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(messageId))
            {
                return null;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            HistoryMessageRow row = await Reader.FindAsync<HistoryMessageRow>(
                    HistoryMessageRow.MakeId(key, messageId.Trim()))
                .ConfigureAwait(false);
            HistoryMessage model = ToModel(row);
            if (model == null)
            {
                return null;
            }

            var list = new List<HistoryMessage> { model };
            await AttachReactionsSafeAsync(key, list).ConfigureAwait(false);
            return list[0];
        }

        /// <inheritdoc />
        public async Task<byte[]> GetMessageSecretAsync(string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return null;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            MessageSecretRow row = await Reader.FindAsync<MessageSecretRow>(messageId.Trim())
                .ConfigureAwait(false);
            return row?.Secret;
        }

        /// <summary>Edits whose original never arrived: give up after a month.</summary>
        private async Task PrunePendingEditsAsync()
        {
            try
            {
                await _connection.ExecuteAsync(
                        "DELETE FROM history_pending_edit WHERE CreatedAtUtc < ?",
                        DateTime.UtcNow.AddDays(-30))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] Pending edit prune failed: " + ex.Message);
            }
        }

        public async Task<HistoryWriteBatchResult> PersistWriteBatchAsync(HistoryMessageWriteBatch batch)
        {
            var empty = new HistoryWriteBatchResult();
            if (batch == null || batch.IsEmpty)
            {
                return empty;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            string syncId = null;
            string syncType = null;
            int upserted = 0;
            int skippedExisting = 0;
            var chats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                await _connection.RunInTransactionAsync(conn =>
                {
                    HashSet<string> existingBodyIds = null;
                    if (batch.PreferDeltaSkipExistingBodies)
                    {
                        existingBodyIds = LoadExistingMessageIds(conn, batch);
                    }

                    var pendingApplied = new HashSet<string>(StringComparer.Ordinal);
                    upserted += WriteMessages(
                        conn,
                        batch.Messages,
                        chats,
                        ref syncId,
                        ref syncType,
                        existingBodyIds,
                        pendingApplied,
                        out skippedExisting);
                    if (batch.ReplaceExistingReactions)
                    {
                        ClearReactionsForMessages(conn, batch);
                    }

                    WriteReactions(conn, batch.Reactions, chats);
                    WritePins(conn, batch.Pins, chats);
                    WriteRevokes(conn, batch.Revokes, chats);
                    WriteEdits(conn, batch.Edits, chats, pendingApplied);
                    WriteSecrets(conn, batch.Secrets);
                }).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            var jids = new List<string>(chats);
            if (upserted > 0 || chats.Count > 0)
            {
                Debug.WriteLine(
                    "[HistoryMessageStore] Persist msgs=" + upserted +
                    " skippedExisting=" + skippedExisting +
                    " reactions=" + (batch.Reactions?.Count ?? 0) +
                    " pins=" + (batch.Pins?.Count ?? 0) +
                    " revokes=" + (batch.Revokes?.Count ?? 0) +
                    " edits=" + (batch.Edits?.Count ?? 0) +
                    " chats=" + chats.Count +
                    " delta=" + batch.PreferDeltaSkipExistingBodies +
                    " syncId=" + (syncId ?? "") +
                    " type=" + (syncType ?? ""));
                ChunkPersisted?.Invoke(this, new HistoryMessageChunkEventArgs
                {
                    SyncId = syncId ?? string.Empty,
                    SyncType = syncType ?? string.Empty,
                    UpsertedCount = upserted,
                    ConversationCount = chats.Count,
                    ChatJids = jids
                });
            }
            else if (skippedExisting > 0)
            {
                Debug.WriteLine(
                    "[HistoryMessageStore] Delta no new bodies skippedExisting=" + skippedExisting +
                    " reactions=" + (batch.Reactions?.Count ?? 0) +
                    " pins=" + (batch.Pins?.Count ?? 0) +
                    " revokes=" + (batch.Revokes?.Count ?? 0));
            }

            return new HistoryWriteBatchResult
            {
                UpsertedCount = upserted,
                ChatJids = jids
            };
        }

        public async Task<IReadOnlyList<HistoryMessage>> GetForChatAsync(
            string chatJid,
            int limit = 100,
            DateTime? beforeUtc = null,
            string beforeMessageId = null)
        {
            string key = JidHelper.Normalize(chatJid);
            if (string.IsNullOrWhiteSpace(key))
            {
                return Array.Empty<HistoryMessage>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            int take = Math.Max(1, limit);
            List<HistoryMessageRow> rows;
            if (beforeUtc.HasValue)
            {
                DateTime before = HistorySqlCursor.ForQuery(beforeUtc.Value);
                string beforeId = beforeMessageId ?? string.Empty;
                rows = await Reader.QueryAsync<HistoryMessageRow>(
                    TimelineSelectSql +
                    "WHERE ChatJid = ? AND (TimestampUtc < ? OR (TimestampUtc = ? AND MessageId < ?)) " +
                    "ORDER BY TimestampUtc DESC, MessageId DESC LIMIT ?",
                    key, before, before, beforeId, take).ConfigureAwait(false);
            }
            else
            {
                rows = await Reader.QueryAsync<HistoryMessageRow>(
                    TimelineSelectSql +
                    "WHERE ChatJid = ? ORDER BY TimestampUtc DESC, MessageId DESC LIMIT ?",
                    key, take).ConfigureAwait(false);
            }

            rows.Reverse();
            var list = new List<HistoryMessage>(rows.Count);
            foreach (var row in rows)
            {
                list.Add(ToModel(row));
            }

            await AttachReactionsSafeAsync(key, list).ConfigureAwait(false);
            return list;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<HistoryMessage>> GetForChatKeysAsync(
            IReadOnlyList<string> chatJids,
            int limit = 100,
            DateTime? beforeUtc = null,
            string beforeMessageId = null)
        {
            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0)
            {
                return Array.Empty<HistoryMessage>();
            }

            if (keys.Count == 1)
            {
                return await GetForChatAsync(keys[0], limit, beforeUtc, beforeMessageId)
                    .ConfigureAwait(false);
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            int take = Math.Max(1, limit);

            var sql = new StringBuilder(TimelineSelectSql);
            sql.Append("WHERE ChatJid IN (");
            var args = new List<object>(keys.Count + 4);
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(',');
                }

                sql.Append('?');
                args.Add(keys[i]);
            }

            sql.Append(')');

            if (beforeUtc.HasValue)
            {
                DateTime before = HistorySqlCursor.ForQuery(beforeUtc.Value);
                string beforeId = beforeMessageId ?? string.Empty;
                sql.Append(" AND (TimestampUtc < ? OR (TimestampUtc = ? AND MessageId < ?))");
                args.Add(before);
                args.Add(before);
                args.Add(beforeId);
            }

            sql.Append(" ORDER BY TimestampUtc DESC, MessageId DESC LIMIT ?");
            args.Add(take);

            List<HistoryMessageRow> rows =
                await Reader.QueryAsync<HistoryMessageRow>(sql.ToString(), args.ToArray())
                    .ConfigureAwait(false);

            rows.Reverse();

            var list = new List<HistoryMessage>(rows.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.MessageId))
                {
                    continue;
                }

                if (!seen.Add(row.MessageId))
                {
                    continue;
                }

                list.Add(ToModel(row));
            }

            await AttachReactionsForKeysSafeAsync(keys, list).ConfigureAwait(false);
            return list;
        }

        private static List<string> NormalizeChatKeys(IReadOnlyList<string> chatJids)
        {
            var keys = new List<string>();
            if (chatJids == null)
            {
                return keys;
            }

            for (int i = 0; i < chatJids.Count; i++)
            {
                string norm = JidHelper.Normalize(chatJids[i]);
                if (string.IsNullOrWhiteSpace(norm))
                {
                    continue;
                }

                bool exists = false;
                for (int j = 0; j < keys.Count; j++)
                {
                    if (string.Equals(keys[j], norm, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    keys.Add(norm);
                }
            }

            return keys;
        }

        private async Task AttachReactionsForKeysSafeAsync(
            IReadOnlyList<string> chatJids,
            List<HistoryMessage> messages)
        {
            try
            {
                await AttachReactionsAsync(chatJids, messages).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] Reaction attach failed: " + ex.Message);
            }
        }

        private async Task AttachReactionsSafeAsync(string chatJid, List<HistoryMessage> messages)
        {
            try
            {
                await AttachReactionsAsync(new[] { chatJid }, messages).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] Reaction attach failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Fills <see cref="HistoryMessage.Reactions"/> for a whole page: one batched query per 80
        /// ids, explicit columns, reactors ordered oldest first.
        /// </summary>
        private async Task AttachReactionsAsync(
            IReadOnlyList<string> chatJids,
            List<HistoryMessage> messages)
        {
            if (messages == null || messages.Count == 0 || chatJids == null || chatJids.Count == 0)
            {
                return;
            }

            var byId = new Dictionary<string, HistoryMessage>(StringComparer.Ordinal);
            var ids = new List<string>(messages.Count);
            CollectMessageIds(messages, byId, ids);
            if (ids.Count == 0)
            {
                return;
            }

            List<HistoryMessageReactionRow> rows =
                await QueryReactionRowsAsync(chatJids, ids).ConfigureAwait(false);
            if (rows == null || rows.Count == 0)
            {
                return;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                HistoryMessageReactionRow row = rows[i];
                HistoryMessage parent;
                if (row == null ||
                    string.IsNullOrWhiteSpace(row.MessageId) ||
                    string.IsNullOrWhiteSpace(row.Emoji) ||
                    !byId.TryGetValue(row.MessageId, out parent) ||
                    parent == null)
                {
                    continue;
                }

                if (parent.Reactions == null)
                {
                    parent.Reactions = new List<HistoryMessageReaction>();
                }

                parent.Reactions.Add(ToReactionModel(row));
            }
        }

        private async Task<List<HistoryMessageReactionRow>> QueryReactionRowsAsync(
            IReadOnlyList<string> chatJids,
            List<string> messageIds)
        {
            const int batchSize = 80;
            var all = new List<HistoryMessageReactionRow>();
            if (chatJids == null || chatJids.Count == 0 || messageIds == null)
            {
                return all;
            }

            for (int offset = 0; offset < messageIds.Count; offset += batchSize)
            {
                int count = Math.Min(batchSize, messageIds.Count - offset);
                var sql = new StringBuilder(ReactionDetailSelectSql);
                sql.Append("WHERE ChatJid IN (");
                var args = new List<object>(chatJids.Count + count);
                for (int i = 0; i < chatJids.Count; i++)
                {
                    if (i > 0)
                    {
                        sql.Append(',');
                    }

                    sql.Append('?');
                    args.Add(chatJids[i]);
                }

                sql.Append(") AND MessageId IN (");
                for (int i = 0; i < count; i++)
                {
                    if (i > 0)
                    {
                        sql.Append(',');
                    }

                    sql.Append('?');
                    args.Add(messageIds[offset + i]);
                }

                sql.Append(") ORDER BY TimestampUtc ASC");
                List<HistoryMessageReactionRow> batch =
                    await Reader.QueryAsync<HistoryMessageReactionRow>(sql.ToString(), args.ToArray())
                        .ConfigureAwait(false);
                if (batch != null && batch.Count > 0)
                {
                    all.AddRange(batch);
                }
            }

            return all;
        }

        private static void CollectMessageIds(
            List<HistoryMessage> messages,
            Dictionary<string, HistoryMessage> byId,
            List<string> ids)
        {
            for (int i = 0; i < messages.Count; i++)
            {
                HistoryMessage message = messages[i];
                if (message == null || string.IsNullOrWhiteSpace(message.MessageId))
                {
                    continue;
                }

                if (byId.ContainsKey(message.MessageId))
                {
                    continue;
                }

                byId[message.MessageId] = message;
                ids.Add(message.MessageId);
            }
        }

        public Task<IReadOnlyList<HistoryMessageReaction>> GetReactionsForMessageAsync(
            string chatJid,
            string messageId)
        {
            string key = JidHelper.Normalize(chatJid);
            if (string.IsNullOrWhiteSpace(key))
            {
                return Task.FromResult(
                    (IReadOnlyList<HistoryMessageReaction>)Array.Empty<HistoryMessageReaction>());
            }

            return GetReactionsForMessageAsync(new[] { key }, messageId);
        }

        public async Task<IReadOnlyList<HistoryMessageReaction>> GetReactionsForMessageAsync(
            IReadOnlyList<string> chatJids,
            string messageId)
        {
            if (chatJids == null || chatJids.Count == 0 || string.IsNullOrWhiteSpace(messageId))
            {
                return Array.Empty<HistoryMessageReaction>();
            }

            var keys = new List<string>(chatJids.Count);
            for (int i = 0; i < chatJids.Count; i++)
            {
                string key = JidHelper.Normalize(chatJids[i]);
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                bool dup = false;
                for (int j = 0; j < keys.Count; j++)
                {
                    if (string.Equals(keys[j], key, StringComparison.OrdinalIgnoreCase))
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup)
                {
                    keys.Add(key);
                }
            }

            if (keys.Count == 0)
            {
                return Array.Empty<HistoryMessageReaction>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            List<HistoryMessageReactionRow> rows = await QueryReactionRowsAsync(
                    keys,
                    new List<string> { messageId.Trim() })
                .ConfigureAwait(false);

            if (rows == null || rows.Count == 0)
            {
                return Array.Empty<HistoryMessageReaction>();
            }

            var list = new List<HistoryMessageReaction>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i] != null)
                {
                    list.Add(ToReactionModel(rows[i]));
                }
            }

            return list;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<HistoryMessage>> SearchMessagesInChatAsync(
            string chatJid,
            string query,
            int limit = 200)
        {
            return SearchMessagesInChatKeysAsync(new[] { chatJid }, query, limit);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<HistoryMessage>> SearchMessagesInChatKeysAsync(
            IReadOnlyList<string> chatJids,
            string query,
            int limit = 200)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Array.Empty<HistoryMessage>();
            }

            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0)
            {
                return Array.Empty<HistoryMessage>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            int take = Math.Max(1, limit);

            var sql = new StringBuilder(TimelineSelectSql);
            sql.Append("WHERE ChatJid IN (");
            var args = new List<object>(keys.Count + 2);
            AppendKeyPlaceholders(sql, args, keys);
            sql.Append(") AND IsRevoked = 0 AND Body LIKE ? ESCAPE '\\' ORDER BY TimestampUtc DESC LIMIT ?");
            args.Add("%" + EscapeLikePattern(query.Trim()) + "%");
            args.Add(take);

            List<HistoryMessageRow> rows =
                await Reader.QueryAsync<HistoryMessageRow>(sql.ToString(), args.ToArray())
                    .ConfigureAwait(false);

            // PN / LID twins can hold the same id; keep the first (newest) copy.
            var list = new List<HistoryMessage>(rows.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (HistoryMessageRow row in rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.MessageId) || !seen.Add(row.MessageId))
                {
                    continue;
                }

                list.Add(ToModel(row));
            }

            return list;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<ChatMessageDayMarker>> ListMessageDayMarkersForChatKeysAsync(
            IReadOnlyList<string> chatJids,
            int limit = 400)
        {
            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0)
            {
                return Array.Empty<ChatMessageDayMarker>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            int take = Math.Max(1, limit);

            var sql = new StringBuilder("SELECT MessageId, TimestampUtc FROM history_message WHERE ChatJid IN (");
            var args = new List<object>(keys.Count + 1);
            AppendKeyPlaceholders(sql, args, keys);
            sql.Append(") AND IsRevoked = 0 AND TimestampUtc IS NOT NULL ORDER BY TimestampUtc DESC, MessageId DESC LIMIT ?");
            args.Add(take);

            // Partial-column read into the public row entity (private row types lose their setters under .NET Native).
            List<HistoryMessageRow> rows =
                await Reader.QueryAsync<HistoryMessageRow>(sql.ToString(), args.ToArray())
                    .ConfigureAwait(false);

            // Newest first, so a later row for the same day is an older one and replaces the marker.
            var byDay = new Dictionary<DateTime, ChatMessageDayMarker>();
            var daysNewestFirst = new List<DateTime>();
            foreach (HistoryMessageRow row in rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.MessageId) || !row.TimestampUtc.HasValue)
                {
                    continue;
                }

                DateTime utc = DateTime.SpecifyKind(row.TimestampUtc.Value, DateTimeKind.Utc);
                DateTime day = utc.ToLocalTime().Date;
                if (!byDay.ContainsKey(day))
                {
                    daysNewestFirst.Add(day);
                }

                byDay[day] = new ChatMessageDayMarker
                {
                    DayLocalDate = day,
                    FirstMessageId = row.MessageId,
                    FirstTimestampUtc = utc
                };
            }

            var markers = new List<ChatMessageDayMarker>(daysNewestFirst.Count);
            for (int i = 0; i < daysNewestFirst.Count; i++)
            {
                markers.Add(byDay[daysNewestFirst[i]]);
            }

            return markers;
        }

        private static void AppendKeyPlaceholders(StringBuilder sql, List<object> args, List<string> keys)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(',');
                }

                sql.Append('?');
                args.Add(keys[i]);
            }
        }

        /// <summary>Escapes <c>\</c>, <c>%</c> and <c>_</c> for <c>LIKE ... ESCAPE '\'</c>.</summary>
        private static string EscapeLikePattern(string text)
        {
            return text
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");
        }

        public async Task<IReadOnlyList<HistoryMessage>> GetTimelineExtrasForChatKeysAsync(
            IReadOnlyList<string> chatJids,
            int maxPinned = 3)
        {
            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0)
            {
                return Array.Empty<HistoryMessage>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            var sql = new StringBuilder(TimelineSelectSql);
            sql.Append("WHERE ChatJid IN (");
            var args = new List<object>(keys.Count + 2);
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(',');
                }

                sql.Append('?');
                args.Add(keys[i]);
            }

            sql.Append(") AND (IsPinned = 1 OR (IsFromMe = 1 AND SendState IN (?, ?)))");
            args.Add((int)MessageSendState.Pending);
            args.Add((int)MessageSendState.Failed);

            List<HistoryMessageRow> rows =
                await Reader.QueryAsync<HistoryMessageRow>(sql.ToString(), args.ToArray())
                    .ConfigureAwait(false);

            var candidates = new List<HistoryMessage>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i] != null)
                {
                    candidates.Add(ToModel(rows[i]));
                }
            }

            var list = new List<HistoryMessage>(
                TimelineExtrasSelector.Select(candidates, maxPinned, DateTime.UtcNow));
            await AttachReactionsForKeysSafeAsync(keys, list).ConfigureAwait(false);
            return list;
        }

        public async Task<IReadOnlyList<HistoryMessage>> GetMediaForChatAsync(string chatJid, int limit = 400)
        {
            string key = JidHelper.Normalize(chatJid);
            if (string.IsNullOrWhiteSpace(key))
            {
                return Array.Empty<HistoryMessage>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            int take = Math.Max(1, limit);
            int image = (int)ChatPreviewKind.Image;
            int video = (int)ChatPreviewKind.Video;
            int voice = (int)ChatPreviewKind.Voice;
            int document = (int)ChatPreviewKind.Document;

            List<HistoryMessageRow> rows = await Reader.QueryAsync<HistoryMessageRow>(
                    TimelineSelectSql +
                    "WHERE ChatJid = ? AND Kind IN (?, ?, ?, ?) " +
                    "ORDER BY TimestampUtc DESC LIMIT ?",
                    key, image, video, voice, document, take)
                .ConfigureAwait(false);

            var list = new List<HistoryMessage>(rows.Count);
            foreach (var row in rows)
            {
                list.Add(ToModel(row));
            }

            return list;
        }

        public async Task<IReadOnlyList<HistoryMessage>> GetNewestPerChatAsync(IReadOnlyList<string> chatJids = null)
        {
            await EnsureInitializedAsync().ConfigureAwait(false);

            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0)
            {
                return Array.Empty<HistoryMessage>();
            }

            // One indexed LIMIT 1 per chat — reliable on older Mobile SQLite.
            var list = new List<HistoryMessage>(keys.Count);
            for (int i = 0; i < keys.Count; i++)
            {
                List<HistoryMessageRow> rows = await Reader.QueryAsync<HistoryMessageRow>(
                        TimelineSelectSql +
                        "WHERE ChatJid = ? AND IsRevoked = 0 AND TimestampUtc IS NOT NULL " +
                        "ORDER BY TimestampUtc DESC, MessageId DESC LIMIT 1",
                        keys[i])
                    .ConfigureAwait(false);
                if (rows == null || rows.Count == 0)
                {
                    continue;
                }

                HistoryMessage model = ToModel(rows[0]);
                if (model != null)
                {
                    list.Add(model);
                }
            }

            return list;
        }

        public async Task<int> CountAsync(string syncId = null)
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(syncId))
            {
                return await Reader.Table<HistoryMessageRow>().CountAsync().ConfigureAwait(false);
            }

            return await Reader.Table<HistoryMessageRow>()
                .Where(r => r.SyncId == syncId)
                .CountAsync()
                .ConfigureAwait(false);
        }

        public async Task ClearAsync(string reason = null)
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _connection.DeleteAllAsync<HistoryMessageRow>().ConfigureAwait(false);
                await _connection.DeleteAllAsync<HistoryMessageReactionRow>().ConfigureAwait(false);
                await _connection.DeleteAllAsync<HistoryPendingEditRow>().ConfigureAwait(false);
                await _connection.DeleteAllAsync<MessageSecretRow>().ConfigureAwait(false);
                Debug.WriteLine("[HistoryMessageStore] Cleared reason=" + (reason ?? ""));
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <inheritdoc />
        public async Task<int> DeleteForChatKeysAsync(IReadOnlyList<string> chatJids)
        {
            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0)
            {
                return 0;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var placeholders = new StringBuilder();
                var args = new object[keys.Count];
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        placeholders.Append(',');
                    }

                    placeholders.Append('?');
                    args[i] = keys[i];
                }

                string filter = " WHERE ChatJid IN (" + placeholders + ")";
                int removed = await _connection
                    .ExecuteAsync("DELETE FROM history_message" + filter, args)
                    .ConfigureAwait(false);
                await _connection
                    .ExecuteAsync("DELETE FROM history_message_reaction" + filter, args)
                    .ConfigureAwait(false);

                Debug.WriteLine(
                    "[HistoryMessageStore] Deleted " + removed + " row(s) for " + keys.Count + " key(s)");

                return removed;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <inheritdoc />
        public async Task<int> DeleteMessageAsync(IReadOnlyList<string> chatJids, string messageId)
        {
            var keys = NormalizeChatKeys(chatJids);
            if (keys.Count == 0 || string.IsNullOrWhiteSpace(messageId))
            {
                return 0;
            }

            string id = messageId.Trim();
            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var placeholders = new StringBuilder();
                var args = new object[keys.Count + 1];
                args[0] = id;
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        placeholders.Append(',');
                    }

                    placeholders.Append('?');
                    args[i + 1] = keys[i];
                }

                string filter =
                    " WHERE MessageId = ? AND ChatJid IN (" + placeholders + ")";
                int removed = await _connection
                    .ExecuteAsync("DELETE FROM history_message" + filter, args)
                    .ConfigureAwait(false);
                await _connection
                    .ExecuteAsync("DELETE FROM history_message_reaction" + filter, args)
                    .ConfigureAwait(false);

                Debug.WriteLine(
                    "[HistoryMessageStore] Deleted message " + id +
                    " (" + removed + " row(s)) across " + keys.Count + " key(s)");

                return removed;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task EnsureInitializedAsync()
        {
            if (!_initialized)
            {
                await InitializeAsync().ConfigureAwait(false);
            }
        }

        private async Task DropLegacyThumbnailColumnAsync()
        {
            try
            {
                List<SqliteTableInfoRow> cols = await _connection
                    .QueryAsync<SqliteTableInfoRow>("PRAGMA table_info(history_message)")
                    .ConfigureAwait(false);
                bool hasColumn = false;
                if (cols != null)
                {
                    for (int i = 0; i < cols.Count; i++)
                    {
                        if (cols[i] != null &&
                            string.Equals(cols[i].name, "MediaThumbnailBase64", StringComparison.OrdinalIgnoreCase))
                        {
                            hasColumn = true;
                            break;
                        }

                    }
                }

                if (!hasColumn)
                {
                    return;
                }

                await _connection.ExecuteAsync(
                        "ALTER TABLE history_message DROP COLUMN MediaThumbnailBase64")
                    .ConfigureAwait(false);
                Debug.WriteLine("[HistoryMessageStore] Dropped MediaThumbnailBase64 column");
            }
            catch (Exception ex)
            {
                // Older SQLite without DROP COLUMN: property is gone from the entity; column may linger.
                Debug.WriteLine("[HistoryMessageStore] Drop MediaThumbnailBase64 skipped: " + ex.Message);
            }
        }

        private async Task EnsureMediaBatchColumnsAsync()
        {
            await AddColumnIfMissingAsync("LocalMediaBatchId", "TEXT").ConfigureAwait(false);
            await AddColumnIfMissingAsync("LocalMediaBatchIndex", "INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
            await AddColumnIfMissingAsync("LocalMediaBatchCount", "INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
        }

        /// <summary>
        /// Relies on "duplicate column name" instead of PRAGMA table_info: under .NET Native the
        /// private row type used for PRAGMA mapping loses its setters, so names read back null.
        /// </summary>
        private async Task AddColumnIfMissingAsync(string name, string definition)
        {
            try
            {
                await _connection
                    .ExecuteAsync("ALTER TABLE history_message ADD COLUMN " + name + " " + definition)
                    .ConfigureAwait(false);
            }
            catch (SQLiteException ex) when (
                ex.Message != null &&
                ex.Message.IndexOf("duplicate column name", StringComparison.OrdinalIgnoreCase) >= 0)
            {
            }
        }

        private sealed class SqliteTableInfoRow
        {
            public int cid { get; set; }

            public string name { get; set; }

            public string type { get; set; }
        }

        private async Task EnsureIndexesAsync()
        {
            try
            {
                await _connection.ExecuteAsync(
                        "CREATE INDEX IF NOT EXISTS ix_hm_chat_ts ON history_message (ChatJid, TimestampUtc, MessageId)")
                    .ConfigureAwait(false);
                await _connection.ExecuteAsync(
                        "CREATE INDEX IF NOT EXISTS ix_hm_chat_pin ON history_message (ChatJid, IsPinned, PinnedAtUtc)")
                    .ConfigureAwait(false);
                await _connection.ExecuteAsync(
                        "CREATE INDEX IF NOT EXISTS ix_hm_chat_kind ON history_message (ChatJid, Kind, TimestampUtc)")
                    .ConfigureAwait(false);
                // Receipts carry no chat key; outgoing rows only keeps the index small.
                await _connection.ExecuteAsync(
                        "CREATE INDEX IF NOT EXISTS ix_hm_out_msgid ON history_message (MessageId) WHERE IsFromMe = 1")
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] Indexes: " + ex.Message);
            }
        }

        private static bool IsThumbCacheUri(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri))
            {
                return false;
            }

            return uri.IndexOf("_thumb.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   uri.EndsWith("_thumb", StringComparison.OrdinalIgnoreCase);
        }

        private static HashSet<string> LoadExistingMessageIds(
            SQLiteConnection conn,
            HistoryMessageWriteBatch batch)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (conn == null || batch?.Messages == null || batch.Messages.Count == 0)
            {
                return ids;
            }

            var chats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < batch.Messages.Count; i++)
            {
                HistoryMessage message = batch.Messages[i];
                if (message == null || string.IsNullOrWhiteSpace(message.ChatJid))
                {
                    continue;
                }

                chats.Add(JidHelper.Normalize(message.ChatJid));
            }

            if (chats.Count == 0)
            {
                return ids;
            }

            // One IN query for the chats this chunk touches — only MessageId columns.
            var chatList = new List<string>(chats);
            var sql = new StringBuilder(
                "SELECT ChatJid, MessageId FROM history_message WHERE ChatJid IN (");
            var args = new object[chatList.Count];
            for (int i = 0; i < chatList.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(',');
                }

                sql.Append('?');
                args[i] = chatList[i];
            }

            sql.Append(')');

            try
            {
                List<MessageIdRow> rows = conn.Query<MessageIdRow>(sql.ToString(), args);
                if (rows != null)
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        MessageIdRow row = rows[i];
                        if (row == null ||
                            string.IsNullOrWhiteSpace(row.ChatJid) ||
                            string.IsNullOrWhiteSpace(row.MessageId))
                        {
                            continue;
                        }

                        ids.Add(HistoryMessageRow.MakeId(row.ChatJid, row.MessageId));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] LoadExistingMessageIds failed: " + ex.Message);
            }

            return ids;
        }

        private sealed class MessageIdRow
        {
            public string ChatJid { get; set; }

            public string MessageId { get; set; }
        }

        private static int WriteMessages(
            SQLiteConnection conn,
            List<HistoryMessage> rows,
            HashSet<string> chats,
            ref string syncId,
            ref string syncType,
            HashSet<string> existingBodyIds,
            HashSet<string> pendingApplied,
            out int skippedExisting)
        {
            int upserted = 0;
            skippedExisting = 0;
            if (rows == null || rows.Count == 0)
            {
                return 0;
            }

            bool delta = existingBodyIds != null;
            Dictionary<string, HistoryPendingEditRow> pendingEdits = LoadPendingEdits(conn);

            for (int i = 0; i < rows.Count; i++)
            {
                HistoryMessage model = rows[i];
                if (model == null ||
                    string.IsNullOrWhiteSpace(model.ChatJid) ||
                    string.IsNullOrWhiteSpace(model.MessageId))
                {
                    continue;
                }

                model.ChatJid = JidHelper.Normalize(model.ChatJid);
                syncId = model.SyncId ?? syncId;
                syncType = model.SyncType ?? syncType;
                HistoryMessageRow row = ToRow(model);

                if (delta && existingBodyIds.Contains(row.Id))
                {
                    skippedExisting++;
                    continue;
                }

                chats.Add(model.ChatJid);

                HistoryMessageRow existing = delta
                    ? null
                    : conn.Find<HistoryMessageRow>(row.Id);
                if (existing != null)
                {
                    if (string.IsNullOrWhiteSpace(row.LocalMediaBatchId) &&
                        !string.IsNullOrWhiteSpace(existing.LocalMediaBatchId))
                    {
                        row.LocalMediaBatchId = existing.LocalMediaBatchId;
                        row.LocalMediaBatchIndex = existing.LocalMediaBatchIndex;
                        row.LocalMediaBatchCount = existing.LocalMediaBatchCount;
                    }

                    if (string.IsNullOrWhiteSpace(row.MediaLocalUri))
                    {
                        row.MediaLocalUri = existing.MediaLocalUri;
                    }
                    else if (IsThumbCacheUri(row.MediaLocalUri) &&
                             !string.IsNullOrWhiteSpace(existing.MediaLocalUri) &&
                             !IsThumbCacheUri(existing.MediaLocalUri))
                    {
                        // Keep downloaded full media; history thumb must not clobber it.
                        row.MediaLocalUri = existing.MediaLocalUri;
                    }

                    if (string.IsNullOrWhiteSpace(row.MediaPosterUri))
                    {
                        row.MediaPosterUri = existing.MediaPosterUri;
                    }
                    else if (IsThumbCacheUri(row.MediaPosterUri) &&
                             !string.IsNullOrWhiteSpace(existing.MediaPosterUri) &&
                             !IsThumbCacheUri(existing.MediaPosterUri))
                    {
                        row.MediaPosterUri = existing.MediaPosterUri;
                    }

                    if (existing.IsRevoked)
                    {
                        row.IsRevoked = true;
                    }

                    // A history resend of the original must not undo an edit already applied.
                    if (existing.IsEdited && !row.IsEdited)
                    {
                        row.IsEdited = true;
                        row.Body = existing.Body;
                    }

                    if (existing.FlagDeleted)
                    {
                        row.FlagDeleted = true;
                    }

                    // Pin/unpin is authoritative only via WritePins (or an upsert that already
                    // carries IsPinned=true). History/live body rewrites must not clear a pin
                    // the strip/banner already persisted — same idea as IsRevoked.
                    if (existing.IsPinned && !row.IsPinned)
                    {
                        row.IsPinned = true;
                        row.PinnedAtUtc = existing.PinnedAtUtc;
                        row.PinExpiresAtUtc = existing.PinExpiresAtUtc;
                    }
                }

                // Never persist fat protocol thumbnails in SQLite (disk URI is enough).
                ApplyPendingEdit(conn, pendingEdits, row, pendingApplied);
                conn.InsertOrReplace(row);
                upserted++;
                if (delta)
                {
                    existingBodyIds.Add(row.Id);
                }
            }

            return upserted;
        }

        /// <summary>
        /// Only the ids the batch is authoritative about: chip-summary rows carry no reactor rows,
        /// so clearing by message would drop stored reactions on every live upsert.
        /// </summary>
        private static void ClearReactionsForMessages(SQLiteConnection conn, HistoryMessageWriteBatch batch)
        {
            if (conn == null || batch == null || batch.ReactionOwnerMessageIds.Count == 0)
            {
                return;
            }

            var owners = new HashSet<string>(batch.ReactionOwnerMessageIds, StringComparer.Ordinal);
            List<HistoryMessage> messages = batch.Messages;
            for (int i = 0; i < messages.Count; i++)
            {
                HistoryMessage message = messages[i];
                if (message == null ||
                    string.IsNullOrWhiteSpace(message.ChatJid) ||
                    string.IsNullOrWhiteSpace(message.MessageId) ||
                    !owners.Contains(message.MessageId))
                {
                    continue;
                }

                conn.Execute(
                    "DELETE FROM history_message_reaction WHERE ChatJid = ? AND MessageId = ?",
                    message.ChatJid,
                    message.MessageId);
            }
        }

        private static void WriteReactions(
            SQLiteConnection conn,
            List<HistoryMessageReaction> rows,
            HashSet<string> chats)
        {
            if (rows == null)
            {
                return;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                HistoryMessageReaction model = rows[i];
                if (model == null ||
                    string.IsNullOrWhiteSpace(model.ChatJid) ||
                    string.IsNullOrWhiteSpace(model.MessageId) ||
                    string.IsNullOrWhiteSpace(model.ReactorJid))
                {
                    continue;
                }

                string chatJid = JidHelper.Normalize(model.ChatJid);
                string reactorJid = JidHelper.Normalize(model.ReactorJid);
                if (string.IsNullOrWhiteSpace(reactorJid))
                {
                    reactorJid = model.ReactorJid.Trim();
                }

                string id = HistoryMessageReactionRow.MakeId(chatJid, model.MessageId.Trim(), reactorJid);
                chats.Add(chatJid);

                if (string.IsNullOrWhiteSpace(model.Emoji))
                {
                    conn.Delete<HistoryMessageReactionRow>(id);
                    continue;
                }

                conn.InsertOrReplace(new HistoryMessageReactionRow
                {
                    Id = id,
                    ChatJid = chatJid,
                    MessageId = model.MessageId.Trim(),
                    ReactorJid = reactorJid,
                    ReactorName = model.ReactorName,
                    Emoji = model.Emoji.Trim(),
                    FromMe = model.FromMe,
                    ReactionMessageId = model.ReactionMessageId,
                    TimestampUtc = model.TimestampUtc == default ? DateTime.UtcNow : model.TimestampUtc
                });
            }
        }

        private static void WritePins(
            SQLiteConnection conn,
            List<HistoryMessagePinUpdate> pins,
            HashSet<string> chats)
        {
            if (pins == null)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < pins.Count; i++)
            {
                HistoryMessagePinUpdate pin = pins[i];
                if (pin == null ||
                    string.IsNullOrWhiteSpace(pin.ChatJid) ||
                    string.IsNullOrWhiteSpace(pin.MessageId))
                {
                    continue;
                }

                string chatJid = JidHelper.Normalize(pin.ChatJid);
                string messageId = pin.MessageId.Trim();
                string id = HistoryMessageRow.MakeId(chatJid, messageId);
                var row = conn.Find<HistoryMessageRow>(id);
                if (row == null)
                {
                    // History may have stored the body under PN while the pin envelope used LID
                    // (or the reverse). MessageId is unique enough for a single-chat fallback.
                    row = conn.FindWithQuery<HistoryMessageRow>(
                        "SELECT * FROM history_message WHERE MessageId = ? LIMIT 1",
                        messageId);
                    if (row == null)
                    {
                        continue;
                    }
                }

                row.IsPinned = pin.IsPinned;
                row.PinnedAtUtc = pin.IsPinned ? pin.PinnedAtUtc : null;
                row.PinExpiresAtUtc = pin.IsPinned ? pin.PinExpiresAtUtc : null;
                row.UpdatedAtUtc = now;
                conn.Update(row);
                chats.Add(row.ChatJid ?? chatJid);
            }
        }

        private static void WriteRevokes(
            SQLiteConnection conn,
            List<HistoryMessageRevoke> revokes,
            HashSet<string> chats)
        {
            if (revokes == null)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < revokes.Count; i++)
            {
                HistoryMessageRevoke revoke = revokes[i];
                if (revoke == null ||
                    string.IsNullOrWhiteSpace(revoke.ChatJid) ||
                    string.IsNullOrWhiteSpace(revoke.MessageId))
                {
                    continue;
                }

                string chatJid = JidHelper.Normalize(revoke.ChatJid);
                string id = HistoryMessageRow.MakeId(chatJid, revoke.MessageId.Trim());
                var row = conn.Find<HistoryMessageRow>(id);
                if (row == null)
                {
                    continue;
                }

                row.IsRevoked = true;
                row.UpdatedAtUtc = now;
                conn.Update(row);
                chats.Add(chatJid);
            }
        }

        private static void WriteEdits(
            SQLiteConnection conn,
            List<HistoryMessageEdit> edits,
            HashSet<string> chats,
            HashSet<string> pendingApplied)
        {
            if (edits == null)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < edits.Count; i++)
            {
                HistoryMessageEdit edit = edits[i];
                if (edit == null ||
                    edit.Text == null ||
                    string.IsNullOrWhiteSpace(edit.ChatJid) ||
                    string.IsNullOrWhiteSpace(edit.MessageId))
                {
                    continue;
                }

                string chatJid = JidHelper.Normalize(edit.ChatJid);
                string id = HistoryMessageRow.MakeId(chatJid, edit.MessageId.Trim());
                // A newer edit (held from an earlier, newer chunk) just landed on this row.
                if (pendingApplied != null && pendingApplied.Contains(id))
                {
                    continue;
                }

                var row = conn.Find<HistoryMessageRow>(id);
                if (row == null)
                {
                    conn.InsertOrReplace(new HistoryPendingEditRow
                    {
                        Id = id,
                        Text = edit.Text,
                        CreatedAtUtc = now
                    });
                    continue;
                }

                if (row.IsRevoked)
                {
                    continue;
                }

                row.Body = edit.Text;
                row.IsEdited = true;
                row.UpdatedAtUtc = now;
                conn.Update(row);
                chats.Add(chatJid);
            }
        }

        private static void WriteSecrets(SQLiteConnection conn, List<HistoryMessageSecret> secrets)
        {
            if (secrets == null || secrets.Count == 0)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < secrets.Count; i++)
            {
                HistoryMessageSecret secret = secrets[i];
                if (secret?.Secret == null ||
                    secret.Secret.Length == 0 ||
                    string.IsNullOrWhiteSpace(secret.MessageId))
                {
                    continue;
                }

                conn.InsertOrReplace(new MessageSecretRow
                {
                    Id = secret.MessageId.Trim(),
                    Secret = secret.Secret,
                    CreatedAtUtc = now
                });
            }
        }

        /// <summary>
        /// Edits that arrived before their original, keyed by <see cref="HistoryMessageRow.MakeId"/>.
        /// Null when there are none (the common case: one cheap count, no per-row lookups).
        /// </summary>
        private static Dictionary<string, HistoryPendingEditRow> LoadPendingEdits(SQLiteConnection conn)
        {
            if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM history_pending_edit") == 0)
            {
                return null;
            }

            var map = new Dictionary<string, HistoryPendingEditRow>(StringComparer.Ordinal);
            foreach (HistoryPendingEditRow pending in conn.Table<HistoryPendingEditRow>())
            {
                if (pending?.Id != null)
                {
                    map[pending.Id] = pending;
                }
            }

            return map;
        }

        private static void ApplyPendingEdit(
            SQLiteConnection conn,
            Dictionary<string, HistoryPendingEditRow> pendingEdits,
            HistoryMessageRow row,
            HashSet<string> pendingApplied)
        {
            HistoryPendingEditRow pending;
            if (pendingEdits == null || !pendingEdits.TryGetValue(row.Id, out pending))
            {
                return;
            }

            if (!row.IsRevoked && pending.Text != null)
            {
                row.Body = pending.Text;
                row.IsEdited = true;
                pendingApplied.Add(row.Id);
            }

            conn.Delete<HistoryPendingEditRow>(pending.Id);
            pendingEdits.Remove(pending.Id);
        }

        public async Task<IReadOnlyList<CachedMediaEntry>> ListCachedMediaAsync()
        {
            await InitializeAsync().ConfigureAwait(false);
            List<HistoryMessageRow> rows = await Reader.QueryAsync<HistoryMessageRow>(
                "SELECT ChatJid, MessageId, MediaLocalUri, MediaPosterUri FROM history_message " +
                "WHERE IFNULL(flag_deleted, 0) = 0 AND (" +
                "(MediaLocalUri IS NOT NULL AND MediaLocalUri != '') OR " +
                "(MediaPosterUri IS NOT NULL AND MediaPosterUri != ''))").ConfigureAwait(false);
            var list = new List<CachedMediaEntry>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                list.Add(new CachedMediaEntry
                {
                    ChatJid = rows[i].ChatJid,
                    MessageId = rows[i].MessageId,
                    LocalUri = rows[i].MediaLocalUri,
                    PosterUri = rows[i].MediaPosterUri
                });
            }

            return list;
        }

        public async Task MarkMediaDeletedAsync(IReadOnlyList<CachedMediaEntry> entries)
        {
            if (entries == null || entries.Count == 0)
            {
                return;
            }

            await InitializeAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _connection.RunInTransactionAsync(conn =>
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        CachedMediaEntry entry = entries[i];
                        if (entry == null ||
                            string.IsNullOrWhiteSpace(entry.ChatJid) ||
                            string.IsNullOrWhiteSpace(entry.MessageId))
                        {
                            continue;
                        }

                        conn.Execute(
                            "UPDATE history_message SET flag_deleted = 1 WHERE ChatJid = ? AND MessageId = ?",
                            entry.ChatJid,
                            entry.MessageId);
                    }
                }).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async Task<bool> IsMediaDeletedAsync(string chatJid, string messageId)
        {
            if (string.IsNullOrWhiteSpace(chatJid) || string.IsNullOrWhiteSpace(messageId))
            {
                return false;
            }

            await InitializeAsync().ConfigureAwait(false);
            int flag = await _connection.ExecuteScalarAsync<int>(
                "SELECT IFNULL(flag_deleted, 0) FROM history_message WHERE ChatJid = ? AND MessageId = ? LIMIT 1",
                chatJid,
                messageId).ConfigureAwait(false);
            return flag != 0;
        }

        // .NET Native strips metadata from private row types ("Required Public" in Default.rd.xml),
        // so column detection must not map PRAGMA rows; an existing column is the expected outcome.
        private async Task EnsureFlagDeletedColumnAsync()
        {
            try
            {
                await _connection.ExecuteAsync(
                    "ALTER TABLE history_message ADD COLUMN flag_deleted INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
            }
            catch (SQLiteException ex) when (
                ex.Message != null &&
                ex.Message.IndexOf("duplicate column name", StringComparison.OrdinalIgnoreCase) >= 0)
            {
            }
        }

        private async Task EnsureIsAnimatedColumnAsync()
        {
            try
            {
                await _connection.ExecuteAsync(
                    "ALTER TABLE history_message ADD COLUMN IsAnimated INTEGER NOT NULL DEFAULT 0").ConfigureAwait(false);
            }
            catch (SQLiteException ex) when (
                ex.Message != null &&
                ex.Message.IndexOf("duplicate column name", StringComparison.OrdinalIgnoreCase) >= 0)
            {
            }
        }

        /// <summary>Nullable column — old rows stay NULL and the UI ignores them.</summary>
        private async Task EnsureIsReadColumnAsync()
        {
            try
            {
                await _connection.ExecuteAsync(
                    "ALTER TABLE history_message ADD COLUMN IsRead INTEGER NULL").ConfigureAwait(false);
            }
            catch (SQLiteException ex) when (
                ex.Message != null &&
                ex.Message.IndexOf("duplicate column name", StringComparison.OrdinalIgnoreCase) >= 0)
            {
            }
        }

        public async Task MarkInboundReadAsync(IReadOnlyList<string> chatJids)
        {
            if (chatJids == null || chatJids.Count == 0)
            {
                return;
            }

            await InitializeAsync().ConfigureAwait(false);
            await EnsureIsReadColumnAsync().ConfigureAwait(false);

            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < chatJids.Count; i++)
            {
                string key = JidHelper.Normalize(chatJids[i]);
                if (string.IsNullOrWhiteSpace(key) || !seen.Add(key))
                {
                    continue;
                }

                keys.Add(key);
            }

            if (keys.Count == 0)
            {
                return;
            }

            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var sql = new StringBuilder(
                    "UPDATE history_message SET IsRead = 1 WHERE IsFromMe = 0 AND (IsRead IS NULL OR IsRead = 0) AND ChatJid IN (");
                var args = new object[keys.Count];
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        sql.Append(',');
                    }

                    sql.Append('?');
                    args[i] = keys[i];
                }

                sql.Append(')');
                await _connection.ExecuteAsync(sql.ToString(), args).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async Task<int> PromoteOutgoingSendStatesAsync(
            IReadOnlyList<KeyValuePair<string, MessageSendState>> states)
        {
            if (states == null || states.Count == 0)
            {
                return 0;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            int failed = (int)MessageSendState.Failed;
            int changed = 0;
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _connection.RunInTransactionAsync(conn =>
                {
                    for (int i = 0; i < states.Count; i++)
                    {
                        string messageId = states[i].Key;
                        if (string.IsNullOrEmpty(messageId))
                        {
                            continue;
                        }

                        int target = (int)states[i].Value;
                        changed += conn.Execute(
                            "UPDATE history_message SET SendState = ? " +
                            "WHERE MessageId = ? AND IsFromMe = 1 AND (SendState < ? OR SendState = ?)",
                            target,
                            messageId,
                            target,
                            failed);
                    }
                }).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            return changed;
        }

        public async Task<IReadOnlyList<PendingOutgoingText>> ListPendingOutgoingTextsAsync(int limit = 200)
        {
            if (limit <= 0)
            {
                return Array.Empty<PendingOutgoingText>();
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            try
            {
                List<HistoryMessageRow> rows = await Reader.QueryAsync<HistoryMessageRow>(
                    "SELECT ChatJid, MessageId, Body, TimestampUtc, MentionedJids, " +
                    "QuotedMessageId, QuotedParticipantJid, QuotedBody, IsForwarded " +
                    "FROM history_message " +
                    "WHERE IsFromMe = 1 AND SendState = ? AND Kind = ? " +
                    "AND MessageId IS NOT NULL AND Body IS NOT NULL AND TRIM(Body) != '' " +
                    "ORDER BY TimestampUtc ASC LIMIT ?",
                    (int)MessageSendState.Pending,
                    (int)ChatPreviewKind.Text,
                    limit).ConfigureAwait(false);

                if (rows == null || rows.Count == 0)
                {
                    return Array.Empty<PendingOutgoingText>();
                }

                var list = new List<PendingOutgoingText>(rows.Count);
                for (int i = 0; i < rows.Count; i++)
                {
                    HistoryMessageRow row = rows[i];
                    list.Add(new PendingOutgoingText
                    {
                        ChatJid = row.ChatJid,
                        MessageId = row.MessageId,
                        Body = row.Body,
                        TimestampUtc = row.TimestampUtc ?? DateTime.MinValue,
                        MentionedJidsCsv = row.MentionedJids,
                        QuotedMessageId = row.QuotedMessageId,
                        QuotedParticipantJid = row.QuotedParticipantJid,
                        QuotedBody = row.QuotedBody,
                        IsForwarded = row.IsForwarded
                    });
                }

                return list;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HistoryMessageStore] ListPendingOutgoingTexts failed: " + ex.Message);
                return Array.Empty<PendingOutgoingText>();
            }
        }

        private static HistoryMessageRow ToRow(HistoryMessage model)
        {
            return new HistoryMessageRow
            {
                Id = HistoryMessageRow.MakeId(model.ChatJid, model.MessageId),
                ChatJid = model.ChatJid,
                MessageId = model.MessageId,
                IsFromMe = model.IsFromMe,
                IsRead = model.IsRead,
                ParticipantJid = model.ParticipantJid,
                SenderName = model.SenderName,
                Body = model.Body,
                Kind = (int)model.Kind,
                SendState = (int)model.SendState,
                LocalMediaBatchId = model.LocalMediaBatchId,
                LocalMediaBatchIndex = model.LocalMediaBatchIndex,
                LocalMediaBatchCount = model.LocalMediaBatchCount,
                MediaUrl = model.MediaUrl,
                MediaDirectPath = model.MediaDirectPath,
                MediaKeyBase64 = model.MediaKeyBase64,
                MediaFileEncSha256Base64 = model.MediaFileEncSha256Base64,
                MediaMimeType = model.MediaMimeType,
                MediaDurationSeconds = model.MediaDurationSeconds,
                MediaFileName = model.MediaFileName,
                MediaFileLengthBytes = model.MediaFileLengthBytes,
                IsVoiceNote = model.IsVoiceNote,
                IsAnimated = model.IsAnimated,
                IsRevoked = model.IsRevoked,
                IsEdited = model.IsEdited,
                IsForwarded = model.IsForwarded,
                IsPinned = model.IsPinned,
                PinnedAtUtc = model.PinnedAtUtc,
                PinExpiresAtUtc = model.PinExpiresAtUtc,
                QuotedMessageId = model.QuotedMessageId,
                QuotedChatJid = model.QuotedChatJid,
                QuotedParticipantJid = model.QuotedParticipantJid,
                QuotedSenderName = model.QuotedSenderName,
                QuotedBody = model.QuotedBody,
                QuotedKind = (int)model.QuotedKind,
                MediaLocalUri = model.MediaLocalUri,
                FlagDeleted = model.FlagDeleted,
                MediaPosterUri = model.MediaPosterUri,
                MentionedJids = JoinMentionedJids(model.MentionedJids),
                TimestampUtc = model.TimestampUtc,
                SyncId = model.SyncId ?? string.Empty,
                SyncType = model.SyncType ?? string.Empty,
                UpdatedAtUtc = model.UpdatedAtUtc == default ? DateTime.UtcNow : model.UpdatedAtUtc
            };
        }

        private static HistoryMessage ToModel(HistoryMessageRow row)
        {
            if (row == null)
            {
                return null;
            }

            ChatPreviewKind kind = ChatPreviewKind.Text;
            if (row.Kind >= (int)ChatPreviewKind.Text && row.Kind <= (int)ChatPreviewKind.CallEvent)
            {
                kind = (ChatPreviewKind)row.Kind;
            }

            ChatPreviewKind quotedKind = ChatPreviewKind.Text;
            if (row.QuotedKind >= (int)ChatPreviewKind.Text && row.QuotedKind <= (int)ChatPreviewKind.CallEvent)
            {
                quotedKind = (ChatPreviewKind)row.QuotedKind;
            }

            MessageSendState sendState = MessageSendState.NotApplicable;
            if (row.SendState >= (int)MessageSendState.NotApplicable &&
                row.SendState <= (int)MessageSendState.Failed)
            {
                sendState = (MessageSendState)row.SendState;
            }

            return new HistoryMessage
            {
                ChatJid = row.ChatJid,
                MessageId = row.MessageId,
                IsFromMe = row.IsFromMe,
                IsRead = row.IsRead,
                ParticipantJid = row.ParticipantJid,
                SenderName = row.SenderName,
                Body = row.Body,
                Kind = kind,
                SendState = sendState,
                LocalMediaBatchId = row.LocalMediaBatchId,
                LocalMediaBatchIndex = row.LocalMediaBatchIndex,
                LocalMediaBatchCount = row.LocalMediaBatchCount,
                MediaUrl = row.MediaUrl,
                MediaDirectPath = row.MediaDirectPath,
                MediaKeyBase64 = row.MediaKeyBase64,
                MediaFileEncSha256Base64 = row.MediaFileEncSha256Base64,
                MediaMimeType = row.MediaMimeType,
                MediaDurationSeconds = row.MediaDurationSeconds,
                MediaFileName = row.MediaFileName,
                MediaFileLengthBytes = row.MediaFileLengthBytes,
                IsVoiceNote = row.IsVoiceNote,
                IsAnimated = row.IsAnimated,
                IsRevoked = row.IsRevoked,
                IsEdited = row.IsEdited,
                IsForwarded = row.IsForwarded,
                IsPinned = row.IsPinned,
                PinnedAtUtc = row.PinnedAtUtc,
                PinExpiresAtUtc = row.PinExpiresAtUtc,
                QuotedMessageId = row.QuotedMessageId,
                QuotedChatJid = row.QuotedChatJid,
                QuotedParticipantJid = row.QuotedParticipantJid,
                QuotedSenderName = row.QuotedSenderName,
                QuotedBody = row.QuotedBody,
                QuotedKind = quotedKind,
                MediaLocalUri = row.MediaLocalUri,
                MediaPosterUri = row.MediaPosterUri,
                MentionedJids = SplitMentionedJids(row.MentionedJids),
                TimestampUtc = row.TimestampUtc,
                SyncId = row.SyncId,
                SyncType = row.SyncType,
                UpdatedAtUtc = row.UpdatedAtUtc
            };
        }

        private static string JoinMentionedJids(IReadOnlyList<string> jids)
        {
            if (jids == null || jids.Count == 0)
            {
                return null;
            }

            var sb = new StringBuilder();
            for (int i = 0; i < jids.Count; i++)
            {
                string jid = jids[i];
                if (string.IsNullOrWhiteSpace(jid))
                {
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.Append(',');
                }

                sb.Append(jid.Trim());
            }

            return sb.Length == 0 ? null : sb.ToString();
        }

        private static List<string> SplitMentionedJids(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string[] parts = raw.Split(',');
            var list = new List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string jid = parts[i] != null ? parts[i].Trim() : null;
                if (!string.IsNullOrEmpty(jid))
                {
                    list.Add(jid);
                }
            }

            return list.Count == 0 ? null : list;
        }

        private static HistoryMessageReaction ToReactionModel(HistoryMessageReactionRow row)
        {
            return new HistoryMessageReaction
            {
                ChatJid = row.ChatJid,
                MessageId = row.MessageId,
                ReactorJid = row.ReactorJid,
                ReactorName = row.ReactorName,
                Emoji = row.Emoji,
                FromMe = row.FromMe,
                ReactionMessageId = row.ReactionMessageId,
                TimestampUtc = row.TimestampUtc
            };
        }
    }
}
