// =============================================================================
// ConnectionHostDependencies
//
// DI-built connection state and wire owners the host only forwards to. Each
// member is its own DI singleton; this type just keeps the host ctor readable
// and goes away with the host.
// =============================================================================
using System;
using Unison.Core.Contracts;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.WhatsAppClient.Connection
{
    public sealed class ConnectionHostDependencies
    {
        public ConnectionHostDependencies(
            ConnectionEventHub events,
            SessionEstablishedGate sessionEstablished,
            ReconnectHost reconnect,
            CurrentSocketHealthHost currentSocketHealth,
            HistoryCatchUpHost historyCatchUp,
            ConnectionSessionHost connectionSession,
            ChatCatalogPersistenceHost catalogPersistence,
            StartupMaintenanceHost startupMaintenance,
            OfflineReplayWireHost offlineReplayWire,
            AuthStore authStore,
            ISessionStorageWipe sessionStorageWipe,
            StartupQuietWaits quietWaits,
            PostSyncMaintenanceIo postSyncIo,
            SelfAccountReader selfAccount,
            IAppVisibility appVisibility,
            SelfIdentityAliases selfAliases,
            ContactLabelDecisionLog contactLabelLog,
            ConnectionHealthHost health,
            ConnectionResumeHost resume,
            ConnectionBrokerTransferHost brokerTransfer,
            ConnectionLifecycleHost lifecycle,
            IReconnectRequiredToast reconnectToast,
            IPairingTraceSink pairingTrace)
        {
            ReconnectToast = reconnectToast ?? throw new ArgumentNullException(nameof(reconnectToast));
            PairingTrace = pairingTrace ?? throw new ArgumentNullException(nameof(pairingTrace));
            Lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
            BrokerTransfer = brokerTransfer ?? throw new ArgumentNullException(nameof(brokerTransfer));
            Resume = resume ?? throw new ArgumentNullException(nameof(resume));
            Health = health ?? throw new ArgumentNullException(nameof(health));
            SelfAliases = selfAliases ?? throw new ArgumentNullException(nameof(selfAliases));
            ContactLabelLog = contactLabelLog ?? throw new ArgumentNullException(nameof(contactLabelLog));
            AppVisibility = appVisibility ?? throw new ArgumentNullException(nameof(appVisibility));
            SelfAccount = selfAccount ?? throw new ArgumentNullException(nameof(selfAccount));
            PostSyncIo = postSyncIo ?? throw new ArgumentNullException(nameof(postSyncIo));
            QuietWaits = quietWaits ?? throw new ArgumentNullException(nameof(quietWaits));
            SessionStorageWipe = sessionStorageWipe
                ?? throw new ArgumentNullException(nameof(sessionStorageWipe));
            AuthStore = authStore ?? throw new ArgumentNullException(nameof(authStore));
            OfflineReplayWire = offlineReplayWire
                ?? throw new ArgumentNullException(nameof(offlineReplayWire));
            CatalogPersistence = catalogPersistence
                ?? throw new ArgumentNullException(nameof(catalogPersistence));
            Reconnect = reconnect ?? throw new ArgumentNullException(nameof(reconnect));
            HistoryCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            ConnectionSession = connectionSession
                ?? throw new ArgumentNullException(nameof(connectionSession));
            StartupMaintenance = startupMaintenance
                ?? throw new ArgumentNullException(nameof(startupMaintenance));
            CurrentSocketHealth = currentSocketHealth
                ?? throw new ArgumentNullException(nameof(currentSocketHealth));
            Events = events ?? throw new ArgumentNullException(nameof(events));
            SessionEstablished = sessionEstablished
                ?? throw new ArgumentNullException(nameof(sessionEstablished));
        }

        public ReconnectHost Reconnect { get; }

        public HistoryCatchUpHost HistoryCatchUp { get; }

        public ConnectionSessionHost ConnectionSession { get; }

        public StartupMaintenanceHost StartupMaintenance { get; }

        public OfflineReplayWireHost OfflineReplayWire { get; }

        public ChatCatalogPersistenceHost CatalogPersistence { get; }

        public CurrentSocketHealthHost CurrentSocketHealth { get; }

        public ConnectionEventHub Events { get; }

        public SessionEstablishedGate SessionEstablished { get; }

        public AuthStore AuthStore { get; }

        public ISessionStorageWipe SessionStorageWipe { get; }

        public StartupQuietWaits QuietWaits { get; }

        public PostSyncMaintenanceIo PostSyncIo { get; }

        public SelfAccountReader SelfAccount { get; }

        public IAppVisibility AppVisibility { get; }

        public SelfIdentityAliases SelfAliases { get; }

        public ContactLabelDecisionLog ContactLabelLog { get; }

        public ConnectionHealthHost Health { get; }

        public ConnectionResumeHost Resume { get; }

        public ConnectionBrokerTransferHost BrokerTransfer { get; }

        public ConnectionLifecycleHost Lifecycle { get; }

        public IReconnectRequiredToast ReconnectToast { get; }

        public IPairingTraceSink PairingTrace { get; }
    }
}
