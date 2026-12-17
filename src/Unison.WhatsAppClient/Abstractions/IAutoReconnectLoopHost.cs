// =============================================================================
// IAutoReconnectLoopHost
//
// Side effects for AutoReconnectLoopDispatch.
// =============================================================================
using System;
using System.Threading.Tasks;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IAutoReconnectLoopHost
    {
        bool SuppressReconnect { get; }

        bool FatalSessionEnded { get; }

        bool PairingRestartPending { get; }

        bool IsAuthStatePresent { get; }

        bool IsAuthRegistered { get; }

        Task<bool> IsCurrentSocketHealthyAsync();

        Task InitializeAsync();

        Task ConnectAsync();

        TimeSpan ReconnectDelayForAttempt(int attempt);

        /// <summary>
        /// Backoff before the next connect attempt. May complete early when the
        /// host reports network-up while this reconnect slot is held.
        /// </summary>
        Task DelayForReconnectAsync(TimeSpan delay);

        void PublishReconnectingStatus();

        void LogAutoReconnect(string message);

        void TracePairing(string detail);

        void RaiseReconnectLoopError(Exception error);
    }
}
