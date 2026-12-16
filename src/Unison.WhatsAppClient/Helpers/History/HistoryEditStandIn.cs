// =============================================================================
// HistoryEditStandIn
//
// The phone's history sync sends an edited message as its MESSAGE_EDIT envelope
// only: the original is not in the chunk, so a history-only device would drop the
// message altogether (protocol envelopes are not timeline rows). For each text
// edit whose original the conversation lacks, this builds a stand-in envelope
// under the original's id carrying the edited text, so the message still lands.
// Media caption edits are left alone: a caption alone is not the message.
// =============================================================================
using System;
using System.Collections.Generic;
using Proto;

namespace Unison.WhatsAppClient.Helpers
{
    public static class HistoryEditStandIn
    {
        /// <summary>
        /// Stand-ins for <paramref name="conv"/>, newest edit per original. Empty when every
        /// edited original is in the conversation (the edit then applies to it as usual).
        /// </summary>
        public static List<WebMessageInfo> Build(Conversation conv)
        {
            var result = new List<WebMessageInfo>();
            if (conv?.Messages == null)
            {
                return result;
            }

            HashSet<string> ids = null;
            var newestByTarget = new Dictionary<string, WebMessageInfo>(StringComparer.Ordinal);
            var editedByTarget = new Dictionary<string, Message>(StringComparer.Ordinal);

            foreach (HistorySyncMsg item in conv.Messages)
            {
                WebMessageInfo info = item?.Message;
                Message.Types.ProtocolMessage protocol = ReadEdit(info);
                string targetId = protocol?.Key?.Id?.Trim();
                if (string.IsNullOrEmpty(targetId))
                {
                    continue;
                }

                Message edited = ReadTextMessage(protocol.EditedMessage);
                if (edited == null)
                {
                    continue;
                }

                if (ids == null)
                {
                    ids = CollectIds(conv);
                }

                if (ids.Contains(targetId))
                {
                    continue;
                }

                WebMessageInfo current;
                if (newestByTarget.TryGetValue(targetId, out current) &&
                    EditTime(current) >= EditTime(info))
                {
                    continue;
                }

                newestByTarget[targetId] = info;
                editedByTarget[targetId] = edited;
            }

            foreach (KeyValuePair<string, WebMessageInfo> pair in newestByTarget)
            {
                result.Add(ToStandIn(pair.Value, pair.Key, editedByTarget[pair.Key]));
            }

            return result;
        }

        private static WebMessageInfo ToStandIn(WebMessageInfo edit, string targetId, Message edited)
        {
            var key = new MessageKey
            {
                Id = targetId,
                FromMe = edit.Key?.FromMe ?? false
            };
            if (edit.Key != null && edit.Key.HasRemoteJid)
            {
                key.RemoteJid = edit.Key.RemoteJid;
            }

            if (edit.Key != null && edit.Key.HasParticipant)
            {
                key.Participant = edit.Key.Participant;
            }

            var standIn = new WebMessageInfo
            {
                Key = key,
                Message = edited.Clone(),
                MessageTimestamp = edit.MessageTimestamp
            };
            if (edit.HasParticipant)
            {
                standIn.Participant = edit.Participant;
            }

            if (edit.HasStatus)
            {
                standIn.Status = edit.Status;
            }

            if (edit.HasPushName)
            {
                standIn.PushName = edit.PushName;
            }

            return standIn;
        }

        private static Message.Types.ProtocolMessage ReadEdit(WebMessageInfo info)
        {
            if (info?.Message == null || info.MessageTimestamp == 0)
            {
                return null;
            }

            Message.Types.ProtocolMessage protocol = ProtoMessageUnwrap.Run(info.Message)?.ProtocolMessage;
            return protocol != null &&
                   protocol.HasType &&
                   protocol.Type == Message.Types.ProtocolMessage.Types.Type.MessageEdit
                ? protocol
                : null;
        }

        /// <summary>The edited payload when it is plain or extended text; null for media captions.</summary>
        private static Message ReadTextMessage(Message edited)
        {
            Message unwrapped = ProtoMessageUnwrap.Run(edited);
            if (unwrapped == null)
            {
                return null;
            }

            if (unwrapped.HasConversation && !string.IsNullOrWhiteSpace(unwrapped.Conversation))
            {
                return new Message { Conversation = unwrapped.Conversation };
            }

            if (unwrapped.ExtendedTextMessage != null &&
                !string.IsNullOrWhiteSpace(unwrapped.ExtendedTextMessage.Text))
            {
                return new Message { ExtendedTextMessage = unwrapped.ExtendedTextMessage };
            }

            return null;
        }

        private static ulong EditTime(WebMessageInfo info)
        {
            Message.Types.ProtocolMessage protocol = ReadEdit(info);
            if (protocol != null && protocol.HasTimestampMs && protocol.TimestampMs > 0)
            {
                return (ulong)protocol.TimestampMs;
            }

            return info.MessageTimestamp * 1000UL;
        }

        private static HashSet<string> CollectIds(Conversation conv)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (HistorySyncMsg item in conv.Messages)
            {
                string id = item?.Message?.Key?.Id;
                if (!string.IsNullOrEmpty(id))
                {
                    ids.Add(id.Trim());
                }
            }

            return ids;
        }
    }
}
