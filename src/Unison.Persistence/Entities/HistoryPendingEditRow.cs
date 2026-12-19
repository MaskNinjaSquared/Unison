using System;
using SQLite;

namespace Unison.Persistence.Entities
{
    /// <summary>
    /// An edit whose original is not stored yet (<c>history_pending_edit</c>), PK =
    /// <see cref="HistoryMessageRow.MakeId"/>. History delivers edits newest-first, often a
    /// chunk before the original; the edit is applied when the original row is written.
    /// </summary>
    [Table("history_pending_edit")]
    public sealed class HistoryPendingEditRow
    {
        [PrimaryKey]
        public string Id { get; set; }

        public string Text { get; set; }

        public DateTime CreatedAtUtc { get; set; }
    }
}
