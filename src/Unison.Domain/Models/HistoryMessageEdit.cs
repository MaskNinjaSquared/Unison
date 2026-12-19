namespace Unison.Core.Models
{
    /// <summary>Replaces the text (or media caption) of an existing <c>history_message</c> row.</summary>
    public sealed class HistoryMessageEdit
    {
        public string ChatJid { get; set; }

        public string MessageId { get; set; }

        public string Text { get; set; }
    }
}
