using System;
using SQLite;
using Unison.Core.Models;

namespace Unison.Persistence.Entities
{
    /// <summary>
    /// List-preview row from history sync (<c>history_chat_preview</c>).
    /// </summary>
    [Table("history_chat_preview")]
    public sealed class HistoryChatPreviewRow
    {
        [PrimaryKey]
        public string Jid { get; set; }

        public string LidJid { get; set; }

        public string PnJid { get; set; }

        public string Name { get; set; }

        public bool IsGroup { get; set; }

        /// <summary>Community default announce channel (<c>default_sub_group</c>).</summary>
        public bool IsCommunityAnnounce { get; set; }

        /// <summary>Community parent hub (<c>parent</c> on w:g2).</summary>
        public bool IsCommunityParent { get; set; }

        /// <summary>Parent community JID (<c>linked_parent</c>).</summary>
        public string LinkedParentJid { get; set; }

        /// <summary><see cref="ChatStatus"/> as INTEGER.</summary>
        public int Status { get; set; }

        public int UnreadCount { get; set; }

        /// <summary>Unread @ of self / @all (list HasCitation).</summary>
        public bool HasCitation { get; set; }

        public string LastMessage { get; set; }

        public string LastMessageAuthor { get; set; }

        public bool LastMessageIsFromMe { get; set; }

        public string LastMessageSenderName { get; set; }

        public string LastMessageParticipantJid { get; set; }

        /// <summary><see cref="ChatPreviewKind"/> as INTEGER.</summary>
        public int LastMessageKind { get; set; }

        /// <summary><see cref="MessageSendState"/> as INTEGER.</summary>
        public int LastMessageSendState { get; set; }

        /// <summary>Comma-separated mentioned JIDs for the list strip.</summary>
        public string LastMessageMentionedJids { get; set; }

        /// <summary>MessageId of the tip shown on the list strip.</summary>
        public string LastMessageId { get; set; }

        public DateTime? LastMessageTimestampUtc { get; set; }

        public string SyncId { get; set; }

        public string SyncType { get; set; }

        /// <summary>
        /// When the conversation was deleted for this account, or null while it is live.
        /// The protocol has no such field: a deleted chat simply stops appearing, so without a
        /// local tombstone the next history sync puts the row back.
        /// </summary>
        public DateTime? DeletedAtUtc { get; set; }

        public DateTime UpdatedAtUtc { get; set; }
    }
}
