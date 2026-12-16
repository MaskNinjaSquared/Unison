using System;
using System.Collections.Generic;
using System.Linq;
using Proto;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Helpers
{
    /// <summary>
    /// Builds SQLite history rows from a <see cref="HistorySync"/> chunk (CPU-only).
    /// Caps listable messages per conversation; reaction / pin / revoke envelopes are side effects.
    /// </summary>
    public static class HistoryMessageBuilder
    {
        /// <summary>High-tier default; prefer the sync workload strategy's per-conversation cap.</summary>
        public const int MaxMessagesPerConversation = 250;

        /// <summary>WhatsApp default pin length when the envelope has no duration.</summary>
        public const uint DefaultPinDurationSeconds = 604800;

        public static HistoryMessageWriteBatch Build(HistorySync sync, string syncId)
        {
            return Build(sync, syncId, MaxMessagesPerConversation);
        }

        public static HistoryMessageWriteBatch Build(HistorySync sync, string syncId, int maxMessagesPerConversation)
        {
            return Build(sync, syncId, maxMessagesPerConversation, preferHdDualUpload: false);
        }

        /// <param name="preferHdDualUpload">
        /// When true, an HD dual-upload copy's media replaces the standard copy's media on the
        /// standard row (one bubble either way). HEVC copies never replace.
        /// </param>
        public static HistoryMessageWriteBatch Build(
            HistorySync sync,
            string syncId,
            int maxMessagesPerConversation,
            bool preferHdDualUpload)
        {
            var batch = new HistoryMessageWriteBatch();
            if (sync?.Conversations == null || sync.Conversations.Count == 0)
            {
                return batch;
            }

            int messageCap = maxMessagesPerConversation > 0
                ? maxMessagesPerConversation
                : MaxMessagesPerConversation;

            string syncType = sync.SyncType.ToString();
            DateTime now = DateTime.UtcNow;
            var pushNames = HistorySyncContentFilter.BuildPushNameMap(sync);
            // History reconnect: only insert bodies we do not already have; side effects still apply.
            batch.PreferDeltaSkipExistingBodies = true;

            foreach (var conv in sync.Conversations)
            {
                if (conv == null || string.IsNullOrWhiteSpace(conv.Id) || conv.Messages == null)
                {
                    continue;
                }

                string chatJid = JidHelper.Normalize(conv.Id);
                if (string.IsNullOrWhiteSpace(chatJid) || JidHelper.IsStatusBroadcast(chatJid))
                {
                    continue;
                }

                bool isGroup = JidHelper.IsGroupJid(chatJid);

                IEnumerable<WebMessageInfo> newestFirst = conv.Messages
                    .Where(m => m?.Message != null && m.Message.Key != null &&
                                !string.IsNullOrWhiteSpace(m.Message.Key.Id))
                    .Select(m => m.Message)
                    .Concat(HistoryEditStandIn.Build(conv))
                    .OrderByDescending(m => m.MessageTimestamp);

                int kept = 0;
                var acceptedNewestFirst = new List<HistoryMessage>(messageCap);
                var byId = new Dictionary<string, HistoryMessage>(StringComparer.Ordinal);
                var idsInConversation = new HashSet<string>(
                    conv.Messages
                        .Where(m => m?.Message?.Key != null && !string.IsNullOrWhiteSpace(m.Message.Key.Id))
                        .Select(m => m.Message.Key.Id.Trim()),
                    StringComparer.Ordinal);
                Dictionary<string, WebMessageInfo> hdChildByParent = preferHdDualUpload
                    ? CollectHdChildren(conv.Messages, idsInConversation)
                    : null;

                foreach (var info in newestFirst)
                {
                    CollectSideEffects(info, chatJid, isGroup, pushNames, batch);

                    if (kept >= messageCap)
                    {
                        continue;
                    }

                    // HD copy of a photo / video whose standard copy is in this conversation.
                    DualUploadChild dualUpload = IncomingMediaAssociation.ReadDualUploadChild(info.Message);
                    if (dualUpload.IsChild && idsInConversation.Contains(dualUpload.ParentMessageId))
                    {
                        continue;
                    }

                    HistoryMessage row = ToRow(info, chatJid, isGroup, pushNames, syncId, syncType, now);
                    if (row == null)
                    {
                        continue;
                    }

                    if (hdChildByParent != null &&
                        hdChildByParent.TryGetValue(row.MessageId, out WebMessageInfo hdInfo))
                    {
                        CopyHdMedia(
                            row,
                            ToRow(hdInfo, chatJid, isGroup, pushNames, syncId, syncType, now));
                    }

                    acceptedNewestFirst.Add(row);
                    byId[row.MessageId] = row;
                    kept++;
                }

                ApplyPinsToAccepted(byId, batch.Pins, chatJid);
                ApplyRevokesToAccepted(byId, batch.Revokes, chatJid);
                ApplyEditsToAccepted(byId, batch.Edits, chatJid);

                acceptedNewestFirst.Reverse();
                batch.Messages.AddRange(acceptedNewestFirst);
            }

            return batch;
        }

        private static Dictionary<string, WebMessageInfo> CollectHdChildren(
            IEnumerable<HistorySyncMsg> messages,
            HashSet<string> idsInConversation)
        {
            var byParent = new Dictionary<string, WebMessageInfo>(StringComparer.Ordinal);
            foreach (var wrapper in messages)
            {
                WebMessageInfo info = wrapper?.Message;
                if (info?.Message == null)
                {
                    continue;
                }

                DualUploadChild child = IncomingMediaAssociation.ReadDualUploadChild(info.Message);
                if (child.CanReplaceParent && idsInConversation.Contains(child.ParentMessageId))
                {
                    byParent[child.ParentMessageId] = info;
                }
            }

            return byParent;
        }

        private static void CopyHdMedia(HistoryMessage standard, HistoryMessage hd)
        {
            if (standard == null ||
                hd == null ||
                standard.Kind != hd.Kind ||
                string.IsNullOrWhiteSpace(hd.MediaKeyBase64))
            {
                return;
            }

            standard.MediaUrl = hd.MediaUrl;
            standard.MediaDirectPath = hd.MediaDirectPath;
            standard.MediaKeyBase64 = hd.MediaKeyBase64;
            standard.MediaFileEncSha256Base64 = hd.MediaFileEncSha256Base64;
            standard.MediaMimeType = hd.MediaMimeType ?? standard.MediaMimeType;
            if (hd.MediaDurationSeconds > 0)
            {
                standard.MediaDurationSeconds = hd.MediaDurationSeconds;
            }

            if (hd.MediaFileLengthBytes > 0)
            {
                standard.MediaFileLengthBytes = hd.MediaFileLengthBytes;
            }

            if (standard.MediaThumbnailJpeg == null || standard.MediaThumbnailJpeg.Length == 0)
            {
                standard.MediaThumbnailJpeg = hd.MediaThumbnailJpeg;
            }
        }

        private static void CollectSideEffects(
            WebMessageInfo info,
            string chatJid,
            bool isGroup,
            IDictionary<string, string> pushNames,
            HistoryMessageWriteBatch batch)
        {
            if (info == null)
            {
                return;
            }

            CollectInlineReactions(info, chatJid, isGroup, pushNames, batch);
            CollectInlinePin(info, chatJid, batch);
            CollectSecret(info, batch);

            Message msg = HistorySyncContentFilter.Unwrap(info.Message);
            if (msg == null)
            {
                return;
            }

            if (msg.ReactionMessage != null)
            {
                HistoryMessageReaction reaction = FromReactionEnvelope(
                    msg.ReactionMessage,
                    info,
                    chatJid,
                    isGroup,
                    pushNames);
                if (reaction != null)
                {
                    batch.Reactions.Add(reaction);
                }
            }

            if (msg.PinInChatMessage != null)
            {
                HistoryMessagePinUpdate pin = FromPinEnvelope(msg.PinInChatMessage, chatJid);
                if (pin != null)
                {
                    batch.Pins.Add(pin);
                }
            }

            if (msg.ProtocolMessage != null &&
                msg.ProtocolMessage.HasType &&
                msg.ProtocolMessage.Type == Message.Types.ProtocolMessage.Types.Type.Revoke)
            {
                string targetId = msg.ProtocolMessage.Key?.Id;
                if (!string.IsNullOrWhiteSpace(targetId))
                {
                    batch.Revokes.Add(new HistoryMessageRevoke
                    {
                        ChatJid = chatJid,
                        MessageId = targetId.Trim()
                    });
                }
            }

            CollectEdit(info.Message, chatJid, batch);
        }

        /// <summary>
        /// Keeps each original's messageSecret so a live secret-encrypted edit of a message that
        /// only arrived through history can still be decrypted.
        /// </summary>
        private static void CollectSecret(WebMessageInfo info, HistoryMessageWriteBatch batch)
        {
            string id = info.Key?.Id;
            if (string.IsNullOrWhiteSpace(id) || MessageSecretEdit.IsPayload(info.Message))
            {
                return;
            }

            byte[] secret = info.MessageSecret != null && info.MessageSecret.Length > 0
                ? info.MessageSecret.ToByteArray()
                : MessageSecretEdit.ReadSecret(info.Message);
            if (secret == null)
            {
                return;
            }

            batch.Secrets.Add(new HistoryMessageSecret { MessageId = id.Trim(), Secret = secret });
        }

        /// <summary>
        /// Envelopes walk newest-first, so the first edit seen for a target is the latest one;
        /// older edits of the same message are dropped rather than written over it.
        /// </summary>
        private static void CollectEdit(Message message, string chatJid, HistoryMessageWriteBatch batch)
        {
            string targetId;
            string text;
            if (!IncomingMessageEdit.TryRead(message, out targetId, out text) ||
                string.IsNullOrWhiteSpace(targetId) ||
                text == null)
            {
                return;
            }

            for (int i = 0; i < batch.Edits.Count; i++)
            {
                HistoryMessageEdit existing = batch.Edits[i];
                if (existing != null &&
                    string.Equals(existing.MessageId, targetId, StringComparison.Ordinal) &&
                    string.Equals(existing.ChatJid, chatJid, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            batch.Edits.Add(new HistoryMessageEdit
            {
                ChatJid = chatJid,
                MessageId = targetId,
                Text = text
            });
        }

        private static void ApplyEditsToAccepted(
            Dictionary<string, HistoryMessage> byId,
            List<HistoryMessageEdit> edits,
            string chatJid)
        {
            if (byId == null || edits == null)
            {
                return;
            }

            for (int i = 0; i < edits.Count; i++)
            {
                HistoryMessageEdit edit = edits[i];
                HistoryMessage row;
                if (edit == null ||
                    edit.Text == null ||
                    string.IsNullOrWhiteSpace(edit.MessageId) ||
                    !string.Equals(edit.ChatJid, chatJid, StringComparison.OrdinalIgnoreCase) ||
                    !byId.TryGetValue(edit.MessageId, out row) ||
                    row == null ||
                    row.IsRevoked)
                {
                    continue;
                }

                row.Body = edit.Text;
                row.IsEdited = true;
            }
        }

        private static void CollectInlineReactions(
            WebMessageInfo info,
            string chatJid,
            bool isGroup,
            IDictionary<string, string> pushNames,
            HistoryMessageWriteBatch batch)
        {
            if (info.Reactions == null || info.Reactions.Count == 0 ||
                string.IsNullOrWhiteSpace(info.Key?.Id))
            {
                return;
            }

            string messageId = info.Key.Id.Trim();
            bool fromMe = info.Key.FromMe;
            string participant = HistorySyncContentFilter.ResolveParticipant(info, chatJid, isGroup, fromMe);

            foreach (var reaction in info.Reactions)
            {
                if (reaction == null)
                {
                    continue;
                }

                string reactorJid = JidHelper.Normalize(
                    reaction.Key?.Participant ?? reaction.Key?.RemoteJid ?? participant);
                if (string.IsNullOrWhiteSpace(reactorJid) && reaction.Key?.FromMe == true)
                {
                    reactorJid = "from-me";
                }

                if (string.IsNullOrWhiteSpace(reactorJid))
                {
                    continue;
                }

                DateTime ts = ToUtcMs(reaction.SenderTimestampMs) ??
                              HistorySyncContentFilter.ToUtc(info.MessageTimestamp) ??
                              DateTime.UtcNow;

                batch.Reactions.Add(new HistoryMessageReaction
                {
                    ChatJid = chatJid,
                    MessageId = messageId,
                    ReactorJid = reactorJid,
                    ReactorName = ResolveName(pushNames, reactorJid),
                    Emoji = reaction.Text ?? string.Empty,
                    FromMe = reaction.Key?.FromMe == true,
                    ReactionMessageId = NullIfEmpty(reaction.Key?.Id),
                    TimestampUtc = ts
                });
            }
        }

        private static void CollectInlinePin(WebMessageInfo info, string chatJid, HistoryMessageWriteBatch batch)
        {
            if (info?.PinInChat == null || !info.PinInChat.HasType || string.IsNullOrWhiteSpace(info.Key?.Id))
            {
                return;
            }

            bool pin = info.PinInChat.Type == PinInChat.Types.Type.PinForAll;
            DateTime pinnedAt = ToUtcMs(info.PinInChat.SenderTimestampMs) ??
                                HistorySyncContentFilter.ToUtc(info.MessageTimestamp) ??
                                DateTime.UtcNow;
            batch.Pins.Add(new HistoryMessagePinUpdate
            {
                ChatJid = chatJid,
                MessageId = info.Key.Id.Trim(),
                IsPinned = pin,
                PinnedAtUtc = pin ? pinnedAt : (DateTime?)null,
                PinExpiresAtUtc = pin ? pinnedAt.AddSeconds(DefaultPinDurationSeconds) : (DateTime?)null
            });
        }

        private static HistoryMessageReaction FromReactionEnvelope(
            Message.Types.ReactionMessage reactionMessage,
            WebMessageInfo info,
            string chatJid,
            bool isGroup,
            IDictionary<string, string> pushNames)
        {
            if (reactionMessage == null)
            {
                return null;
            }

            string targetId = reactionMessage.Key?.Id;
            if (string.IsNullOrWhiteSpace(targetId))
            {
                return null;
            }

            bool fromMe = info.Key != null && info.Key.FromMe;
            string participant = HistorySyncContentFilter.ResolveParticipant(info, chatJid, isGroup, fromMe);
            string reactorJid = JidHelper.Normalize(
                !string.IsNullOrWhiteSpace(participant) ? participant : chatJid);
            if (string.IsNullOrWhiteSpace(reactorJid) && fromMe)
            {
                reactorJid = "from-me";
            }

            if (string.IsNullOrWhiteSpace(reactorJid))
            {
                return null;
            }

            DateTime ts = ToUtcMs(reactionMessage.SenderTimestampMs) ??
                          HistorySyncContentFilter.ToUtc(info.MessageTimestamp) ??
                          DateTime.UtcNow;

            // Prefer the conversation id: Key.RemoteJid may be the PN/LID twin of the
            // same chat and would split reactions from bodies in SQLite.
            string targetChat = chatJid;
            if (string.IsNullOrWhiteSpace(targetChat))
            {
                targetChat = JidHelper.Normalize(reactionMessage.Key.RemoteJid);
            }

            return new HistoryMessageReaction
            {
                ChatJid = targetChat,
                MessageId = targetId.Trim(),
                ReactorJid = reactorJid,
                ReactorName = HistorySyncContentFilter.ResolveSenderName(info, pushNames, participant)
                    ?? ResolveName(pushNames, reactorJid),
                Emoji = reactionMessage.Text ?? string.Empty,
                FromMe = fromMe,
                ReactionMessageId = NullIfEmpty(info.Key?.Id),
                TimestampUtc = ts
            };
        }

        private static HistoryMessagePinUpdate FromPinEnvelope(
            Message.Types.PinInChatMessage pinMessage,
            string chatJid)
        {
            if (pinMessage?.Key == null ||
                !pinMessage.HasType ||
                string.IsNullOrWhiteSpace(pinMessage.Key.Id))
            {
                return null;
            }

            bool pin = pinMessage.Type == Message.Types.PinInChatMessage.Types.Type.PinForAll;
            DateTime pinnedAt = ToUtcMs(pinMessage.SenderTimestampMs) ?? DateTime.UtcNow;
            return new HistoryMessagePinUpdate
            {
                ChatJid = chatJid,
                MessageId = pinMessage.Key.Id.Trim(),
                IsPinned = pin,
                PinnedAtUtc = pin ? pinnedAt : (DateTime?)null,
                PinExpiresAtUtc = pin ? pinnedAt.AddSeconds(DefaultPinDurationSeconds) : (DateTime?)null
            };
        }

        private static void ApplyPinsToAccepted(
            Dictionary<string, HistoryMessage> byId,
            List<HistoryMessagePinUpdate> pins,
            string chatJid)
        {
            if (byId == null || pins == null)
            {
                return;
            }

            for (int i = 0; i < pins.Count; i++)
            {
                HistoryMessagePinUpdate pin = pins[i];
                HistoryMessage row;
                if (pin == null ||
                    string.IsNullOrWhiteSpace(pin.MessageId) ||
                    !string.Equals(pin.ChatJid, chatJid, StringComparison.OrdinalIgnoreCase) ||
                    !byId.TryGetValue(pin.MessageId, out row) ||
                    row == null)
                {
                    continue;
                }

                row.IsPinned = pin.IsPinned;
                row.PinnedAtUtc = pin.PinnedAtUtc;
                row.PinExpiresAtUtc = pin.PinExpiresAtUtc;
            }
        }

        private static void ApplyRevokesToAccepted(
            Dictionary<string, HistoryMessage> byId,
            List<HistoryMessageRevoke> revokes,
            string chatJid)
        {
            if (byId == null || revokes == null)
            {
                return;
            }

            for (int i = 0; i < revokes.Count; i++)
            {
                HistoryMessageRevoke revoke = revokes[i];
                HistoryMessage row;
                if (revoke == null ||
                    string.IsNullOrWhiteSpace(revoke.MessageId) ||
                    !string.Equals(revoke.ChatJid, chatJid, StringComparison.OrdinalIgnoreCase) ||
                    !byId.TryGetValue(revoke.MessageId, out row) ||
                    row == null)
                {
                    continue;
                }

                row.IsRevoked = true;
            }
        }

        private static HistoryMessage ToRow(
            WebMessageInfo info,
            string chatJid,
            bool isGroup,
            IDictionary<string, string> pushNames,
            string syncId,
            string syncType,
            DateTime now)
        {
            if (info?.Key == null || string.IsNullOrWhiteSpace(info.Key.Id))
            {
                return null;
            }

            string body;
            ChatPreviewKind kind;
            DateTime? timestampUtc;
            if (!HistorySyncContentFilter.TryGetListableContent(
                    info,
                    out body,
                    out kind,
                    out timestampUtc))
            {
                return null;
            }

            ChatPreviewNormalizer.NormalizeBody(body, kind, out kind, out string normalized);
            if (!HistorySyncContentFilter.HasRenderableContent(normalized, kind))
            {
                return null;
            }

            bool fromMe = info.Key.FromMe;
            string participant = HistorySyncContentFilter.ResolveParticipant(info, chatJid, isGroup, fromMe);
            string senderName = HistorySyncContentFilter.ResolveSenderName(info, pushNames, participant);

            var row = new HistoryMessage
            {
                ChatJid = chatJid,
                MessageId = info.Key.Id.Trim(),
                IsFromMe = fromMe,
                ParticipantJid = participant,
                SenderName = senderName,
                Body = normalized,
                Kind = kind,
                IsForwarded = HistorySyncContentFilter.ReadIsForwarded(info),
                SendState = MapSendState(info, fromMe),
                TimestampUtc = timestampUtc,
                SyncId = syncId ?? string.Empty,
                SyncType = syncType ?? string.Empty,
                UpdatedAtUtc = now
            };
            FillMediaEnvelope(row, info);
            FillQuote(row, info, chatJid, pushNames);
            FillMentions(row, info);
            return row;
        }

        private static void FillMentions(HistoryMessage row, WebMessageInfo info)
        {
            List<string> mentioned = HistorySyncContentFilter.ReadMentionedJids(info);
            if (mentioned != null && mentioned.Count > 0)
            {
                row.MentionedJids = mentioned;
            }
        }

        private static void FillQuote(
            HistoryMessage row,
            WebMessageInfo info,
            string chatJid,
            IDictionary<string, string> pushNames)
        {
            // Same reading as the live path. It used to be a second, shorter one here, built on
            // ExtractContent, which knows text and the four media kinds and nothing else — so a
            // quoted poll, contact, location or call came back as empty text of kind Text, and the
            // strip drew nothing. Live, the same quote showed its label. Which of the two you got
            // depended on whether the message arrived while the app was open.
            QuotedContext quote = QuotedContext.Read(info?.Message);
            if (!quote.HasQuote)
            {
                return;
            }

            row.QuotedMessageId = quote.QuotedMessageId;
            row.QuotedChatJid = quote.QuotedChatJid ?? chatJid;
            row.QuotedParticipantJid = quote.QuotedParticipantJid;
            row.QuotedSenderName = ResolveName(pushNames, quote.QuotedParticipantJid);
            row.QuotedKind = quote.QuotedKind;
            row.QuotedBody = quote.QuotedText;
        }

        private static void FillMediaEnvelope(HistoryMessage row, WebMessageInfo info)
        {
            HistoryMediaFiller.Apply(row, info);
        }

        public static MessageSendState MapSendState(WebMessageInfo info, bool fromMe)
        {
            if (!fromMe)
            {
                return MessageSendState.NotApplicable;
            }

            // Proto WebMessageInfo.Status: ERROR=0, PENDING=1, SERVER_ACK=2, DELIVERY_ACK=3, READ=4, PLAYED=5
            if (info == null || !info.HasStatus)
            {
                return MessageSendState.Sent;
            }

            int status = (int)info.Status;
            switch (status)
            {
                case 0:
                    return MessageSendState.Failed;
                case 1:
                    return MessageSendState.Pending;
                case 2:
                    return MessageSendState.Sent;
                case 3:
                    return MessageSendState.Delivered;
                case 4:
                case 5:
                    return MessageSendState.Read;
                default:
                    return MessageSendState.Sent;
            }
        }

        private static string ResolveName(IDictionary<string, string> pushNames, string jid)
        {
            if (pushNames == null || string.IsNullOrWhiteSpace(jid))
            {
                return null;
            }

            string name;
            if (pushNames.TryGetValue(jid, out name) && !string.IsNullOrWhiteSpace(name))
            {
                return name.Trim();
            }

            return null;
        }

        private static DateTime? ToUtcMs(long milliseconds)
        {
            if (milliseconds <= 0)
            {
                return null;
            }

            try
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
            }
            catch
            {
                return null;
            }
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
