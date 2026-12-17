// =============================================================================
// UwpConnectionSocketSessionFactory
//
// UWP adapter for IConnectionSocketSessionFactory: news SocketBridge, attaches
// remote façade hooks + SocketEventHandlerWiring, opens WinRT transports.
// Portable ConnectionConnectOpen never names SocketBridge.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Socket.Signal;
using Unison.Uwp.Client;
using Unison.WhatsAppClient.Helpers;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Uwp.Services.WhatsApp
{
    public sealed class UwpConnectionSocketSessionFactory : IConnectionSocketSessionFactory
    {
        private readonly IWhatsAppTransportFactory _transports;
        private readonly ISystemInfoProvider _systemInfo;
        private readonly ProfilePictureQueryCache _pictureCache;
        private readonly ISocketBootstrapTuning _bootstrap;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly ICallService _calls;
        private readonly IWaWebClientVersionService _waWebVersion;
        private readonly PersistedMessageLookup _persistedLookup;
        private readonly SocketRemoteFacades _facades;
        private readonly SocketEventHandlerWiring _eventWiring;
        private readonly BrokerColdRestore _coldRestore;

        public UwpConnectionSocketSessionFactory(
            IWhatsAppTransportFactory transports,
            ISystemInfoProvider systemInfo,
            ProfilePictureQueryCache pictureCache,
            ISocketBootstrapTuning bootstrap,
            IRuntimeDiagnostics diagnostics,
            ICallService calls,
            IWaWebClientVersionService waWebVersion,
            PersistedMessageLookup persistedLookup,
            SocketRemoteFacades facades,
            SocketEventHandlerWiring eventWiring,
            BrokerColdRestore coldRestore)
        {
            _coldRestore = coldRestore ?? throw new ArgumentNullException(nameof(coldRestore));
            _eventWiring = eventWiring ?? throw new ArgumentNullException(nameof(eventWiring));
            _facades = facades ?? throw new ArgumentNullException(nameof(facades));
            _persistedLookup = persistedLookup ?? throw new ArgumentNullException(nameof(persistedLookup));
            _calls = calls ?? throw new ArgumentNullException(nameof(calls));
            _transports = transports ?? throw new ArgumentNullException(nameof(transports));
            _systemInfo = systemInfo ?? throw new ArgumentNullException(nameof(systemInfo));
            _pictureCache = pictureCache ?? throw new ArgumentNullException(nameof(pictureCache));
            _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _waWebVersion = waWebVersion ?? throw new ArgumentNullException(nameof(waWebVersion));
        }

        public object CreateAndWire(ConnectionSocketSessionRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            var auth = request.AuthState as AuthState;
            if (auth == null)
            {
                throw new ArgumentException("AuthState must be a Baileys AuthState.", nameof(request));
            }

            var bridge = new SocketBridge(
                auth,
                request.SharedKeyStore as FileKeyStore,
                request.ReuseLoadedKeyState,
                request.LidMappings as LidMappingStore,
                _pictureCache,
                _bootstrap.InitialPreKeyUploadCount);

            int[] waVersion = _waWebVersion.ResolveForConnect();
            bridge.ApplyWaWebClientVersion(waVersion);
            _diagnostics.Write(
                "connection",
                "wa-web-version-applied",
                "version=" + string.Join(".", Array.ConvertAll(waVersion, v => v.ToString())));

            SocketBridgeRemoteHooks.Attach(
                bridge,
                _facades.Chats(),
                _facades.Contacts(),
                _facades.Messages(),
                _facades.Groups(),
                _calls,
                _persistedLookup.ResolveSentForRetryAsync);

            _eventWiring.Attach(bridge);

            _diagnostics.Write(
                "connection",
                "socket-rewrite-enabled",
                "transport=" + bridge.TransportName);

            return bridge;
        }

        public async Task<object> InitializeKeyStoreAsync(object session)
        {
            var socket = session as IWireConnection;
            if (socket == null)
            {
                return null;
            }

            await socket.InitializeKeyStoreAsync().ConfigureAwait(false);
            return (socket as SocketBridge)?.PersistentKeyStore;
        }

        public async Task ConnectTransportAsync(object session)
        {
            var socket = session as IWireConnection;
            if (socket == null)
            {
                return;
            }

            // Host builds WinRT transports; bridge only runs Noise over them (Init shape).
            var bridge = socket as SocketBridge;
            if (bridge == null)
            {
                throw new InvalidOperationException(
                    "ConnectTransportAsync expects SocketBridge (Init IWaTransport); got " +
                    socket.GetType().FullName);
            }

            if (await _coldRestore.TryResumeAsync(bridge).ConfigureAwait(false))
            {
                return;
            }

            bool mobile = _systemInfo.IsMobile();
            WaTransportConnectAttempt attempt = WaTransportConnectAttempt.Create(
                _transports,
                mobile);

            // Mobile must open StreamSocket first (broker / SocketActivity). Experiment on →
            // PreferStreamSocketOnMobile; factory journals so a MessageWebSocket-only mobile
            // path cannot ship silently.
            _diagnostics.Write(
                "transport",
                "connect-attempt-plan",
                "mobile=" + mobile +
                "; preferStreamOnMobile=" +
                ConnectionStabilityExperiment.PreferStreamSocketOnMobile +
                "; primary=" + (attempt.Primary != null ? attempt.Primary.Name : "null") +
                "; fallback=" + (attempt.Fallback != null ? attempt.Fallback.Name : "none"));

            await bridge.ConnectWithTransportsAsync(attempt.Primary, attempt.Fallback).ConfigureAwait(false);
        }

        public void DisposeSession(object session)
        {
            var disposable = session as IDisposable;
            if (disposable == null)
            {
                return;
            }

            try
            {
                disposable.Dispose();
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Façades the remote hooks call into. Lazy because the façades depend on the client
    /// the factory is built for.
    /// </summary>
    public sealed class SocketRemoteFacades
    {
        public Func<IChatService> Chats { get; set; }

        public Func<IContactService> Contacts { get; set; }

        public Func<IMessageWireIngress> Messages { get; set; }

        public Func<IGroupService> Groups { get; set; }
    }
}
