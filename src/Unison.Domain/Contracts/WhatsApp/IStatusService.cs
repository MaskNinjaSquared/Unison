using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts.WhatsApp
{
    /// <summary>
    /// Active WhatsApp Status (24h stories): authors, items, on-demand media.
    /// Persistence of history chunks stays on <c>HistoryFacade</c>; this façade reads
    /// <see cref="IHistoryStatusStore"/> and ingests live status@broadcast items.
    /// </summary>
    public interface IStatusService
    {
        /// <summary>A chunk or live item changed <c>history_status</c> — reload the list.</summary>
        event EventHandler StatusUpdated;

        /// <summary>People with unexpired Status, newest activity first. One row per author.</summary>
        Task<IReadOnlyList<StatusAuthorItem>> GetActiveAuthorsAsync();

        /// <summary>Unexpired items for one author, oldest → newest (viewer order).</summary>
        Task<IReadOnlyList<HistoryStatus>> GetActiveForAuthorAsync(string authorJid);

        /// <summary>
        /// Maps the item to a <see cref="ChatMessage"/> and downloads via
        /// <see cref="IMessageService"/> (same keys as chat media). Returns a local URI or null.
        /// </summary>
        Task<string> EnsureMediaAsync(HistoryStatus status);

        /// <summary>
        /// Records that this Status item was shown in the viewer (local <see cref="StatusViewState"/>).
        /// </summary>
        Task MarkViewedAsync(string authorJid, string messageId);

        /// <summary>
        /// A status@broadcast read/played receipt from another account: counts one view of each
        /// of the account's own Status items in <paramref name="messageIds"/>.
        /// </summary>
        Task RecordViewersAsync(IEnumerable<string> messageIds, string viewerJid, DateTime viewedAtUtc);

        /// <summary>The account's own unexpired Status items, newest first, with view counts.</summary>
        Task<IReadOnlyList<OwnStatusItem>> GetOwnStatusesAsync(string selfJid);

        /// <summary>
        /// URI the Status viewer should bind: downloaded media, else poster/thumb already on disk.
        /// </summary>
        string ResolveMediaDisplayUri(string downloadedUri, HistoryStatus item);

        /// <summary>True when the viewer should use a video surface for this URI.</summary>
        bool ShowStatusAsVideo(ChatPreviewKind kind, string displayUri);

        /// <summary>True when the viewer should use an image surface for this URI.</summary>
        bool ShowStatusAsImage(ChatPreviewKind kind, string displayUri);

        /// <summary>Compact Status metadata line for runtime diagnostics.</summary>
        string DescribeStatusItem(HistoryStatus item, int index = -1);

        /// <summary>
        /// Publishes a text Status to <see cref="StatusTextPost.RecipientJids"/> plus the
        /// account's own devices. Throws when not connected or when there is nobody to send to.
        /// On success, persists the item locally (status@broadcast does not echo own posts on
        /// this companion) and raises <see cref="StatusUpdated"/> so the list refreshes.
        /// </summary>
        Task<string> PublishTextStatusAsync(StatusTextPost post);

        /// <summary>
        /// Publishes an image Status with the same audience, refusal and local-persist rules as
        /// <see cref="PublishTextStatusAsync"/>.
        /// </summary>
        Task<string> PublishImageStatusAsync(StatusMediaPost post);

        /// <summary>
        /// Publishes a video Status (sent as picked: no trim, no transcode) with the same
        /// audience, refusal and local-persist rules as <see cref="PublishTextStatusAsync"/>.
        /// </summary>
        Task<string> PublishVideoStatusAsync(StatusVideoPost post);
    }
}
