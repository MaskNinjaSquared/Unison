// =============================================================================
// IChannelWireSocket
//
// Channel (@newsletter) writes on the live socket; metadata reads come from the
// avatar slice.
// =============================================================================
using System.Threading.Tasks;
using Unison.Socket.UseCases.Newsletter;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IChannelWireSocket : IAvatarSocket
    {
        /// <summary>
        /// Baileys <c>newsletterCreate</c>. Returns the new channel (id + viewer role);
        /// throws when the server refuses it.
        /// </summary>
        Task<NewsletterMetadataResult> CreateNewsletterAsync(string name, string description);

        /// <summary>Baileys <c>newsletterUpdatePicture</c>. Square JPEG; throws when refused.</summary>
        Task UpdateNewsletterPictureAsync(string newsletterJid, byte[] jpeg);
    }
}
