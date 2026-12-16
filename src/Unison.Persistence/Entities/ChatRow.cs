using System;
using SQLite;

namespace Unison.Persistence.Entities
{
    /// <summary>
    /// SQLite row for local chat metadata.
    /// </summary>
    [Table("Chat")]
    public sealed class ChatRow
    {
        [PrimaryKey]
        public string Jid { get; set; }

        /// <summary><see cref="Unison.Core.Models.ChatStatus"/> as int.</summary>
        public int Status { get; set; }

        public bool IsChatPinned { get; set; }

        /// <summary>Unix seconds used to order pinned chats; zero is an explicit unpin.</summary>
        public long? PinnedTimestamp { get; set; }

        public bool IsWidgetPinned { get; set; }

        /// <summary>WhatsApp Favourites list (favoritesAction).</summary>
        public bool IsFavorite { get; set; }

        /// <summary>Unix seconds; null = not muted.</summary>
        public long? MutedUntil { get; set; }

        /// <summary><see cref="Unison.Core.Models.ChannelViewerRole"/> as int; null = never fetched.</summary>
        public int? ChannelRole { get; set; }

        /// <summary>
        /// Group description from <c>w:g2</c> metadata. NULL = never fetched; empty string =
        /// the group has no description.
        /// </summary>
        public string GroupDescription { get; set; }

        /// <summary>Wire id of <see cref="GroupDescription"/>; NULL when none was carried.</summary>
        public string GroupDescriptionId { get; set; }

        /// <summary>
        /// <see cref="Unison.Core.Models.ChatBackgroundKind"/> as int; null = Default (with doodles).
        /// Includes <c>DefaultNoDoodles</c> when the WhatsApp doodles toggle is off.
        /// </summary>
        public int? BackgroundKind { get; set; }

        /// <summary>Relative LocalFolder path when kind is Custom; otherwise null.</summary>
        public string BackgroundPath { get; set; }

        /// <summary>Optional #AARRGGBB underfill for Default-family wallpapers; null = theme.</summary>
        public string BackgroundSolidColorHex { get; set; }

        public DateTime UpdatedAtUtc { get; set; }
    }
}
