// =============================================================================
// HistoryEditProbe
//
// Diagnostics-only summary of how a history chunk carries message edits:
// MESSAGE_EDIT protocol envelopes, bare editedMessage wrappers, and whether an
// edit envelope reuses its target's own id. No message text is reported.
// =============================================================================
using System.Collections.Generic;
using System.Text;
using Proto;

namespace Unison.WhatsAppClient.Helpers
{
    public static class HistoryEditProbe
    {
        private const int MaxSamples = 3;

        /// <summary>Returns null when the chunk carries nothing edit-shaped.</summary>
        public static string Describe(HistorySync sync)
        {
            if (sync?.Conversations == null)
            {
                return null;
            }

            int editEnvelopes = 0;
            int editedWrappers = 0;
            int selfTargeted = 0;
            int targetPresent = 0;
            int textless = 0;
            var samples = new List<string>(MaxSamples);

            foreach (Conversation conv in sync.Conversations)
            {
                if (conv?.Messages == null)
                {
                    continue;
                }

                HashSet<string> ids = null;
                foreach (HistorySyncMsg item in conv.Messages)
                {
                    WebMessageInfo info = item?.Message;
                    Message message = info?.Message;
                    if (message == null)
                    {
                        continue;
                    }

                    if (message.EditedMessage != null)
                    {
                        editedWrappers++;
                    }

                    string targetId;
                    string text;
                    if (!IncomingMessageEdit.TryRead(message, out targetId, out text))
                    {
                        continue;
                    }

                    editEnvelopes++;
                    if (text == null)
                    {
                        textless++;
                    }

                    string ownId = info.Key?.Id;
                    if (!string.IsNullOrEmpty(targetId) && string.Equals(ownId, targetId))
                    {
                        selfTargeted++;
                    }

                    if (ids == null)
                    {
                        ids = CollectIds(conv);
                    }

                    if (!string.IsNullOrEmpty(targetId) && ids.Contains(targetId))
                    {
                        targetPresent++;
                    }

                    if (samples.Count < MaxSamples)
                    {
                        samples.Add(
                            "own=" + (ownId ?? "") +
                            ",target=" + (targetId ?? "") +
                            ",fromMe=" + (info.Key?.FromMe ?? false) +
                            ",dsm=" + (message.DeviceSentMessage != null) +
                            ",wrapped=" + (message.EditedMessage != null) +
                            ",textLen=" + (text?.Length ?? -1) +
                            ",envTs=" + info.MessageTimestamp +
                            ",editTsMs=" + ReadEditTimestampMs(message));
                    }
                }
            }

            if (editEnvelopes == 0 && editedWrappers == 0)
            {
                return null;
            }

            var sb = new StringBuilder();
            sb.Append("type=").Append(sync.SyncType)
                .Append("; edits=").Append(editEnvelopes)
                .Append("; editedWrappers=").Append(editedWrappers)
                .Append("; selfTargeted=").Append(selfTargeted)
                .Append("; targetInChunk=").Append(targetPresent)
                .Append("; textless=").Append(textless);
            if (samples.Count > 0)
            {
                sb.Append("; samples=").Append(string.Join(" | ", samples));
            }

            return sb.ToString();
        }

        private static long ReadEditTimestampMs(Message message)
        {
            Message.Types.ProtocolMessage protocol = ProtoMessageUnwrap.Run(message)?.ProtocolMessage;
            return protocol != null && protocol.HasTimestampMs ? (long)protocol.TimestampMs : 0;
        }

        private static HashSet<string> CollectIds(Conversation conv)
        {
            var ids = new HashSet<string>();
            foreach (HistorySyncMsg item in conv.Messages)
            {
                string id = item?.Message?.Key?.Id;
                if (!string.IsNullOrEmpty(id))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }
    }
}
