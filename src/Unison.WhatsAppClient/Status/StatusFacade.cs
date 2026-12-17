// =============================================================================
// StatusFacade
//
// Active WhatsApp Status (status@broadcast): authors for the list, items for
// the viewer, on-demand media via IMessageService. HistoryFacade still writes
// history chunks into IHistoryStatusStore; this façade reads and ingests live.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Status
{
    public sealed class StatusFacade : IStatusWireIngress
    {
        private readonly IHistoryStatusStore _store;
        private readonly IPersonStore _people;
        private readonly IMessageService _messages;
        private readonly IStatusThumbnailMaterializer _thumbs;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IStatusWireActions _wire;
        private readonly IJidResolver _jids;
        private readonly IMediaCache _cache;

        /// <summary>Wire mime of a published image Status (bytes are sent as JPEG).</summary>
        private const string StatusImageMime = "image/jpeg";

        /// <summary>Wire mime of a published video Status when the picker gave none.</summary>
        private const string DefaultStatusVideoMime = "video/mp4";

        public StatusFacade(
            IHistoryStatusStore store,
            IPersonStore people,
            IMessageService messages,
            IStatusThumbnailMaterializer thumbs,
            IRuntimeDiagnostics diagnostics = null,
            IStatusWireActions wire = null,
            IJidResolver jids = null,
            IMediaCache cache = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _people = people ?? throw new ArgumentNullException(nameof(people));
            // Media download only — publish / list / ingest tolerate a null (tests + early boot).
            _messages = messages;
            _thumbs = thumbs ?? throw new ArgumentNullException(nameof(thumbs));
            _diagnostics = diagnostics;
            _wire = wire;
            _jids = jids;
            _cache = cache;
            _store.Changed += Store_Changed;
        }

        public event EventHandler StatusUpdated;

        /// <inheritdoc />
        public Task IngestLiveFromDecryptedAsync(IncomingLiveStatusRequest request)
        {
            if (request?.Message == null)
            {
                return Task.CompletedTask;
            }

            string author = IncomingLiveStatusAuthor.Resolve(
                JidHelper.Normalize(request.ParticipantJid),
                request.IsFromMe,
                JidHelper.Normalize(request.SelfJid));

            if (string.IsNullOrWhiteSpace(author))
            {
                Debug.WriteLine("[StatusFacade] Live status skipped: no author id=" + request.MessageId);
                return Task.CompletedTask;
            }

            HistoryStatus row = HistoryStatusBuilder.FromLive(
                author,
                request.MessageId,
                request.IsFromMe,
                request.PushName,
                request.Timestamp,
                request.Message);
            if (row == null)
            {
                string gaps = StatusItemDiagnostics.DescribeProtoGaps(request.Message);
                Debug.WriteLine(
                    "[StatusFacade] Live status dropped id=" + request.MessageId +
                    "; author=" + author + "; " + gaps);
                _diagnostics?.Write(
                    "status",
                    "live-dropped",
                    "id=" + request.MessageId + "; author=" + author + "; " + gaps);
                return Task.CompletedTask;
            }

            if (row.IsFromMe)
            {
                StampSelfAuthorAliases(row);
            }

            _diagnostics?.Write(
                "status",
                "live-built",
                StatusItemDiagnostics.DescribeItem(row) + "; " +
                StatusItemDiagnostics.DescribeProtoGaps(request.Message));

            return IngestLiveSafeAsync(row);
        }

        /// <inheritdoc />
        public async Task<string> PublishTextStatusAsync(StatusTextPost post)
        {
            if (post == null || string.IsNullOrWhiteSpace(post.Text))
            {
                throw new ArgumentException("A text Status needs text", nameof(post));
            }

            return await PublishAsync(
                post.RecipientJids,
                recipients => _wire.SendTextStatusAsync(
                    post.Text, post.BackgroundArgb, post.TextArgb, post.Font, recipients),
                (id, self) => PersistOwnPublishedTextAsync(id, post, self)).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<string> PublishImageStatusAsync(StatusMediaPost post)
        {
            if (post == null || post.ImageBytes == null || post.ImageBytes.Length == 0)
            {
                throw new ArgumentException("An image Status needs image bytes", nameof(post));
            }

            return await PublishAsync(
                post.RecipientJids,
                recipients => _wire.SendImageStatusAsync(post.ImageBytes, post.Caption, recipients),
                (id, self) => PersistOwnPublishedImageAsync(id, post, self)).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<string> PublishVideoStatusAsync(StatusVideoPost post)
        {
            if (post == null || post.VideoBytes == null || post.VideoBytes.Length == 0)
            {
                throw new ArgumentException("A video Status needs video bytes", nameof(post));
            }

            string mime = string.IsNullOrWhiteSpace(post.MimeType) ? DefaultStatusVideoMime : post.MimeType.Trim();
            return await PublishAsync(
                post.RecipientJids,
                recipients => _wire.SendVideoStatusAsync(
                    post.VideoBytes,
                    mime,
                    post.Seconds,
                    post.Width,
                    post.Height,
                    post.Thumbnail,
                    post.Caption,
                    recipients),
                (id, self) => PersistOwnPublishedVideoAsync(id, post, mime, self)).ConfigureAwait(false);
        }

        /// <summary>
        /// Shared publish flow: connection / account guards, audience, refusal rollback, then the
        /// local persist (status@broadcast does not echo our own post back on this companion, so
        /// the item is written locally to reload "My status" / the author row).
        /// </summary>
        private async Task<string> PublishAsync(
            IReadOnlyList<string> recipientJids,
            Func<IList<string>, Task<string>> send,
            Func<string, string, Task> persistOwn)
        {
            if (_wire == null || !_wire.CanPublish)
            {
                throw new InvalidOperationException("Not connected: the Status was not published.");
            }

            string self = _jids?.Self?.Id;
            if (string.IsNullOrWhiteSpace(self))
            {
                throw new InvalidOperationException("The account is not ready: the Status was not published.");
            }

            List<string> recipients = StatusRecipientList.Build(recipientJids, self);
            string id;
            try
            {
                id = await send(recipients).ConfigureAwait(false);
            }
            catch (StatusPublishRefusedException refused)
            {
                _diagnostics?.Write(
                    "status",
                    "refused",
                    "error=" + refused.ErrorCode + "; reason=" + refused.Reason +
                    "; recipients=" + recipients.Count);

                // Optimistic local write (or a rare live echo) may already be in "My status".
                // Leaving it there would show a Status nobody received.
                await RollbackOwnItemAsync(refused.MessageId).ConfigureAwait(false);
                throw;
            }

            await persistOwn(id, self).ConfigureAwait(false);

            _diagnostics?.Write(
                "status",
                "published",
                "id=" + id + "; recipients=" + recipients.Count);
            return id;
        }

        /// <summary>
        /// Writes the published text Status into <see cref="IHistoryStatusStore"/> and raises
        /// <see cref="StatusUpdated"/> via store <c>Changed</c>. Safe to call when a later
        /// echo also upserts the same id (merge).
        /// </summary>
        private async Task PersistOwnPublishedTextAsync(string messageId, StatusTextPost post, string selfJid)
        {
            if (string.IsNullOrWhiteSpace(messageId) || post == null)
            {
                return;
            }

            HistoryStatus row = BuildOwnRow(messageId, selfJid);
            if (row == null)
            {
                return;
            }

            row.Body = post.Text?.Trim() ?? string.Empty;
            row.Kind = ChatPreviewKind.Text;
            row.BackgroundArgb = post.BackgroundArgb;
            row.TextArgb = post.TextArgb;
            row.Font = post.Font;
            await PersistOwnRowAsync(row).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes the published image Status locally. The bytes go to <see cref="IMediaCache"/>
        /// when one is available so "My status" shows the picture without a download; without a
        /// cache (or on a write failure) the row is kept with no local URI.
        /// </summary>
        private async Task PersistOwnPublishedImageAsync(string messageId, StatusMediaPost post, string selfJid)
        {
            if (string.IsNullOrWhiteSpace(messageId) || post == null)
            {
                return;
            }

            HistoryStatus row = BuildOwnRow(messageId, selfJid);
            if (row == null)
            {
                return;
            }

            row.Body = post.Caption?.Trim() ?? string.Empty;
            row.Kind = ChatPreviewKind.Image;
            row.MediaMimeType = StatusImageMime;
            row.MediaFileLengthBytes = post.ImageBytes?.Length ?? 0;
            row.MediaLocalUri = await TrySaveOwnMediaAsync(
                MediaCacheKind.Image,
                row.MessageId,
                MediaFileExtensions.ForImage(StatusImageMime),
                post.ImageBytes).ConfigureAwait(false);
            await PersistOwnRowAsync(row).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes the published video Status locally: the clip as <c>MediaLocalUri</c> and the
        /// thumbnail as the poster the list circle and viewer show. Same no-cache rule as images.
        /// </summary>
        private async Task PersistOwnPublishedVideoAsync(
            string messageId,
            StatusVideoPost post,
            string mime,
            string selfJid)
        {
            if (string.IsNullOrWhiteSpace(messageId) || post == null)
            {
                return;
            }

            HistoryStatus row = BuildOwnRow(messageId, selfJid);
            if (row == null)
            {
                return;
            }

            row.Body = post.Caption?.Trim() ?? string.Empty;
            row.Kind = ChatPreviewKind.Video;
            row.MediaMimeType = mime;
            row.MediaDurationSeconds = post.Seconds > 0 ? (uint)post.Seconds : 0u;
            row.MediaFileLengthBytes = post.VideoBytes?.Length ?? 0;
            row.MediaLocalUri = await TrySaveOwnMediaAsync(
                MediaCacheKind.Video,
                row.MessageId,
                MediaFileExtensions.ForVideo(mime),
                post.VideoBytes).ConfigureAwait(false);
            row.MediaPosterUri = await TrySaveOwnMediaAsync(
                MediaCacheKind.VideoPoster,
                row.MessageId + "_poster",
                ".jpg",
                post.Thumbnail).ConfigureAwait(false);
            await PersistOwnRowAsync(row).ConfigureAwait(false);
        }

        private async Task<string> TrySaveOwnMediaAsync(
            MediaCacheKind kind,
            string fileBase,
            string extension,
            byte[] bytes)
        {
            if (_cache == null || bytes == null || bytes.Length == 0)
            {
                return null;
            }

            try
            {
                return await _cache
                    .SaveAsync(kind, fileBase, extension, bytes)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] Own " + kind + " cache write failed file=" + fileBase + ": " + ex.Message);
                _diagnostics?.Write(
                    "status",
                    "local-publish-media-failed",
                    "kind=" + kind + "; file=" + fileBase + "; error=" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Own-post row with author aliases, timestamps and flags; the caller fills the content.
        /// Null when the account has no usable author key yet.
        /// </summary>
        private HistoryStatus BuildOwnRow(string messageId, string selfJid)
        {
            // PN vs LID: list SelfStatus is often the LID author row while Self.Id is PN.
            // Stamp both aliases so GetActiveForAuthor / GetOwnStatuses (IsFromMe) never miss.
            string authorPn = JidHelper.Normalize(selfJid);
            string authorLid = JidHelper.Normalize(_jids?.Self?.Lid);
            if (string.IsNullOrWhiteSpace(authorPn) && string.IsNullOrWhiteSpace(authorLid))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(authorPn) ||
                authorPn.IndexOf("@lid", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                authorPn = JidHelper.Normalize(_jids?.Self?.Id);
                if (JidHelper.TryPhoneFromJid(authorPn) == null)
                {
                    string phone = _jids?.Self?.Phone;
                    if (!string.IsNullOrWhiteSpace(phone))
                    {
                        authorPn = JidHelper.Normalize(phone.Trim() + "@s.whatsapp.net");
                    }
                }
            }

            // Prefer LID as AuthorJid when present — matches existing "My status" rows on companions.
            string author = !string.IsNullOrWhiteSpace(authorLid) ? authorLid : authorPn;
            if (string.IsNullOrWhiteSpace(author))
            {
                return null;
            }

            DateTime now = DateTime.UtcNow;
            return new HistoryStatus
            {
                AuthorJid = author,
                AuthorLid = authorLid,
                AuthorPn = JidHelper.TryPhoneFromJid(authorPn) != null ? authorPn : null,
                MessageId = messageId.Trim(),
                IsFromMe = true,
                TimestampUtc = now,
                ExpiresAtUtc = now.Add(HistoryStatus.Ttl),
                SyncId = string.Empty,
                SyncType = "local-publish",
                UpdatedAtUtc = now,
                IsViewed = true
            };
        }

        private async Task PersistOwnRowAsync(HistoryStatus row)
        {
            try
            {
                await TryIngestLiveAsync(row).ConfigureAwait(false);
                _diagnostics?.Write(
                    "status",
                    "local-publish-persisted",
                    "id=" + row.MessageId + "; author=" + row.AuthorJid);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] Local publish persist failed id=" + row.MessageId + ": " + ex.Message);
                _diagnostics?.Write(
                    "status",
                    "local-publish-persist-failed",
                    "id=" + row.MessageId + "; error=" + ex.Message);
            }
        }

        /// <summary>
        /// Takes the optimistically ingested copy of a refused Status back out. The echo and the
        /// refusal race, so a miss here is normal and must not replace the refusal the caller is
        /// about to see.
        /// </summary>
        private async Task RollbackOwnItemAsync(string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return;
            }

            try
            {
                bool removed = await _store.DeleteOwnItemAsync(messageId).ConfigureAwait(false);
                _diagnostics?.Write(
                    "status",
                    "refused-rollback",
                    "id=" + messageId + "; removed=" + removed);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] Refused rollback failed id=" + messageId + ": " + ex.Message);
                _diagnostics?.Write(
                    "status",
                    "refused-rollback-failed",
                    "id=" + messageId + "; error=" + ex.Message);
            }
        }

        public async Task<IReadOnlyList<StatusAuthorItem>> GetActiveAuthorsAsync()
        {
            IReadOnlyList<HistoryStatus> items = await _store.GetActiveAsync().ConfigureAwait(false);
            if (items == null || items.Count == 0)
            {
                return Array.Empty<StatusAuthorItem>();
            }

            var latestByAuthor = new Dictionary<string, HistoryStatus>(StringComparer.OrdinalIgnoreCase);
            var countByAuthor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var unviewedByAuthor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < items.Count; i++)
            {
                HistoryStatus row = items[i];
                if (row == null || string.IsNullOrWhiteSpace(row.AuthorJid))
                {
                    continue;
                }

                string key = JidHelper.Normalize(row.AuthorJid);
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                int count;
                if (!countByAuthor.TryGetValue(key, out count))
                {
                    count = 0;
                }

                countByAuthor[key] = count + 1;

                if (!row.IsViewed)
                {
                    int unviewed;
                    if (!unviewedByAuthor.TryGetValue(key, out unviewed))
                    {
                        unviewed = 0;
                    }

                    unviewedByAuthor[key] = unviewed + 1;
                }

                HistoryStatus existing;
                if (!latestByAuthor.TryGetValue(key, out existing) ||
                    CompareTimestamp(row.TimestampUtc, existing.TimestampUtc) > 0)
                {
                    latestByAuthor[key] = row;
                }
            }

            var authors = new List<StatusAuthorItem>(latestByAuthor.Count);
            foreach (var pair in latestByAuthor)
            {
                HistoryStatus latest = pair.Value;
                Person person = _people.TryGetCached(pair.Key);
                if (person == null)
                {
                    person = await _people.GetAsync(pair.Key).ConfigureAwait(false);
                }

                int itemCount;
                if (!countByAuthor.TryGetValue(pair.Key, out itemCount))
                {
                    itemCount = 1;
                }

                int unviewedCount;
                if (!unviewedByAuthor.TryGetValue(pair.Key, out unviewedCount))
                {
                    unviewedCount = 0;
                }

                // WhatsApp list shows the latest status media thumb in the circle when present;
                // profile avatar is only the fallback (Baileys/proto jpegThumbnail → MediaLocalUri /
                // MediaPosterUri after materialize).
                string listThumb = ResolveListThumbUri(latest);
                bool isText = latest.Kind == ChatPreviewKind.Text;
                authors.Add(new StatusAuthorItem
                {
                    Jid = pair.Key,
                    DisplayName = ResolveDisplayName(person, latest, pair.Key),
                    AvatarUrl = !string.IsNullOrWhiteSpace(listThumb)
                        ? listThumb
                        : (person != null ? person.AvatarUrl : null),
                    ViewState = unviewedCount > 0
                        ? StatusViewState.Recent
                        : StatusViewState.Viewed,
                    LatestTimestampUtc = latest.TimestampUtc,
                    ItemCount = itemCount,
                    LatestKind = latest.Kind,
                    BackgroundArgb = isText ? latest.BackgroundArgb : 0u,
                    TextArgb = isText ? latest.TextArgb : 0u,
                    PreviewBody = isText ? TruncateListPreview(latest.Body) : null
                });
            }

            authors.Sort((a, b) => CompareTimestamp(b.LatestTimestampUtc, a.LatestTimestampUtc));
            return authors;
        }

        public async Task<IReadOnlyList<HistoryStatus>> GetActiveForAuthorAsync(string authorJid)
        {
            IReadOnlyList<HistoryStatus> newestFirst =
                await _store.GetActiveForAuthorAsync(authorJid).ConfigureAwait(false);
            if (newestFirst == null || newestFirst.Count == 0)
            {
                _diagnostics?.Write(
                    "status",
                    "store-author-empty",
                    "author=" + (authorJid ?? "-"));
                return Array.Empty<HistoryStatus>();
            }

            _diagnostics?.Write(
                "status",
                "store-author-hit",
                "author=" + (authorJid ?? "-") + "; count=" + newestFirst.Count);

            var oldestFirst = new List<HistoryStatus>(newestFirst.Count);
            for (int i = newestFirst.Count - 1; i >= 0; i--)
            {
                oldestFirst.Add(newestFirst[i]);
            }

            return oldestFirst;
        }

        public async Task<string> EnsureMediaAsync(HistoryStatus status)
        {
            _diagnostics?.Write(
                "status",
                "ensure-media-start",
                StatusItemDiagnostics.DescribeItem(status));

            ChatMessage message = HistoryStatusMapper.ToChatMessage(status);
            if (message == null)
            {
                _diagnostics?.Write(
                    "status",
                    "ensure-media-unmap",
                    "id=" + (status?.MessageId ?? "-"));
                return StatusMediaDisplay.ResolveUri(null, status);
            }

            if (string.IsNullOrWhiteSpace(status.MediaKeyBase64) &&
                string.IsNullOrWhiteSpace(status.MediaUrl) &&
                string.IsNullOrWhiteSpace(status.MediaDirectPath) &&
                string.IsNullOrWhiteSpace(status.MediaLocalUri) &&
                string.IsNullOrWhiteSpace(status.MediaPosterUri))
            {
                _diagnostics?.Write(
                    "status",
                    "ensure-media-no-keys",
                    StatusItemDiagnostics.DescribeItem(status));
            }

            string downloaded = null;
            try
            {
                if (_messages == null)
                {
                    _diagnostics?.Write(
                        "status",
                        "ensure-media-no-messages",
                        StatusItemDiagnostics.DescribeItem(status));
                }
                else if (message.Kind == ChatMessageKind.Video)
                {
                    downloaded = await _messages.EnsureVideoAvailableAsync(message).ConfigureAwait(false);
                }
                else if (message.Kind == ChatMessageKind.Image || message.Kind == ChatMessageKind.Sticker)
                {
                    downloaded = await _messages.EnsureImageAvailableAsync(message).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] EnsureMedia failed id=" + status.MessageId + ": " + ex.Message);
                _diagnostics?.RecordException(
                    "status",
                    "ensure-media-fail",
                    ex,
                    "id=" + status.MessageId);
                downloaded = null;
            }

            if (!string.IsNullOrWhiteSpace(downloaded) &&
                !HistoryMessageMapper.IsThumbCacheUri(downloaded))
            {
                // Keep the protocol thumb for the list circle when full media lands on
                // MediaLocalUri (ResolveListThumbUri prefers MediaPosterUri first).
                if (HistoryMessageMapper.IsThumbCacheUri(status.MediaLocalUri) &&
                    string.IsNullOrWhiteSpace(status.MediaPosterUri))
                {
                    status.MediaPosterUri = status.MediaLocalUri;
                }

                status.MediaLocalUri = downloaded;
                if (message.Kind == ChatMessageKind.Video &&
                    !string.IsNullOrWhiteSpace(message.VideoPosterUri))
                {
                    status.MediaPosterUri = message.VideoPosterUri;
                }

                try
                {
                    await _store.UpsertManyAsync(new[] { status }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[StatusFacade] Persist media uri failed id=" + status.MessageId + ": " + ex.Message);
                }

                _diagnostics?.Write(
                    "status",
                    "ensure-media-ok",
                    "id=" + status.MessageId + "; uri=" + downloaded);
                return downloaded;
            }

            string fallback = StatusMediaDisplay.ResolveUri(downloaded, status);
            _diagnostics?.Write(
                "status",
                "ensure-media-fallback",
                "id=" + status.MessageId +
                "; downloaded=" + (downloaded ?? "-") +
                "; fallback=" + (fallback ?? "-"));
            return fallback;
        }

        /// <inheritdoc />
        public async Task RecordViewersAsync(IEnumerable<string> messageIds, string viewerJid, DateTime viewedAtUtc)
        {
            if (messageIds == null || string.IsNullOrWhiteSpace(viewerJid))
            {
                return;
            }

            foreach (string id in messageIds)
            {
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                try
                {
                    bool added = await _store.RecordViewerAsync(id, viewerJid, viewedAtUtc).ConfigureAwait(false);
                    if (added)
                    {
                        _diagnostics?.Write(
                            "status",
                            "viewer-recorded",
                            "id=" + id + "; viewer=" + viewerJid);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[StatusFacade] Record viewer failed id=" + id + ": " + ex.Message);
                    _diagnostics?.RecordException("status", "viewer-record-fail", ex, "id=" + id);
                }
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<OwnStatusItem>> GetOwnStatusesAsync(string selfJid)
        {
            // Own posts may be keyed by PN or LID across devices — do not rely on a single author key.
            IReadOnlyList<HistoryStatus> active =
                await _store.GetActiveAsync().ConfigureAwait(false);
            if (active == null || active.Count == 0)
            {
                return Array.Empty<OwnStatusItem>();
            }

            var newestFirst = new List<HistoryStatus>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < active.Count; i++)
            {
                HistoryStatus row = active[i];
                if (row == null || string.IsNullOrWhiteSpace(row.MessageId))
                {
                    continue;
                }

                // IsFromMe, or author stored under a self PN/LID key (split aliases).
                bool mine = row.IsFromMe ||
                    IsOwnAuthor(row.AuthorJid, selfJid) ||
                    IsOwnAuthor(row.AuthorLid, selfJid) ||
                    IsOwnAuthor(row.AuthorPn, selfJid);
                if (!mine || !seenIds.Add(row.MessageId.Trim()))
                {
                    continue;
                }

                newestFirst.Add(row);
            }

            newestFirst.Sort((a, b) => CompareTimestamp(b.TimestampUtc, a.TimestampUtc));
            if (newestFirst.Count == 0)
            {
                return Array.Empty<OwnStatusItem>();
            }

            var ids = new List<string>(newestFirst.Count);
            for (int i = 0; i < newestFirst.Count; i++)
            {
                ids.Add(newestFirst[i].MessageId);
            }

            IReadOnlyDictionary<string, int> counts =
                await _store.GetViewerCountsAsync(ids).ConfigureAwait(false);

            var items = new List<OwnStatusItem>(newestFirst.Count);
            for (int i = 0; i < newestFirst.Count; i++)
            {
                HistoryStatus status = newestFirst[i];
                int viewCount;
                if (counts == null || !counts.TryGetValue(status.MessageId, out viewCount))
                {
                    viewCount = 0;
                }

                bool isText = status.Kind == ChatPreviewKind.Text;
                items.Add(new OwnStatusItem
                {
                    MessageId = status.MessageId,
                    AuthorJid = status.AuthorJid,
                    Kind = status.Kind,
                    ThumbnailUri = ResolveListThumbUri(status),
                    Body = isText ? TruncateListPreview(status.Body) : null,
                    BackgroundArgb = isText ? status.BackgroundArgb : 0u,
                    TextArgb = isText ? status.TextArgb : 0u,
                    TimestampUtc = status.TimestampUtc,
                    ViewCount = viewCount
                });
            }

            return items;
        }

        private bool IsOwnAuthor(string authorJid, string selfJid)
        {
            if (string.IsNullOrWhiteSpace(authorJid))
            {
                return false;
            }

            if (_jids != null && _jids.IsSelfLinked(authorJid))
            {
                return true;
            }

            string key = JidHelper.Normalize(authorJid);
            string self = JidHelper.Normalize(selfJid);
            if (!string.IsNullOrWhiteSpace(self) &&
                string.Equals(key, self, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string lid = JidHelper.Normalize(_jids?.Self?.Lid);
            string pn = JidHelper.Normalize(_jids?.Self?.Id);
            return (!string.IsNullOrWhiteSpace(lid) &&
                    string.Equals(key, lid, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrWhiteSpace(pn) &&
                    string.Equals(key, pn, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Fills AuthorLid / AuthorPn so PN-keyed own posts still resolve via the LID self row.</summary>
        private void StampSelfAuthorAliases(HistoryStatus row)
        {
            if (row == null || _jids?.Self == null)
            {
                return;
            }

            string lid = JidHelper.Normalize(_jids.Self.Lid);
            string pn = JidHelper.Normalize(_jids.Self.Id);
            if (JidHelper.TryPhoneFromJid(pn) == null)
            {
                string phone = _jids.Self.Phone;
                if (!string.IsNullOrWhiteSpace(phone))
                {
                    pn = JidHelper.Normalize(phone.Trim() + "@s.whatsapp.net");
                }
                else
                {
                    pn = null;
                }
            }

            if (string.IsNullOrWhiteSpace(row.AuthorLid) && !string.IsNullOrWhiteSpace(lid))
            {
                row.AuthorLid = lid;
            }

            if (string.IsNullOrWhiteSpace(row.AuthorPn) && !string.IsNullOrWhiteSpace(pn))
            {
                row.AuthorPn = pn;
            }
        }

        public async Task MarkViewedAsync(string authorJid, string messageId)
        {
            try
            {
                bool changed = await _store.MarkViewedAsync(authorJid, messageId).ConfigureAwait(false);
                if (changed)
                {
                    _diagnostics?.Write(
                        "status",
                        "marked-viewed",
                        "author=" + (authorJid ?? "-") + "; id=" + (messageId ?? "-"));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] MarkViewed failed: " + ex.Message);
                _diagnostics?.RecordException(
                    "status",
                    "mark-viewed-fail",
                    ex,
                    "author=" + (authorJid ?? "-"));
            }
        }

        /// <inheritdoc />
        public string ResolveMediaDisplayUri(string downloadedUri, HistoryStatus item)
        {
            return StatusMediaDisplay.ResolveUri(downloadedUri, item);
        }

        /// <inheritdoc />
        public bool ShowStatusAsVideo(ChatPreviewKind kind, string displayUri)
        {
            return StatusMediaDisplay.ShowAsVideo(kind, displayUri);
        }

        /// <inheritdoc />
        public bool ShowStatusAsImage(ChatPreviewKind kind, string displayUri)
        {
            return StatusMediaDisplay.ShowAsImage(kind, displayUri);
        }

        /// <inheritdoc />
        public string DescribeStatusItem(HistoryStatus item, int index = -1)
        {
            return StatusItemDiagnostics.DescribeItem(item, index);
        }

        private async Task IngestLiveSafeAsync(HistoryStatus row)
        {
            try
            {
                await TryIngestLiveAsync(row).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] Live status ingest failed: " + ex.Message);
            }
        }

        private async Task<bool> TryIngestLiveAsync(HistoryStatus item)
        {
            if (item == null ||
                string.IsNullOrWhiteSpace(item.AuthorJid) ||
                string.IsNullOrWhiteSpace(item.MessageId))
            {
                return false;
            }

            if (item.IsExpired(DateTime.UtcNow))
            {
                _diagnostics?.Write(
                    "status",
                    "live-expired",
                    StatusItemDiagnostics.DescribeItem(item));
                return false;
            }

            _diagnostics?.Write(
                "status",
                "live-ingest",
                StatusItemDiagnostics.DescribeItem(item));

            try
            {
                await _thumbs.MaterializeAsync(new List<HistoryStatus> { item }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StatusFacade] Live status thumb failed: " + ex.Message);
            }

            await _store.UpsertManyAsync(new[] { item }).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Protocol thumb already on disk (poster for video, local thumb for image/sticker).
        /// Full media URIs are not used for the list circle.
        /// </summary>
        private static string TruncateListPreview(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return string.Empty;
            }

            string trimmed = body.Trim();
            const int maxChars = 80;
            if (trimmed.Length <= maxChars)
            {
                return trimmed;
            }

            return trimmed.Substring(0, maxChars).TrimEnd() + "…";
        }

        private static string ResolveListThumbUri(HistoryStatus latest)
        {
            if (latest == null)
            {
                return null;
            }

            if (latest.Kind == ChatPreviewKind.Text)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(latest.MediaPosterUri))
            {
                return latest.MediaPosterUri.Trim();
            }

            if (!string.IsNullOrWhiteSpace(latest.MediaLocalUri) &&
                HistoryMessageMapper.IsThumbCacheUri(latest.MediaLocalUri))
            {
                return latest.MediaLocalUri.Trim();
            }

            // Image status often stores the proto thumb as MediaLocalUri without the _thumb suffix
            // when it is the only local file yet.
            if (latest.Kind == ChatPreviewKind.Image || latest.Kind == ChatPreviewKind.Sticker)
            {
                if (!string.IsNullOrWhiteSpace(latest.MediaLocalUri))
                {
                    return latest.MediaLocalUri.Trim();
                }
            }

            return null;
        }

        private void Store_Changed(object sender, EventArgs e)
        {
            StatusUpdated?.Invoke(this, EventArgs.Empty);
        }

        private static string ResolveDisplayName(Person person, HistoryStatus latest, string jid)
        {
            if (person != null && !string.IsNullOrWhiteSpace(person.Name))
            {
                return person.Name.Trim();
            }

            if (latest != null && !string.IsNullOrWhiteSpace(latest.PushName))
            {
                return latest.PushName.Trim();
            }

            string phone = JidHelper.TryPhoneFromJid(jid);
            if (!string.IsNullOrWhiteSpace(phone))
            {
                return phone;
            }

            return jid ?? string.Empty;
        }

        private static int CompareTimestamp(DateTime? left, DateTime? right)
        {
            if (left.HasValue && right.HasValue)
            {
                return DateTime.Compare(left.Value, right.Value);
            }

            if (left.HasValue)
            {
                return 1;
            }

            if (right.HasValue)
            {
                return -1;
            }

            return 0;
        }
    }
}
