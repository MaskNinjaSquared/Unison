// =============================================================================
// ClearSessionOwner
//
// Owns IClearSessionHost. Disk / OS wipe goes through ISessionStorageWipe;
// connection teardown and in-memory clear stay as ctor ports.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ClearSessionOwner : IClearSessionHost
    {
        private readonly Action<string> _log;
        private readonly ISessionStorageWipe _storage;
        private readonly Action _suppressReconnectToast;
        private readonly Action _nullAuthState;
        private readonly Action _armFatalFlags;
        private readonly Action<string> _stopHealthMonitor;
        private readonly Action _disconnectSocket;
        private readonly Action _resetSessionSignal;
        private readonly Func<bool, Task> _raiseSessionClearedAsync;
        private readonly Func<Task> _yieldAsync;
        private readonly Action _dropSharedFlags;
        private readonly Action _allowPairing;
        private readonly Func<Task> _clearMemoryAsync;

        public ClearSessionOwner(
            Action<string> log,
            ISessionStorageWipe storage,
            Action suppressReconnectToast,
            Action nullAuthState,
            Action armFatalFlags,
            Action<string> stopHealthMonitor,
            Action disconnectSocket,
            Action resetSessionSignal,
            Func<bool, Task> raiseSessionClearedAsync,
            Func<Task> yieldAsync,
            Action dropSharedFlags,
            Action allowPairing,
            Func<Task> clearMemoryAsync)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _suppressReconnectToast = suppressReconnectToast
                ?? throw new ArgumentNullException(nameof(suppressReconnectToast));
            _nullAuthState = nullAuthState
                ?? throw new ArgumentNullException(nameof(nullAuthState));
            _armFatalFlags = armFatalFlags
                ?? throw new ArgumentNullException(nameof(armFatalFlags));
            _stopHealthMonitor = stopHealthMonitor
                ?? throw new ArgumentNullException(nameof(stopHealthMonitor));
            _disconnectSocket = disconnectSocket
                ?? throw new ArgumentNullException(nameof(disconnectSocket));
            _resetSessionSignal = resetSessionSignal
                ?? throw new ArgumentNullException(nameof(resetSessionSignal));
            _raiseSessionClearedAsync = raiseSessionClearedAsync
                ?? throw new ArgumentNullException(nameof(raiseSessionClearedAsync));
            _yieldAsync = yieldAsync ?? throw new ArgumentNullException(nameof(yieldAsync));
            _dropSharedFlags = dropSharedFlags
                ?? throw new ArgumentNullException(nameof(dropSharedFlags));
            _allowPairing = allowPairing
                ?? throw new ArgumentNullException(nameof(allowPairing));
            _clearMemoryAsync = clearMemoryAsync
                ?? throw new ArgumentNullException(nameof(clearMemoryAsync));
        }

        public Task RunAsync() => ClearSessionDispatch.RunAsync(this);

        void IClearSessionHost.LogClearSession(string message) => _log(message);

        void IClearSessionHost.CaptureKeyStoreBeforeDisconnect() => _storage.CaptureLiveKeyStore();

        void IClearSessionHost.SuppressReconnectToastForClear() => _suppressReconnectToast();

        void IClearSessionHost.ClearReconnectRequiredToast() => _storage.ClearReconnectRequiredToast();

        Task IClearSessionHost.ClearAuthStoreEarlyAsync() => _storage.ClearAuthAsync();

        void IClearSessionHost.NullAuthState() => _nullAuthState();

        void IClearSessionHost.ArmFatalDisconnectFlagsForClear() => _armFatalFlags();

        void IClearSessionHost.StopConnectionHealthMonitor(string reason) =>
            _stopHealthMonitor(reason);

        void IClearSessionHost.DisconnectAndDisposeSocket() => _disconnectSocket();

        void IClearSessionHost.ResetSessionEstablishedSignal() => _resetSessionSignal();

        Task IClearSessionHost.RaiseSessionClearedAsync(bool startPairing) =>
            _raiseSessionClearedAsync(startPairing);

        Task IClearSessionHost.YieldAsync() => _yieldAsync();

        Task IClearSessionHost.ClearFileKeyStoreAsync() => _storage.ClearSignalKeysAsync();

        Task IClearSessionHost.ClearAuthStoreIdempotentAsync() => _storage.ClearAuthAsync();

        void IClearSessionHost.DropSharedKeyStoreAndResumeFlags() => _dropSharedFlags();

        Task IClearSessionHost.ClearNoiseSessionAsync() => _storage.ClearNoiseSessionAsync();

        void IClearSessionHost.AllowPairingAfterAuthWipe() => _allowPairing();

        Task IClearSessionHost.WipeMessageStoreAsync() => _storage.WipeMessageStoreAsync();

        Task IClearSessionHost.ClearGroupRosterAsync() => _storage.ClearGroupRosterAsync();

        Task IClearSessionHost.ClearInMemorySessionStateAsync() => _clearMemoryAsync();

        void IClearSessionHost.ClearNotifications() => _storage.ClearNotifications();
    }
}
