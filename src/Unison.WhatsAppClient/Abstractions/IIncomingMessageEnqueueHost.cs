using System;
using System.Threading.Tasks;
using Proto;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Abstractions
{
    /// <summary>
    /// Lets the message façade re-enter the client's decrypted ingest queue without
    /// calling the pump recursively (placeholder-resend and boot recovery).
    /// </summary>
    public interface IIncomingMessageEnqueueHost
    {
        /// <summary>
        /// Replays what an earlier process queued but never handed on, skipping messages
        /// <paramref name="isAlreadyStored"/> recognises.
        /// </summary>
        Task ReplayIntakeJournalAsync(Func<IncomingDecryptedNotifyRequest, Task<bool>> isAlreadyStored);

        void EnqueueRecoveredDecryptedMessage(
            string fromJid,
            string participant,
            string messageId,
            Message message,
            DateTime timestampUtc,
            bool isFromMe,
            string pushName);
    }
}
