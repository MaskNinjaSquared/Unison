// =============================================================================
// ISessionStorageWipe
//
// Disk and OS side of a logout wipe: credentials, Signal/Noise keys, message
// and roster stores, toasts. Connection teardown and UI clear are not here.
// =============================================================================
using System.Threading.Tasks;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface ISessionStorageWipe
    {
        /// <summary>Remembers the live socket's key store; call before the socket is disposed.</summary>
        void CaptureLiveKeyStore();

        void ClearReconnectRequiredToast();

        /// <summary>Idempotent.</summary>
        Task ClearAuthAsync();

        /// <summary>Clears the captured key store, or the on-disk one when none was captured.</summary>
        Task ClearSignalKeysAsync();

        Task ClearNoiseSessionAsync();

        Task WipeMessageStoreAsync();

        Task ClearGroupRosterAsync();

        void ClearNotifications();
    }
}
