// =============================================================================
// IncomingMediaAssociation
//
// Official clients send an HD photo / video as two messages: the standard copy
// first, then a second copy (usually wrapped in associatedChildMessage) whose
// MessageContextInfo.MessageAssociation points back at the first one with a
// *_DUAL_UPLOAD type. WhatsApp shows one bubble; the child is never a timeline
// row of its own.
// =============================================================================
using Proto;

namespace Unison.WhatsAppClient.Helpers
{
    public struct DualUploadChild
    {
        public bool IsChild;
        public string ParentMessageId;
        public MessageAssociation.Types.AssociationType Type;
    }

    public static class IncomingMediaAssociation
    {
        public static DualUploadChild ReadDualUploadChild(Message message)
        {
            Message current = message;
            for (int i = 0; i < 6 && current != null; i++)
            {
                MessageAssociation association = current.MessageContextInfo?.MessageAssociation;
                if (association != null && IsDualUpload(association.AssociationType))
                {
                    string parentId = association.ParentMessageKey?.Id;
                    return new DualUploadChild
                    {
                        IsChild = !string.IsNullOrWhiteSpace(parentId),
                        ParentMessageId = string.IsNullOrWhiteSpace(parentId) ? null : parentId.Trim(),
                        Type = association.AssociationType
                    };
                }

                current = current.AssociatedChildMessage?.Message
                    ?? current.DeviceSentMessage?.Message
                    ?? current.EphemeralMessage?.Message
                    ?? current.ViewOnceMessage?.Message
                    ?? current.ViewOnceMessageV2?.Message
                    ?? current.ViewOnceMessageV2Extension?.Message
                    ?? current.DocumentWithCaptionMessage?.Message;
            }

            return default(DualUploadChild);
        }

        private static bool IsDualUpload(MessageAssociation.Types.AssociationType type)
        {
            return type == MessageAssociation.Types.AssociationType.HdVideoDualUpload ||
                   type == MessageAssociation.Types.AssociationType.HdImageDualUpload ||
                   type == MessageAssociation.Types.AssociationType.HevcVideoDualUpload;
        }
    }
}
