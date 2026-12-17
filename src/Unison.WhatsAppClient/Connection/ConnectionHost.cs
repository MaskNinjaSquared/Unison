using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Unison.Baileys.Diagnostics;
using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Socket.Signal;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.WhatsAppClient.Connection
{
    /// <summary>
    /// Connection host: owns the live socket slot, the connect / ensure / pairing entry
    /// points and the session latches. Platform bits (UI dispatcher, memory level,
    /// reconnect toast, pairing trace) arrive as ports, so the host itself is portable.
    /// </summary>
    public partial class ConnectionHost : INotifyPropertyChanged, IConnectionSessionHost, IConnectionEnsureHost, IConnectionPairingStage2Host, IConnectionConnectGateSource, IConnectionConnectPrepareHost, IConnectionSocketAssignment, IConnectionAssignedSocketClearHost, IInitializeConnectionStateHost, IPublishConnectionUpdateHost, IDropCurrentSocketForFastResumeHost, IConnectAsyncHost, IStartupMaintenanceHostPort
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            var handler = PropertyChanged;
            if (handler == null)
            {
                return;
            }

            var args = new PropertyChangedEventArgs(propertyName);
            try
            {
                _ui.RunAsync(() => handler(this, args)).ContinueWith(
                    t => { _ = t.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted);
            }
            catch
            {
                // No dispatcher / teardown: drop the notification rather than crash a worker.
            }
        }

        private readonly IAppVisibility _appVisibility;

        private bool IsAppWindowVisible => _appVisibility.IsWindowVisible;

        private static void Log(string message) => ProtocolRuntimeLog.Write(message);

        /// <summary>Live socket; shared DI slot so connection adapters outside the client see it.</summary>
        private readonly ConnectionSlot<IWireConnection> _socketSlot;
        private readonly LidMappingStore _lidMappings;
        private readonly IConnectionSocketSessionFactory _socketSessions;
        private readonly ConnectionOpenHost _connectionOpen;
        private readonly AuthStore _authStore;
        private readonly IMessageStore _messageStore;
        private readonly Func<IMessageWireIngress> _resolveMessages;
        private readonly Func<IChatService> _resolveChats;
        private readonly Func<IContactService> _resolveContacts;
        private readonly Func<IHistoryWireIngress> _resolveHistory;
        private readonly Func<IDeferredAvatarResolution> _resolveDeferredAvatars;

        private IMessageWireIngress Messages => _resolveMessages != null ? _resolveMessages() : null;

        private IChatService ChatFacade => _resolveChats != null ? _resolveChats() : null;

        private IContactService Contacts => _resolveContacts != null ? _resolveContacts() : null;

        private IDeferredAvatarResolution DeferredAvatars =>
            _resolveDeferredAvatars != null ? _resolveDeferredAvatars() : null;

        private IHistoryWireIngress History => _resolveHistory != null ? _resolveHistory() : null;

        private readonly IAppMemoryInfo _appMemory;
        private readonly ILocalSettings _localSettings;
        private readonly IReconnectRequiredToast _reconnectToast;
        private readonly IPairingTraceSink _pairingTrace;

        /// <summary>
        /// Libera estruturas que podem ser reconstruidas do disco. A conversa aberta e
        /// preservada; caches de conversas inativas sao descartados.
        /// </summary>
        public Task ReleaseMemoryAsync() => _startupHost.ReleaseMemoryAsync();

        private readonly ConnectionSlot<AuthState> _authSlot;
        private readonly CurrentSocketHealthHost _currentSocketHealth;

        private bool _isConnecting = false;

        public bool IsConnecting => _isConnecting;

        public DateTime LastConnectionEventUtc =>
            DiagnosticUtcTicks.ToDateTime(Interlocked.Read(ref _diagnosticsLastConnectionEventUtcTicks));
        /// <summary>Reconnect / pairing / logout latches; shared DI singleton.</summary>
        private readonly ConnectionSessionFlags _sessionFlags;

        /// <summary>
        /// Soft auto-reconnect slot (lock + isReconnecting) lives on
        /// <see cref="SoftReconnectCoordinator"/>, owned by <see cref="ReconnectHost"/>.
        /// </summary>
        private readonly SoftReconnectCoordinator _softReconnect;
        private readonly ReconnectHost _reconnectHost;
        // Health, resume, broker transfer and suspend/shutdown ports are DI owners in
        // Unison.WhatsAppClient; the host keeps only the public entry points.
        private readonly ConnectionHealthHost _health;
        private readonly ConnectionResumeHost _resume;
        private readonly ConnectionBrokerTransferHost _brokerTransfer;
        private readonly ConnectionLifecycleHost _lifecycle;
        /// <summary>
        /// InitializeConnectionStateAsync SemaphoreSlim, owned by
        /// <see cref="InitGateOwner"/>.
        /// </summary>
        private readonly InitGateOwner _initGate;
        private FileKeyStore _sharedKeyStore;
        /// <summary>
        /// Connect + resume/ensure SemaphoreSlim gates, owned by
        /// <see cref="ConnectionGateLocks"/>.
        /// </summary>
        private readonly ConnectionGateLocks _connectionGates = new ConnectionGateLocks();

        private readonly IDispatcher _ui;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly ChatStateStore _chatState;

        // Refactor Phase A: always-on counters. They are intentionally independent
        // from verbose protocol logging and contain no message text or contact data.
        // Applied-message counts live on IncomingMessagePump; decrypted counts on DecryptedEventCounter.
        private long _diagnosticsLastConnectionEventUtcTicks;

        private readonly SessionEstablishedGate _sessionEstablished;
        private readonly ConnectionEventHub _events;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly ConnectionSessionHost _connectionSession;
        private readonly StartupMaintenanceHost _startupHost;
        private readonly StartupQuietWaits _quietWaits;

        private readonly SyncWorkGate _syncWork;
        private readonly OfflineReplayWireHost _offlineReplayWire;
        /// <summary>Catalogue save scheduling, row buffer and the queued-message flush.</summary>
        private readonly ChatCatalogPersistenceHost _catalogPersistence;
        /// <summary>Owned by <see cref="ChatCatalogPersistenceHost"/>.</summary>
        private readonly ClearSessionOwner _clearSession;

        // Offline messages are intentionally kept off the UI thread while a large replay
        // is draining. Keep a compact per-chat summary so the chat list can still be
        // updated after the in-memory message cache is released for inactive chats.
        // Active-chat window size / trim lives on MessageFacade (store cache), not here.
        private readonly PostSyncMaintenanceIo _postSyncIo;
        private readonly SelfProfileState _selfProfile;

        /// <summary>Live transport for composition; UI goes through <see cref="IConnectionService"/> / façades.</summary>
        public IWireConnection Socket => _socketSlot.Current;
        /// <summary>Session keys; the profile the app shows is <see cref="SelfProfileState"/>.</summary>
        public AuthState AuthState => _authSlot.Current;

        public bool IsConnected =>
            _socketSlot.Current != null &&
            _socketSlot.Current.IsConnected &&
            _socketSlot.Current.IsHandshakeComplete;

        public bool IsTransportReady =>
            _socketSlot.Current != null &&
            _socketSlot.Current.IsHandshakeComplete;

        // The chat list lives in ChatStateStore. This property hands out the same instance so
        // existing bindings keep working; message timelines are read through the store / façades
        // (no MessagesByChat alias on the client).
        public ObservableCollection<ChatItem> Chats => _chatState.Chats;

        private readonly ChatRowIndex _chatRows;

        public DisplayNameTable ContactNames => _chatState.PushNames;
        public DisplayNameTable PhoneContactNamesByJid => _chatState.AddressBookNames;

        public JidAliasTable JidAlias { get; }

        /// <summary>Per-chat and full-history requests sent and still owed. Shared with <c>HistoryFacade</c>.</summary>
        private readonly HistoryOnDemandRegistry _historyRequests;
        private readonly SelfAccountReader _selfAccount;
        private readonly SelfIdentityAliases _selfAliases;
        private readonly ContactDisplayNames _displayNames;

        private string CurrentUserName => _selfProfile.Name;

        /// <summary>Account phone digits: UI placeholder when the push name is unknown.</summary>
        public string CurrentUserPhone => _selfAccount.Phone;

        public string CurrentConnectionStatus
        {
            get => _events.CurrentConnectionStatus;
            private set => _events.CurrentConnectionStatus = value;
        }

        /// <summary>
        /// True when ConnectAsync must stand down: the account was refused, or a wipe already
        /// dropped auth and pairing has not yet cleared the latch.
        /// </summary>
        private bool ShouldRefuseConnectBecauseSessionDied() =>
            SessionDiedConnectRefusal.ShouldRefuse(
                _sessionFlags.FatalSessionEnded,
                _authSlot.Current == null,
                _authSlot.Current != null && _authSlot.Current.Registered);
    }
}
