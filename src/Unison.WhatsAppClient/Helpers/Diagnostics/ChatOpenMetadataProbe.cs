using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>
    /// Chat-open probe: RAM + SQLite preview only.
    /// Do not QueryGroupMetadata here — that raced the real open refresh and, for
    /// 500+ member groups on Mobile, starved Yield / LoadMessages on the dispatcher.
    /// </summary>
    public sealed class ChatOpenMetadataProbe
    {
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly IHistoryChatPreviewStore _previewStore;

        public ChatOpenMetadataProbe(
            IRuntimeDiagnostics diagnostics,
            IHistoryChatPreviewStore previewStore)
        {
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _previewStore = previewStore ?? throw new ArgumentNullException(nameof(previewStore));
        }

        public void Write(ChatItem chat)
        {
            if (chat == null)
            {
                return;
            }

            try
            {
                _diagnostics.Write(
                    "chat-open",
                    "meta-ram",
                    FormatRam(chat));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatOpenMetadataProbe] meta-ram: " + ex.Message);
            }

            _ = WriteStoreAsync(chat);
        }

        private async Task WriteStoreAsync(ChatItem chat)
        {
            try
            {
                HistoryChatPreview row = await _previewStore
                    .TryGetAsync(chat.JID)
                    .ConfigureAwait(false);
                _diagnostics.Write(
                    "chat-open",
                    "meta-sql",
                    FormatSql(chat.JID, row));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ChatOpenMetadataProbe] meta-sql: " + ex.Message);
                _diagnostics.Write(
                    "chat-open",
                    "meta-sql",
                    "chat=" + DiagnosticJidMask.Apply(chat.JID) + "; error=" + ex.Message);
            }
        }

        private static string FormatRam(ChatItem chat)
        {
            return "chat=" + DiagnosticJidMask.Apply(chat.JID) +
                   "; nameLen=" + (chat.Name?.Length ?? 0) +
                   "; kind=" + chat.Kind +
                   "; isGroup=" + chat.IsGroup +
                   "; personal=" + chat.IsPersonal +
                   "; announceOnly=" + chat.IsAnnounceOnly +
                   "; isCommunityAnnounce=" + chat.IsCommunityAnnounce +
                   "; isCommunityParent=" + chat.IsCommunityParent +
                   "; linkedParent=" + DiagnosticJidMask.Apply(chat.LinkedParentJid) +
                   "; myRole=" + chat.MyGroupRole +
                   "; locked=" + chat.IsGroupLockedForMessages +
                   "; members=" + chat.GroupMemberCount +
                   "; unread=" + chat.UnreadCount +
                   "; pinned=" + chat.IsChatPinned +
                   "; muted=" + chat.IsMutedLocally +
                   "; hasAvatar=" + !string.IsNullOrWhiteSpace(chat.AvatarUrl) +
                   "; hasAvatarHigh=" + !string.IsNullOrWhiteSpace(chat.AvatarHighUrl) +
                   "; tipKind=" + chat.LastPreview.Kind +
                   "; tipLen=" + (chat.LastMessage?.Length ?? 0);
        }

        private static string FormatSql(string jid, HistoryChatPreview row)
        {
            if (row == null)
            {
                return "chat=" + DiagnosticJidMask.Apply(jid) + "; row=missing";
            }

            return "chat=" + DiagnosticJidMask.Apply(jid) +
                   "; rowJid=" + DiagnosticJidMask.Apply(row.Jid) +
                   "; lid=" + DiagnosticJidMask.Apply(row.LidJid) +
                   "; pn=" + DiagnosticJidMask.Apply(row.PnJid) +
                   "; nameLen=" + (row.Name?.Trim().Length ?? 0) +
                   "; isGroup=" + row.IsGroup +
                   "; isCommunityAnnounce=" + row.IsCommunityAnnounce +
                   "; isCommunityParent=" + row.IsCommunityParent +
                   "; linkedParent=" + DiagnosticJidMask.Apply(row.LinkedParentJid) +
                   "; status=" + row.Status +
                   "; unread=" + row.UnreadCount +
                   "; tipKind=" + row.LastMessageKind +
                   "; tipId=" + (row.LastMessageId ?? "-") +
                   "; deleted=" + (row.Status == ChatStatus.Deleted) +
                   "; syncType=" + (row.SyncType ?? "-");
        }
    }
}
