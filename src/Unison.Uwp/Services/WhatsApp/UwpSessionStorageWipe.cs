// =============================================================================
// UwpSessionStorageWipe
//
// ISessionStorageWipe over the UWP stores: AuthStore, the socket's (or the
// on-disk) FileKeyStore, NoiseSessionStore, message / roster stores, toasts.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Background;
using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Uwp.Client;
using Unison.Uwp.Transport;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.Services.WhatsApp
{
    internal sealed class UwpSessionStorageWipe : ISessionStorageWipe
    {
        private readonly AuthStore _authStore;
        private readonly ConnectionSlot<IWireConnection> _socketSlot;
        private readonly IMessageStore _messageStore;
        private readonly IGroupRosterStore _groupRosterStore;
        private readonly INotificationService _notifications;
        private readonly Func<IKeyStore> _createDiskKeyStore;
        private IKeyStore _capturedKeyStore;

        public UwpSessionStorageWipe(
            AuthStore authStore,
            ConnectionSlot<IWireConnection> socketSlot,
            IMessageStore messageStore,
            IGroupRosterStore groupRosterStore,
            INotificationService notifications,
            Func<IKeyStore> createDiskKeyStore)
        {
            _authStore = authStore ?? throw new ArgumentNullException(nameof(authStore));
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _messageStore = messageStore ?? throw new ArgumentNullException(nameof(messageStore));
            _groupRosterStore = groupRosterStore;
            _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
            _createDiskKeyStore = createDiskKeyStore ?? throw new ArgumentNullException(nameof(createDiskKeyStore));
        }

        public void CaptureLiveKeyStore() => _capturedKeyStore = (_socketSlot.Current as SocketBridge)?.KeyStore;

        public void ClearReconnectRequiredToast()
        {
            string clearToastError;
            BackgroundToastPresenter.ClearReconnectRequired(out clearToastError);
        }

        public async Task ClearAuthAsync()
        {
            try
            {
                await _authStore.ClearAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log("Warning: AuthStore clear failed: " + ex.Message);
            }
        }

        public async Task ClearSignalKeysAsync()
        {
            try
            {
                // ClearAllAsync deletes SignalKeys on disk — never InitializeAsync first (that
                // cold-loads thousands of session/sender-key files and delayed QR by ~1 minute
                // after logout).
                IKeyStore keyStore = _capturedKeyStore ?? _createDiskKeyStore();
                _capturedKeyStore = null;
                await keyStore.ClearAllAsync().ConfigureAwait(false);
                Log("Cleared FileKeyStore / SignalKeys.");
            }
            catch (Exception ex)
            {
                Log("Warning: failed to clear FileKeyStore / SignalKeys: " + ex.Message);
            }
        }

        public async Task ClearNoiseSessionAsync()
        {
            try
            {
                await NoiseSessionStore.ClearAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log("Warning: failed to clear NoiseSessionStore: " + ex.Message);
            }
        }

        public Task WipeMessageStoreAsync() => _messageStore.WipeAllDataAsync();

        public async Task ClearGroupRosterAsync()
        {
            if (_groupRosterStore == null)
            {
                return;
            }

            try
            {
                await _groupRosterStore.ClearAllAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log("Warning: group roster wipe failed: " + ex.Message);
            }
        }

        public void ClearNotifications()
        {
            try
            {
                _notifications.ClearAll();
            }
            catch (Exception ex)
            {
                Log("Warning: failed to clear notifications/tiles: " + ex.Message);
            }
        }

        private static void Log(string message) => VerboseLog.Write("[SessionWipe] " + message);
    }
}
