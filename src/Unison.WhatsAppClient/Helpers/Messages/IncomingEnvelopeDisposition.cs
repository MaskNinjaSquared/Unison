// =============================================================================
// IncomingEnvelopeDisposition
//
// Early exits on an inbound envelope before (or instead of) a chat row.
// MessageFacade.RouteIncomingChatEnvelopeAsync branches on these kinds; the
// pump only queues and builds the request.
// =============================================================================
using Proto;
using Unison.Core.Helpers;

namespace Unison.WhatsAppClient.Helpers
{
    public enum IncomingEnvelopeKind
    {
        /// <summary>Keep walking the chat / render path.</summary>
        Continue = 0,

        PeerDataOperationResponse,
        AppStateSessionOnly,
        Placeholder,
        StatusBroadcast,
        Revoke,
        /// <summary>The sender edited an earlier message (protocol MESSAGE_EDIT).</summary>
        MessageEdit,
        PinInChat,
        /// <summary>Reaction payload (after proto unwrap). Needs UI only when applying.</summary>
        Reaction
    }

    public static class IncomingEnvelopeDisposition
    {
        /// <summary>
        /// Session-control arms that fire before PN/LID alias registration and
        /// before chat routing.
        /// </summary>
        public static IncomingEnvelopeKind ClassifySessionControl(Message message)
        {
            if (message?.ProtocolMessage?.PeerDataOperationRequestResponseMessage != null)
            {
                return IncomingEnvelopeKind.PeerDataOperationResponse;
            }

            if (message?.ProtocolMessage?.AppStateFatalExceptionNotification != null ||
                message?.ProtocolMessage?.AppStateSyncKeyShare != null)
            {
                return IncomingEnvelopeKind.AppStateSessionOnly;
            }

            if (message?.PlaceholderMessage != null)
            {
                return IncomingEnvelopeKind.Placeholder;
            }

            return IncomingEnvelopeKind.Continue;
        }

        /// <summary>
        /// Status broadcast is an address shape, not a message type — checked after
        /// aliases so LID/PN pairs on the envelope still register.
        /// </summary>
        public static IncomingEnvelopeKind ClassifyAddress(string fromJid)
        {
            if (JidHelper.IsStatusBroadcast(fromJid))
            {
                return IncomingEnvelopeKind.StatusBroadcast;
            }

            return IncomingEnvelopeKind.Continue;
        }

        /// <summary>
        /// Chat-scoped controls that need a resolved conversation JID first.
        /// Reaction is classified here (unwrap only) so the pump can leave
        /// <c>route:control</c> without a UI hop when the envelope is ordinary chat content.
        /// </summary>
        public static IncomingEnvelopeKind ClassifyChatControl(Message message)
        {
            if (message?.ProtocolMessage != null && (int)message.ProtocolMessage.Type == 0)
            {
                return IncomingEnvelopeKind.Revoke;
            }

            if (IncomingMessageEdit.IsPayload(message) || MessageSecretEdit.IsPayload(message))
            {
                return IncomingEnvelopeKind.MessageEdit;
            }

            if (message?.PinInChatMessage != null)
            {
                return IncomingEnvelopeKind.PinInChat;
            }

            if (IncomingReactionEnvelope.IsPayload(message))
            {
                return IncomingEnvelopeKind.Reaction;
            }

            return IncomingEnvelopeKind.Continue;
        }
    }
}
