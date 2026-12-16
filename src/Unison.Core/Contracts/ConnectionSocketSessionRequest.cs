// =============================================================================
// ConnectionSocketSessionRequest
//
// Inputs the UWP socket factory needs to construct + wire one connect attempt.
// AuthState / SharedKeyStore / LidMappings stay opaque so Core does
// not take a Baileys, UWP FileKeyStore or Socket reference.
// =============================================================================
namespace Unison.Core.Contracts
{
    /// <summary>One connect-open build: credentials and key state.</summary>
    public sealed class ConnectionSocketSessionRequest
    {
        /// <summary>Baileys <c>AuthState</c>, shared and mutated by the socket — typed only in the factory.</summary>
        public object AuthState { get; set; }

        /// <summary>UWP <c>FileKeyStore</c> (or null for cold load) — typed only in the factory.</summary>
        public object SharedKeyStore { get; set; }

        public bool ReuseLoadedKeyState { get; set; }

        /// <summary><c>LidMappingStore</c> from Socket — typed only in the UWP factory.</summary>
        public object LidMappings { get; set; }
    }
}
