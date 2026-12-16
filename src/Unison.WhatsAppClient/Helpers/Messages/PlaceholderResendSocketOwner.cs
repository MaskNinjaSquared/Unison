// =============================================================================
// PlaceholderResendSocketOwner
//
// IPlaceholderResendSocket over the live socket slot.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class PlaceholderResendSocketOwner : IPlaceholderResendSocket
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _socket;

        public PlaceholderResendSocketOwner(ConnectionSlot<IWhatsAppSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool IsHandshakeComplete =>
            _socket.Current != null && _socket.Current.IsHandshakeComplete;

        public string GenerateMessageId() => _socket.Current.GenerateMessageId();

        public Task<string> RequestPlaceholderResendAsync(MissingMessageCandidate target, string stanzaId) =>
            _socket.Current.RequestPlaceholderResendAsync(
                new Proto.MessageKey
                {
                    RemoteJid = target.ChatJid,
                    Id = target.MessageId,
                    FromMe = target.IsFromMe,
                    Participant = target.Participant ?? string.Empty
                },
                stanzaId);
    }
}
