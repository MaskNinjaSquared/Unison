// =============================================================================
// BridgeChannelWireActions
//
// Forwards IChannelWireActions to the live IChannelWireSocket from the bridge.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Channels
{
    /// <summary>
    /// Internal: constructor takes the UWP bridge provider (<c>internal</c>), so this type
    /// cannot be public without widening that interface.
    /// </summary>
    public sealed class BridgeChannelWireActions : IChannelWireActions
    {
        private readonly Func<IChannelWireSocket> _socket;

        public BridgeChannelWireActions(Func<IChannelWireSocket> socket)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        }

        public bool IsHandshakeComplete
        {
            get
            {
                IChannelWireSocket socket = _socket();
                return socket != null && socket.IsHandshakeComplete;
            }
        }

        public async Task<ChannelCreatedSnapshot> CreateChannelAsync(string name, string description)
        {
            IChannelWireSocket socket = RequireSocket("channel create");
            Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult created =
                await socket.CreateNewsletterAsync(name, description).ConfigureAwait(false);
            return new ChannelCreatedSnapshot
            {
                Jid = created?.Id,
                ViewerRole = created?.ViewerRole
            };
        }

        public Task UpdateChannelPictureAsync(string channelJid, byte[] jpeg)
        {
            IChannelWireSocket socket = RequireSocket("channel picture");
            return socket.UpdateNewsletterPictureAsync(channelJid, jpeg);
        }

        public async Task<string> FetchViewerRoleAsync(string channelJid)
        {
            IChannelWireSocket socket = _socket();
            if (socket == null || !socket.IsHandshakeComplete)
            {
                return null;
            }

            Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult meta =
                await socket.GetNewsletterMetadataAsync(channelJid).ConfigureAwait(false);
            return meta?.ViewerRole;
        }

        private IChannelWireSocket RequireSocket(string operation)
        {
            IChannelWireSocket socket = _socket();
            if (socket == null || !socket.IsHandshakeComplete)
            {
                throw new InvalidOperationException("Not connected: " + operation + " was not sent.");
            }

            return socket;
        }
    }
}
