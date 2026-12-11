using System.Linq;
using Proto;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class IncomingMediaAssociationTests
    {
        private static Message HdChild(string parentId, MessageAssociation.Types.AssociationType type)
        {
            return new Message
            {
                AssociatedChildMessage = new Message.Types.FutureProofMessage
                {
                    Message = new Message
                    {
                        VideoMessage = Video(2),
                        MessageContextInfo = new MessageContextInfo
                        {
                            MessageAssociation = new MessageAssociation
                            {
                                AssociationType = type,
                                ParentMessageKey = new MessageKey { Id = parentId }
                            }
                        }
                    }
                }
            };
        }

        private static Message.Types.VideoMessage Video(byte key)
        {
            return new Message.Types.VideoMessage
            {
                Mimetype = "video/mp4",
                MediaKey = Google.Protobuf.ByteString.CopyFrom(new[] { key })
            };
        }

        private static WebMessageInfo Info(string id, ulong ts, Message message)
        {
            return new WebMessageInfo
            {
                Key = new MessageKey { Id = id, RemoteJid = "15550001111@s.whatsapp.net", FromMe = false },
                MessageTimestamp = ts,
                Message = message
            };
        }

        [Fact]
        public void Hd_video_child_inside_associated_child_message_is_detected()
        {
            DualUploadChild child = IncomingMediaAssociation.ReadDualUploadChild(
                HdChild("PARENT1", MessageAssociation.Types.AssociationType.HdVideoDualUpload));

            Assert.True(child.IsChild);
            Assert.Equal("PARENT1", child.ParentMessageId);
        }

        [Fact]
        public void Self_sent_hd_child_keeps_its_parent_link_after_device_sent_unwrap()
        {
            var wire = new Message
            {
                DeviceSentMessage = new Message.Types.DeviceSentMessage
                {
                    DestinationJid = "15550001111@s.whatsapp.net",
                    Message = new Message { VideoMessage = Video(2) }
                },
                MessageContextInfo = new MessageContextInfo
                {
                    MessageAssociation = new MessageAssociation
                    {
                        AssociationType = MessageAssociation.Types.AssociationType.HdVideoDualUpload,
                        ParentMessageKey = new MessageKey { Id = "PARENT1" }
                    }
                }
            };

            Message unwrapped = Unison.Socket.Messages.MessageDecryptor.UnwrapDeviceSent(wire);
            DualUploadChild child = IncomingMediaAssociation.ReadDualUploadChild(unwrapped);

            Assert.NotNull(unwrapped.VideoMessage);
            Assert.True(child.IsChild);
            Assert.Equal("PARENT1", child.ParentMessageId);
        }

        [Fact]
        public void Media_album_association_is_not_a_dual_upload_child()
        {
            DualUploadChild child = IncomingMediaAssociation.ReadDualUploadChild(
                HdChild("PARENT1", MessageAssociation.Types.AssociationType.MediaAlbum));

            Assert.False(child.IsChild);
        }

        [Fact]
        public void History_drops_hd_child_only_when_parent_is_in_the_conversation()
        {
            var parent = new Message
            {
                VideoMessage = new Message.Types.VideoMessage { Mimetype = "video/mp4" }
            };
            var conv = new Conversation { Id = "15550001111@s.whatsapp.net" };
            conv.Messages.Add(new HistorySyncMsg { Message = Info("PARENT1", 100, parent) });
            conv.Messages.Add(new HistorySyncMsg
            {
                Message = Info("CHILD1", 110, HdChild("PARENT1", MessageAssociation.Types.AssociationType.HdVideoDualUpload))
            });
            conv.Messages.Add(new HistorySyncMsg
            {
                Message = Info("ORPHAN1", 120, HdChild("GONE", MessageAssociation.Types.AssociationType.HdVideoDualUpload))
            });
            var sync = new HistorySync();
            sync.Conversations.Add(conv);

            var ids = HistoryMessageBuilder.Build(sync, "s1").Messages.Select(m => m.MessageId).ToList();

            Assert.Contains("PARENT1", ids);
            Assert.DoesNotContain("CHILD1", ids);
            Assert.Contains("ORPHAN1", ids);
        }

        [Theory]
        [InlineData(true, MessageAssociation.Types.AssociationType.HdVideoDualUpload, 2)]
        [InlineData(false, MessageAssociation.Types.AssociationType.HdVideoDualUpload, 1)]
        [InlineData(true, MessageAssociation.Types.AssociationType.HevcVideoDualUpload, 1)]
        public void History_moves_hd_media_onto_the_standard_row_only_when_preferred(
            bool preferHd,
            MessageAssociation.Types.AssociationType type,
            byte expectedKey)
        {
            var conv = new Conversation { Id = "15550001111@s.whatsapp.net" };
            conv.Messages.Add(new HistorySyncMsg
            {
                Message = Info("PARENT1", 100, new Message { VideoMessage = Video(1) })
            });
            conv.Messages.Add(new HistorySyncMsg { Message = Info("CHILD1", 110, HdChild("PARENT1", type)) });
            var sync = new HistorySync();
            sync.Conversations.Add(conv);

            var rows = HistoryMessageBuilder.Build(sync, "s1", 50, preferHd).Messages;

            var row = Assert.Single(rows);
            Assert.Equal("PARENT1", row.MessageId);
            Assert.Equal(System.Convert.ToBase64String(new[] { expectedKey }), row.MediaKeyBase64);
        }
    }
}
