// =============================================================================
// IAvatarSocket
//
// The slice of the live socket that picture lookups need. The UWP socket
// interface extends it, so the bridge answers these calls unchanged.
// =============================================================================
using System.Threading;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.UseCases.Newsletter;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IAvatarSocket
    {
        bool IsHandshakeComplete { get; }

        Task<BinaryNode> QueryGroupMetadataAsync(
            string groupJid,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <param name="revalidate">
        /// Skip the cached answer, ask the server and keep the fresh one (chat open, broken image).
        /// </param>
        Task<ProfilePictureResult> GetProfilePictureUrlResultAsync(
            string jid,
            string type = "preview",
            bool revalidate = false);

        /// <summary>
        /// Channel (@newsletter) metadata via WMex — name + picture id/path.
        /// Do not use <see cref="GetProfilePictureUrlResultAsync"/> for newsletters.
        /// </summary>
        Task<NewsletterMetadataResult> GetNewsletterMetadataAsync(string jid);
    }

    /// <summary>
    /// Read once per use: the socket is replaced on every reconnect. Null when the bridge is
    /// not the connected socket.
    /// </summary>
    public interface IAvatarSocketProvider
    {
        IAvatarSocket Socket { get; }
    }
}
