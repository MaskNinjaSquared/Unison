// =============================================================================
// IncomingReactionEnvelope
//
// Same reaction criterion as Socket MessageContent.GetMessageType and the
// background broker toast filter (Background must not reference this assembly).
// =============================================================================
using System;
using Proto;

namespace Unison.WhatsAppClient.Helpers
{
    public static class IncomingReactionEnvelope
    {
        /// <summary>Stanza <c>type=reaction</c> (message or enc child attribute).</summary>
        public static bool IsWireType(string type)
        {
            return !string.IsNullOrWhiteSpace(type) &&
                   string.Equals(
                       type.Trim(),
                       "reaction",
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Plain or encrypted reaction after proto unwrap — not a timeline row / toast body.
        /// </summary>
        public static bool IsPayload(Message message)
        {
            Message unwrapped = ProtoMessageUnwrap.Run(message);
            return unwrapped != null &&
                   (unwrapped.ReactionMessage != null ||
                    unwrapped.EncReactionMessage != null);
        }
    }
}
