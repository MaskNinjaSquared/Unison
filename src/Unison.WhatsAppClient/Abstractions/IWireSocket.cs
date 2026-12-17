// =============================================================================
// IWireSocket
//
// What every slice of the live socket shares: whether it can carry a stanza now,
// and the id generator for the stanzas it sends. The slices (connection, messages,
// groups, chats, channels, history, contacts) each extend this; SocketBridge
// implements all of them, and a consumer names only the slice it uses.
// =============================================================================
namespace Unison.WhatsAppClient.Abstractions
{
    public interface IWireSocket
    {
        bool IsConnected { get; }

        bool IsHandshakeComplete { get; }

        string GenerateMessageId();
    }
}
