using Google.Protobuf;
using Proto;
using Unison.Core.Models;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>Pump request ⇄ intake journal record.</summary>
    public static class IncomingIntakeRecordMap
    {
        public static IncomingIntakeRecord ToRecord(IncomingDecryptedNotifyRequest request) =>
            new IncomingIntakeRecord
            {
                MessageId = request.MessageId,
                FromJid = request.FromJid,
                RecipientJid = request.RecipientJid,
                PeerRecipientPn = request.PeerRecipientPn,
                PeerRecipientLid = request.PeerRecipientLid,
                SenderLid = request.SenderLid,
                ParticipantJid = request.ParticipantJid,
                ParticipantAltJid = request.ParticipantAltJid,
                VerifiedName = request.VerifiedName,
                PushName = request.PushName,
                Timestamp = request.Timestamp,
                IsOffline = request.IsOffline,
                IsFromMe = request.IsFromMe,
                MessageBytes = request.Message?.ToByteArray()
            };

        /// <summary>
        /// Null when the record holds no parsable message. Replays always go in as offline:
        /// the message is old by now and must not raise a toast or reorder the list.
        /// </summary>
        public static IncomingDecryptedNotifyRequest ToReplayRequest(IncomingIntakeRecord record)
        {
            if (record?.MessageBytes == null ||
                record.MessageBytes.Length == 0 ||
                string.IsNullOrEmpty(record.MessageId) ||
                string.IsNullOrEmpty(record.FromJid))
            {
                return null;
            }

            Message message;
            try
            {
                message = Message.Parser.ParseFrom(record.MessageBytes);
            }
            catch (InvalidProtocolBufferException)
            {
                return null;
            }

            return new IncomingDecryptedNotifyRequest
            {
                Message = message,
                MessageId = record.MessageId,
                FromJid = record.FromJid,
                RecipientJid = record.RecipientJid,
                PeerRecipientPn = record.PeerRecipientPn,
                PeerRecipientLid = record.PeerRecipientLid,
                SenderLid = record.SenderLid,
                ParticipantJid = record.ParticipantJid,
                ParticipantAltJid = record.ParticipantAltJid,
                VerifiedName = record.VerifiedName,
                PushName = record.PushName,
                Timestamp = record.Timestamp,
                IsOffline = true,
                IsFromMe = record.IsFromMe
            };
        }
    }
}
