// =============================================================================
// IWaWebClientVersionService
//
// Host-owned WhatsApp Web client version for the Noise ClientPayload.
// Resolve is sync (cache / embedded default); Refresh fetches Baileys JSON.
// =============================================================================
using System.Threading;
using System.Threading.Tasks;

namespace Unison.Core.Contracts
{
    public interface IWaWebClientVersionService
    {
        /// <summary>
        /// Triplet for the next socket connect: the pinned embedded default. Resets the
        /// LocalSettings cache when it is empty or holds a different value.
        /// </summary>
        int[] ResolveForConnect();

        /// <summary>
        /// Best-effort fetch of Baileys <c>baileys-version.json</c>; bumps the cache when
        /// the remote triplet differs. Must not block connect. Not called at startup while
        /// the version is pinned, and <see cref="ResolveForConnect"/> ignores the cache.
        /// </summary>
        Task RefreshFromRemoteAsync(CancellationToken cancellationToken = default(CancellationToken));
    }
}
