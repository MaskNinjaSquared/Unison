// =============================================================================
// Incoming message edits: envelope reading, classification, bubble mutation,
// and history-sync application.
// =============================================================================
using System.Linq;
using Proto;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class MessageEditTests
    {
        private const string Chat = "15551230000@s.whatsapp.net";

        private static Message EditProtocol(string targetId, Message edited)
        {
            return new Message
            {
                ProtocolMessage = new Message.Types.ProtocolMessage
                {
                    Type = Message.Types.ProtocolMessage.Types.Type.MessageEdit,
                    Key = new MessageKey { Id = targetId, RemoteJid = Chat },
                    EditedMessage = edited
                }
            };
        }

        private static Message Wrapped(Message inner)
        {
            return new Message { EditedMessage = new Message.Types.FutureProofMessage { Message = inner } };
        }

        [Fact]
        public void Reads_wrapped_text_edit()
        {
            Message message = Wrapped(EditProtocol("orig-1", new Message { Conversation = "fixed typo" }));

            Assert.True(IncomingMessageEdit.TryRead(message, out string target, out string text));
            Assert.Equal("orig-1", target);
            Assert.Equal("fixed typo", text);
            Assert.Equal(IncomingEnvelopeKind.MessageEdit, IncomingEnvelopeDisposition.ClassifyChatControl(message));
        }

        [Fact]
        public void Reads_bare_caption_edit()
        {
            Message message = EditProtocol(
                "orig-2",
                new Message { ImageMessage = new Message.Types.ImageMessage { Caption = "new caption" } });

            Assert.True(IncomingMessageEdit.TryRead(message, out string target, out string text));
            Assert.Equal("orig-2", target);
            Assert.Equal("new caption", text);
            Assert.Equal(IncomingEnvelopeKind.MessageEdit, IncomingEnvelopeDisposition.ClassifyChatControl(message));
        }

        [Fact]
        public void Revoke_is_not_an_edit()
        {
            var message = new Message
            {
                ProtocolMessage = new Message.Types.ProtocolMessage
                {
                    Type = Message.Types.ProtocolMessage.Types.Type.Revoke,
                    Key = new MessageKey { Id = "orig-3" }
                }
            };

            Assert.False(IncomingMessageEdit.TryRead(message, out _, out _));
            Assert.Equal(IncomingEnvelopeKind.Revoke, IncomingEnvelopeDisposition.ClassifyChatControl(message));
        }

        [Fact]
        public void Edit_envelope_is_not_rendered_as_a_row()
        {
            Message message = Wrapped(EditProtocol("orig-4", new Message { Conversation = "x" }));

            Assert.Null(MessageRenderReader.Read(message));
        }

        [Fact]
        public void Apply_rewrites_text_and_image_caption()
        {
            var text = new ChatMessage { Id = "a", Kind = ChatMessageKind.Text, Content = "old" };
            var image = new ChatMessage { Id = "b", Kind = ChatMessageKind.Image, Caption = "old", Content = "[Image] old" };

            Assert.True(MessageEditContent.Apply(text, "new"));
            Assert.True(MessageEditContent.Apply(image, "new"));

            Assert.Equal("new", text.Content);
            Assert.True(text.IsEdited);
            Assert.Equal("new", image.Caption);
            Assert.Equal("[Image] new", image.Content);
            Assert.True(image.IsEdited);
        }

        [Fact]
        public void Apply_skips_revoked_message()
        {
            var revoked = new ChatMessage { Id = "c", Kind = ChatMessageKind.Text, Content = "", IsRevoked = true };

            Assert.False(MessageEditContent.Apply(revoked, "new"));
            Assert.False(revoked.IsEdited);
        }

        [Fact]
        public void History_applies_latest_edit_to_same_chunk_row()
        {
            var conv = new Conversation { Id = Chat };
            conv.Messages.Add(Msg("orig", 1_700_000_000, new Message { Conversation = "original" }));
            conv.Messages.Add(Msg("edit-1", 1_700_000_100,
                Wrapped(EditProtocol("orig", new Message { Conversation = "first edit" }))));
            conv.Messages.Add(Msg("edit-2", 1_700_000_200,
                Wrapped(EditProtocol("orig", new Message { Conversation = "second edit" }))));
            var sync = new HistorySync();
            sync.Conversations.Add(conv);

            HistoryMessageWriteBatch batch = HistoryMessageBuilder.Build(sync, "sync-1");

            HistoryMessage row = Assert.Single(batch.Messages);
            Assert.Equal("orig", row.MessageId);
            Assert.Equal("second edit", row.Body);
            Assert.True(row.IsEdited);
            HistoryMessageEdit edit = Assert.Single(batch.Edits);
            Assert.Equal("second edit", edit.Text);
        }

        [Fact]
        public void History_edit_without_its_original_still_lands_as_an_edited_message()
        {
            var conv = new Conversation { Id = Chat };
            HistorySyncMsg mine = Msg("edit-1", 1_700_000_100,
                Wrapped(EditProtocol("orig", new Message { Conversation = "first edit" })));
            mine.Message.Key.FromMe = true;
            mine.Message.Status = WebMessageInfo.Types.Status.Read;
            HistorySyncMsg newer = Msg("edit-2", 1_700_000_200,
                Wrapped(EditProtocol("orig", new Message { Conversation = "second edit" })));
            newer.Message.Key.FromMe = true;
            conv.Messages.Add(mine);
            conv.Messages.Add(newer);
            conv.Messages.Add(Msg("other", 1_700_000_050, new Message { Conversation = "unrelated" }));
            var sync = new HistorySync();
            sync.Conversations.Add(conv);

            HistoryMessageWriteBatch batch = HistoryMessageBuilder.Build(sync, "sync-1");

            HistoryMessage row = batch.Messages.Single(m => m.MessageId == "orig");
            Assert.Equal("second edit", row.Body);
            Assert.True(row.IsEdited);
            Assert.True(row.IsFromMe);
            Assert.Equal(2, batch.Messages.Count);
            Assert.Equal("orig", HistorySyncContentFilter.FindNewestListable(conv).Key.Id);
        }

        [Fact]
        public void History_caption_edit_without_its_original_is_not_a_message()
        {
            var conv = new Conversation { Id = Chat };
            conv.Messages.Add(Msg("edit-1", 1_700_000_100, EditProtocol(
                "orig",
                new Message { ImageMessage = new Message.Types.ImageMessage { Caption = "new caption" } })));
            var sync = new HistorySync();
            sync.Conversations.Add(conv);

            HistoryMessageWriteBatch batch = HistoryMessageBuilder.Build(sync, "sync-1");

            Assert.Empty(batch.Messages);
            Assert.Single(batch.Edits);
        }

        private static HistorySyncMsg Msg(string id, ulong unix, Message message)
        {
            return new HistorySyncMsg
            {
                Message = new WebMessageInfo
                {
                    Key = new MessageKey { Id = id, RemoteJid = Chat, FromMe = false },
                    Message = message,
                    MessageTimestamp = unix
                }
            };
        }
    }
}
