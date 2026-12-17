using System;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Whether the host currently has a usable internet path. WinRT
    /// <c>NetworkInformation</c> stays in a UWP adapter — façades only ask this port.
    /// </summary>
    public interface INetworkAccess
    {
        bool HasInternetAccess { get; }

        /// <summary>
        /// Raised when connectivity flips from offline (or unknown) to online.
        /// Soft reconnect may cut a pending backoff delay; idle sessions ignore it.
        /// </summary>
        event EventHandler InternetBecameAvailable;
    }
}
