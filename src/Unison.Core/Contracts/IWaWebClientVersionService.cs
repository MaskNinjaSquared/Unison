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
        /// Triplet for the next socket connect: LocalSettings cache, or embedded default
        /// when empty/invalid (and seeds the setting with that default).
        /// </summary>
        int[] ResolveForConnect();

        /// <summary>
        /// Best-effort fetch of Baileys <c>baileys-version.json</c>; bumps the cache when
        /// the remote triplet differs. Must not block connect.
        /// </summary>
        Task RefreshFromRemoteAsync(CancellationToken cancellationToken = default(CancellationToken));
    }
}
