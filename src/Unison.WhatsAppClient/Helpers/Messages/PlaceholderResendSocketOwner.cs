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
        private readonly Func<IHistoryWireSocket> _socket;

        public PlaceholderResendSocketOwner(Func<IHistoryWireSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool IsHandshakeComplete =>
            _socket() != null && _socket().IsHandshakeComplete;

        public string GenerateMessageId() => _socket().GenerateMessageId();

        public Task<string> RequestPlaceholderResendAsync(MissingMessageCandidate target, string stanzaId) =>
            _socket().RequestPlaceholderResendAsync(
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
