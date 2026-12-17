using System;

namespace Unison.Core.Models
{
    /// <summary>
    /// First stored message of one local calendar day in a chat — the target of "jump to day".
    /// </summary>
    public sealed class ChatMessageDayMarker
    {
        /// <summary>Local calendar day (time of day is zero).</summary>
        public DateTime DayLocalDate { get; set; }

        /// <summary>Id of the oldest message stored for that day.</summary>
        public string FirstMessageId { get; set; }

        /// <summary>UTC timestamp of <see cref="FirstMessageId"/>.</summary>
        public DateTime FirstTimestampUtc { get; set; }
    }
}
