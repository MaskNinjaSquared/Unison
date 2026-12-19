using System.Threading.Tasks;
using Unison.Core.Helpers;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Picks one device contact to share as a WhatsApp contact card.
    /// WinRT <c>ContactPicker</c> lives in the UWP adapter.
    /// </summary>
    public interface IContactCardPicker
    {
        /// <summary>
        /// Opens the system contact picker. Returns null when the user cancels
        /// or the picker is unavailable.
        /// </summary>
        Task<ContactCardShare> PickAsync();
    }
}
