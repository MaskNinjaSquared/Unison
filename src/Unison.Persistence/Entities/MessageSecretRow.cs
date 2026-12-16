using System;
using SQLite;

namespace Unison.Persistence.Entities
{
    /// <summary>
    /// <c>messageSecret</c> of an original message (<c>message_secret</c>), PK = message id.
    /// Needed to decrypt later secret-encrypted edits of that message.
    /// </summary>
    [Table("message_secret")]
    public sealed class MessageSecretRow
    {
        [PrimaryKey]
        public string Id { get; set; }

        public byte[] Secret { get; set; }

        public DateTime CreatedAtUtc { get; set; }
    }
}
