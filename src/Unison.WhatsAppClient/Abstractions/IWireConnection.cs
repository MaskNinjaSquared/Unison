// =============================================================================
// IWireConnection
//
// The live connection itself: credentials, health, diagnostics and lifecycle.
// This is what the socket slot holds; the connection host, health loop, broker
// transfer and runtime snapshot read it. Sending goes through the other slices.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Client;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IWireConnection : IWireSocket, IDisposable
    {
        // -- State -----------------------------------------------------------

        AuthState Auth { get; }

        /// <summary>True while the first sync after login is still arriving.</summary>
        bool IsAwaitingInitialSync { get; }

        /// <summary>True when the background broker holds the socket instead of us.</summary>
        bool IsSocketOwnedByBroker { get; }

        bool HasFreshConnection(TimeSpan maximumSilence);

        bool HasStalledNodeProcessing(TimeSpan maximumStall);

        /// <summary>
        /// True while the offline stanza queue is draining (handlers run off the serial
        /// dispatch chain). Health uses this to avoid tearing down mid-replay.
        /// </summary>
        bool IsDrainingOffline { get; }

        int PendingOfflineCount { get; }

        bool HasStalledOfflineProcessing(TimeSpan maximumStall);

        // -- Diagnostics -----------------------------------------------------

        int QueuedNodeProcessingCount { get; }

        int PendingQueryCount { get; }

        /// <summary>Duration of the last finished serial dispatch pass, in milliseconds.</summary>
        long LastDispatchDurationMs { get; }

        /// <summary>Tag of the node that last finished dispatch.</summary>
        string LastDispatchNodeTag { get; }

        long DecodedNodeCount { get; }

        long InboundFrameCount { get; }

        DateTime LastInboundFrameUtc { get; }

        DateTime LastNodeProcessingProgressUtc { get; }

        string TransportName { get; }

        // -- Lifecycle -------------------------------------------------------

        Task ConnectAsync();

        void Disconnect();

        /// <summary>
        /// Tells WhatsApp to unlink this device, then closes. <see cref="Disconnect"/> only drops
        /// the connection; this is what makes the phone stop listing us as a linked device.
        /// </summary>
        Task LogoutAsync(string reason = null);

        Task InitializeKeyStoreAsync();

        /// <summary>Round-trips a ping to tell a live socket from one that only looks alive.</summary>
        Task<bool> ProbeConnectionAsync(int timeoutMs = 12000);

        /// <summary>Hands the socket to the background broker so it survives suspension.</summary>
        Task<bool> TransferSocketToBrokerAsync(string reason);

        /// <summary>Takes the socket back from the broker when the app returns to the foreground.</summary>
        Task<bool> ReclaimSocketFromBrokerAsync();
    }
}
