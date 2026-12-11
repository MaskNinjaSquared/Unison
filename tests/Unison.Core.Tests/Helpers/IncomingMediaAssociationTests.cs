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
                        VideoMessage = new Message.Types.VideoMessage { Mimetype = "video/mp4" },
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
    }
}
