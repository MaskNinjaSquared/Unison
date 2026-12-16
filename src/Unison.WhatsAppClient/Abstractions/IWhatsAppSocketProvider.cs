// =============================================================================
// IWhatsAppSocketProvider
//
// The live IWhatsAppSocket for the wire adapters. Asked each time: the socket
// is replaced on every reconnect.
// =============================================================================
namespace Unison.WhatsAppClient.Abstractions
{
    public interface IWhatsAppSocketProvider
    {
        /// <summary>Null when no bridge session is connected.</summary>
        IWhatsAppSocket Socket { get; }
    }
}
