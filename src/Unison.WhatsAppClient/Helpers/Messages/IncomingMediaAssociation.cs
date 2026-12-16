// =============================================================================
// IncomingMediaAssociation
//
// Official clients send an HD photo / video as two messages: the standard copy
// first, then a second copy (usually wrapped in associatedChildMessage) whose
// MessageContextInfo.MessageAssociation points back at the first one with a
// *_DUAL_UPLOAD type. WhatsApp shows one bubble; the child is never a timeline
// row of its own. Desktop may move the HD media onto the standard bubble
// (IMediaQualityTuning); phones keep the standard copy.
// =============================================================================
using Proto;

namespace Unison.WhatsAppClient.Helpers
{
    public struct DualUploadChild
    {
        public bool IsChild;
        public string ParentMessageId;
        public MessageAssociation.Types.AssociationType Type;
        public Message.Types.ImageMessage Image;
        public Message.Types.VideoMessage Video;

        /// <summary>
        /// HD copy that may replace the standard one. HEVC is excluded: Windows playback is
        /// not guaranteed, so the H.264 standard copy stays.
        /// </summary>
        public bool CanReplaceParent =>
            IsChild &&
            Type != MessageAssociation.Types.AssociationType.HevcVideoDualUpload &&
            (Image != null || Video != null);
    }

    public static class IncomingMediaAssociation
    {
        private const int MaxWrapperDepth = 6;

        public static DualUploadChild ReadDualUploadChild(Message message)
        {
            Message current = message;
            for (int i = 0; i < MaxWrapperDepth && current != null; i++)
            {
                MessageAssociation association = current.MessageContextInfo?.MessageAssociation;
                if (association != null && IsDualUpload(association.AssociationType))
                {
                    string parentId = association.ParentMessageKey?.Id;
                    var child = new DualUploadChild
                    {
                        IsChild = !string.IsNullOrWhiteSpace(parentId),
                        ParentMessageId = string.IsNullOrWhiteSpace(parentId) ? null : parentId.Trim(),
                        Type = association.AssociationType
                    };
                    FindMedia(message, out child.Image, out child.Video);
                    return child;
                }

                current = Next(current);
            }

            return default(DualUploadChild);
        }

        private static void FindMedia(
            Message message,
            out Message.Types.ImageMessage image,
            out Message.Types.VideoMessage video)
        {
            image = null;
            video = null;
            Message current = message;
            for (int i = 0; i < MaxWrapperDepth && current != null; i++)
            {
                if (current.ImageMessage != null)
                {
                    image = current.ImageMessage;
                    return;
                }

                if (current.VideoMessage != null)
                {
                    video = current.VideoMessage;
                    return;
                }

                current = Next(current);
            }
        }

        private static Message Next(Message current)
        {
            return current.AssociatedChildMessage?.Message
                ?? current.DeviceSentMessage?.Message
                ?? current.EphemeralMessage?.Message
                ?? current.ViewOnceMessage?.Message
                ?? current.ViewOnceMessageV2?.Message
                ?? current.ViewOnceMessageV2Extension?.Message
                ?? current.DocumentWithCaptionMessage?.Message;
        }

        private static bool IsDualUpload(MessageAssociation.Types.AssociationType type)
        {
            return type == MessageAssociation.Types.AssociationType.HdVideoDualUpload ||
                   type == MessageAssociation.Types.AssociationType.HdImageDualUpload ||
                   type == MessageAssociation.Types.AssociationType.HevcVideoDualUpload;
        }
    }
}
