using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Resolves a location to share in a chat. WinRT <c>Geolocator</c> lives in the UWP adapter.
    /// </summary>
    public interface ILocationPicker
    {
        /// <summary>
        /// Returns the location to share, or null when the user cancels,
        /// access is denied, or no position is available.
        /// </summary>
        Task<LocationShare> PickAsync();
    }
}
