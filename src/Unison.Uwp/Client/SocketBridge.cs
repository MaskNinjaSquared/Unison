// =============================================================================
// SocketBridge
//
// The Unison.Socket stack behind the client's socket slices.
//
// The connection host and the wire adapters each name one slice - IWireConnection,
// IMessageWireSocket, IGroupWireSocket, IChatAccountSocket, IChannelWireSocket,
// IHistoryWireSocket, IContactWireSocket (and IAvatarSocket through the group and
// channel slices). This class implements all of them over WhatsAppSession; the
// legacy events below are wired by SocketEventHandlerWiring on the UWP side.
//
// The translation is mostly downhill - the new stack publishes richer events
// than the old one had, so most of the work here is throwing detail away.
//
// Broker transfer goes through ConnectionHandler, which lends its transport while
// the broker holds the socket. Adopting a broker socket left by a terminated
// process is not done: the transport closes it on the next connect.
//
// What does not translate is stated rather than faked:
//
//   * The two app-state events. In this mode app state is decoded by
//     AppStateModule rather than by the legacy service, so the notifications
//     that used to drive it are consumed inside the session and the changes
//     arrive through the callbacks on this class instead.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Unison.Background;
using Unison.Baileys.Client;
using Unison.Baileys.Crypto;
using Unison.Baileys.Protocol;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Chats;
using Unison.Core.Helpers.Groups;
using Unison.Core.Models;
using Unison.Socket.Abstractions;
using Unison.Socket.AppState;
using Unison.Socket.Events;
using Unison.Socket.Groups;
using Unison.Socket.Media;
using Unison.Socket.Messages;
using Unison.Socket.Messages.Content;
using Unison.Socket.Models;
using Unison.Socket.Session;
using Unison.Socket.Signal;
using Unison.Socket.Sync;
using Unison.Socket.UseCases.Groups;
using Unison.Socket.UseCases.Auth;
using Unison.Socket.UseCases.Chats;
using Unison.Socket.UseCases.Messages;
using Unison.Socket.WABinary;
using Unison.Uwp.Services;
using Unison.Uwp.Services.Socket;
using Unison.Uwp.Transport;
using ProfilePictureResult = Unison.WhatsAppClient.Abstractions.ProfilePictureResult;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Unison.Persistence;

namespace Unison.Uwp.Client
{
    public sealed class SocketBridge :
        IWireConnection,
        IMessageWireSocket,
        IGroupWireSocket,
        IChatAccountSocket,
        IChannelWireSocket,
        IHistoryWireSocket,
        IContactWireSocket
    {
        private static readonly Task Done = Task.FromResult(true);

        /// <summary>
        /// The shortest gap between two "credentials moved" reports. The host answers each one by
        /// writing the whole auth state - hundreds of prekeys - so a burst has to become one save
        /// rather than hundreds.
        /// </summary>
        private static readonly TimeSpan AuthSaveInterval = TimeSpan.FromSeconds(2);

        /// <summary>
        /// How long a disconnect waits for the session to wind down before walking away from it.
        /// Long enough for an orderly close, short enough that the user does not read it as a
        /// hang if something on the way out is stuck.
        /// </summary>
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

        /// <summary>
        /// How long a published Status waits for the server's ack before it is reported as sent.
        /// The ack normally lands in well under a second; silence past this is read as taken,
        /// because a Status that did arrive must not be reported as failed.
        /// </summary>
        private static readonly TimeSpan StatusAckTimeout = TimeSpan.FromSeconds(8);

        private const long TrustedContactTokenBucketDurationSeconds = 604800;
        private const int TrustedContactTokenBucketCount = 4;

        /// <summary>Dedupes Baileys-style fire-and-forget tctoken issuance per peer.</summary>
        private readonly HashSet<string> _tcTokenIssuanceInFlight =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly object _tcTokenIssuanceLock = new object();

        private readonly AuthState _authState;
        private readonly FileKeyStore _keyStore;
        private readonly bool _reuseLoadedKeyState;
        private readonly SignalHandler _signal;
        private readonly LidMappingStore _lidMappings;
        private readonly ProfilePictureQueryCache _pictureCache;
        private readonly IEncryptedMediaDownloader _downloader;
        private readonly SocketConfig _config = CreateSocketConfig();

        /// <summary>
        /// Match legacy SocketClient headers. MessageWebSocket on Mobile without a browser
        /// User-Agent has been observed to abort during Noise (1.9.6: receive failure ~10s).
        /// </summary>
        private static SocketConfig CreateSocketConfig()
        {
            var config = new SocketConfig
            {
                UserAgent =
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                    "(KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36"
            };

            // KeepAlive / query-timeout knobs for ConnectionStabilityExperiment (Core).
            if (ConnectionStabilityExperiment.Enabled)
            {
                config.KeepAliveSilenceFloor = ConnectionStabilityExperiment.KeepAliveSilenceFloor;
                config.KeepAliveDeferWhilePendingQueries =
                    ConnectionStabilityExperiment.KeepAliveDeferWhilePendingQueries;
                config.TreatQueryTimeoutAsConnectionLost =
                    ConnectionStabilityExperiment.TreatQueryTimeoutAsConnectionLost;
            }

            return config;
        }

        /// <summary>
        /// Overrides <see cref="SocketConfig.Version"/> from the host cache/fetch
        /// (<see cref="IWaWebClientVersionService"/>). Must run before Noise connect.
        /// </summary>
        public void ApplyWaWebClientVersion(int[] version)
        {
            if (version == null || version.Length != 3)
            {
                return;
            }

            _config.Version = (int[])version.Clone();
        }
        private readonly ISocketLog _log;
        private readonly object _gate = new object();

        /// <summary>
        /// One bus for the life of the bridge, handed to every session instead of letting each
        /// build its own.
        /// </summary>
        /// <remarks>
        /// A session-owned bus dies with the session, and history is what dies with it: chunks are
        /// downloaded and inflated on a queue that outlives the connection that announced them, so
        /// a reconnect mid-sync left every remaining chunk publishing into a disposed bus. The work
        /// was done - hundreds of chats, thousands of messages, the LID pairs - and then thrown
        /// away with an ObjectDisposedException, which is why a synced account could still show a
        /// list of phone numbers. Nothing about a batch of events belongs to the socket that
        /// carried it.
        /// </remarks>
        private readonly WaEventBuffer _events;

        private WhatsAppSession _session;
        private WaTransportAdapter _transport;
        private MessageModule _messages;
        private MediaModule _media;
        private AppStateModule _appState;
        private GroupsModule _groups;
        private IDisposable _dirtyRoute;
        private OfflineSyncCoordinator _offline;

        private long _inboundFrameCount;
        private long _decodedNodeCount;
        private DateTime _lastInboundFrameUtc = DateTime.MinValue;
        private DateTime _lastNodeProcessingProgressUtc = DateTime.MinValue;
        private bool _awaitingInitialSync;
        private bool _handshakeComplete;
        private string _appStateKeyId;
        private bool _disposed;
        private string _activeTransportName = "unison-socket/none";

        private readonly object _authGate = new object();
        private DateTime _lastAuthSaveUtc = DateTime.MinValue;
        private bool _authSaveScheduled;
        private AccountInfo _persistedAccount;

        public SocketBridge(
            AuthState authState,
            FileKeyStore sharedKeyStore,
            bool reuseLoadedKeyState,
            LidMappingStore lidMappings = null,
            ProfilePictureQueryCache pictureCache = null,
            int initialPreKeyUploadCount = 0)
        {
            if (authState == null)
            {
                throw new ArgumentNullException(nameof(authState));
            }

            if (initialPreKeyUploadCount > 0)
            {
                _config.InitialPreKeyCount = initialPreKeyUploadCount;
            }

            _pictureCache = pictureCache;

            _authState = authState;
            _appStateKeyId = authState.MyAppStateKeyId;

            // Same reasoning as the legacy client: reloading every Signal file is the slowest
            // part of a resume, so a store that is already warm is kept.
            _keyStore = sharedKeyStore ?? new FileKeyStore(new WinRtAppDataPaths(), RuntimeDiagnosticsService.Instance);
            _reuseLoadedKeyState = sharedKeyStore != null && reuseLoadedKeyState;
            _signal = new SignalHandler(_authState, _keyStore);
            // Prefer the DI singleton so JidAliasTable and ContactFacade share one cache (3.7b).
            _lidMappings = lidMappings ?? new LidMappingStore(
                new LidMappingStorageAdapter(new SqliteLidMappingStorage(new WinRtAppDataPaths())));
            _log = new DelegateSocketLog(line =>
            {
                Diag.W("[Bridge] " + line);
                // Group relay details must reach Runtime Health even when SessionLogger diag is off.
                if (!string.IsNullOrEmpty(line) &&
                    line.IndexOf("[Send] Group", StringComparison.Ordinal) >= 0)
                {
                    RuntimeDiagnosticsService.Instance.Write("send", "group-relay", line);
                }
                else if (!string.IsNullOrEmpty(line) &&
                         line.IndexOf("Distributed the sender key", StringComparison.Ordinal) >= 0)
                {
                    RuntimeDiagnosticsService.Instance.Write("send", "group-skdm", line);
                }
                // Tells "phone never sent history" apart from "download failed / chunk skipped".
                else if (!string.IsNullOrEmpty(line) &&
                         line.IndexOf("[History]", StringComparison.Ordinal) >= 0)
                {
                    RuntimeDiagnosticsService.Instance.Write("history", "socket-chunk", line);
                }
                // A history notification rides an own-device message; if that fails here it never lands.
                else if (!string.IsNullOrEmpty(line) &&
                         line.IndexOf("[Decrypt] Failed", StringComparison.Ordinal) >= 0)
                {
                    RuntimeDiagnosticsService.Instance.Write("messages", "decrypt-failed", line);
                }
                // A refused send only shows as a bare code in the ack; without it a Status looks published.
                else if (!string.IsNullOrEmpty(line) &&
                         (line.IndexOf("[Ack] Server refused", StringComparison.Ordinal) >= 0 ||
                          line.IndexOf("[Send] Status", StringComparison.Ordinal) >= 0))
                {
                    RuntimeDiagnosticsService.Instance.Write("send", "ack-refused-or-status", line);
                }
                else if (!string.IsNullOrEmpty(line) &&
                         line.IndexOf("[Query]", StringComparison.Ordinal) >= 0)
                {
                    RuntimeDiagnosticsService.Instance.Write("protocol", "query", line);
                }
                else if (!string.IsNullOrEmpty(line) &&
                         line.IndexOf("[Call]", StringComparison.Ordinal) >= 0)
                {
                    // preaccept / accept / reject / terminate — health send=* only counts chat.
                    RuntimeDiagnosticsService.Instance.Write("call", "signaling", line);
                }
            });
            _downloader = new HttpEncryptedMediaDownloader(_log);
            _events = new WaEventBuffer(_log);

            // Subscribed once, for as long as the bridge exists. Never unsubscribed: the batches
            // still in flight when a connection ends are the ones worth keeping.
            _events.Process(OnEventBatchAsync);

            Diag.W("[Bridge] Built over Unison.Socket. Registered=" + _authState.Registered +
                   "; me=" + (_authState.Me != null ? _authState.Me.Id : "(none)") +
                   "; reuseKeyState=" + (sharedKeyStore != null && reuseLoadedKeyState));
        }

        // -- Events ----------------------------------------------------------

        public event EventHandler OnAuthStateUpdate;

        public event EventHandler OnSessionInitialized;

        public event EventHandler<BinaryNode> OnMessage;

        public event EventHandler<BinaryNode> OnReceiptReceived;

        public event EventHandler<Exception> OnError;

        public event EventHandler<MissingMessageEventArgs> OnMissingMessageDetected;

        public event EventHandler<OutgoingMessageStatusEventArgs> OnOutgoingMessageStatusChanged;

        public event EventHandler<PresenceUpdateEventArgs> OnPresenceUpdate;

        public event EventHandler<global::Proto.HistorySync> OnHistorySyncReceived;

        public event EventHandler<string> OnConnectionUpdate;

        public event EventHandler<string> OnQRCodeReceived;

        public event EventHandler<string> OnStreamError;

        public event Func<object, DecryptedMessageEventArgs, Task> OnDecryptedMessageReceived;

        public event Func<object, DirtyNotificationEventArgs, Task> OnDirtyNotificationReceived;

        public event Func<object, int, Task> OnReceivedPendingNotifications;

        // -- Host callbacks --------------------------------------------------

        /// <summary>
        /// A chat's shared settings moved - muted, archived, pinned, read. These come from app
        /// state, which the legacy service no longer decodes in this mode, so whoever builds the
        /// bridge has to apply them.
        /// </summary>
        public Func<ChatUpdate, Task> ChatSettingsChanged { get; set; }

        /// <summary>A contact's name or LID changed, from the address book collection.</summary>
        public Func<ContactUpdate, Task> ContactChanged { get; set; }

        /// <summary>
        /// The same, for the sources that produce contacts by the thousand: a history chunk, a
        /// group listing.
        /// </summary>
        /// <remarks>
        /// Separate from <see cref="ContactChanged"/> rather than replacing it because the host
        /// can act on a set far more cheaply than on its members one at a time - it resolves every
        /// address before touching the chat list at all. Handing a sync's worth of pairs over one
        /// call at a time is what made the window stop repainting during one.
        /// </remarks>
        public Func<IReadOnlyList<ContactUpdate>, Task> ContactsChanged { get; set; }

        /// <summary>The user renamed themselves on another device.</summary>
        public Func<string, Task> SelfPushNameChanged { get; set; }

        /// <summary>Full Favourites list from app-state; host replaces local membership.</summary>
        public Func<IReadOnlyList<string>, Task> FavoritesListChanged { get; set; }

        /// <summary>
        /// Group subject from upsert/update. Host updates the name cache; when
        /// <see cref="GroupSubjectChangeNotifyRequest.EmitTimelineLine"/> is true it also
        /// inserts a rename system line.
        /// </summary>
        public Func<GroupSubjectChangeNotifyRequest, Task> GroupSubjectChanged { get; set; }

        /// <summary>
        /// Group description from upsert/update. Separate from
        /// <see cref="GroupSubjectChanged"/> because a description change carries no subject and
        /// the subject path drops anything without one.
        /// </summary>
        public Func<GroupDescriptionChangeNotifyRequest, Task> GroupDescriptionChanged { get; set; }

        /// <summary>
        /// <c>w:gp2</c> participant <c>add</c> (Baileys <c>GROUP_PARTICIPANT_ADD</c>).
        /// Host inserts GroupJoin system lines — not stubbed on the wire as WebMessageInfo.
        /// </summary>
        public Func<IReadOnlyList<GroupJoinNotifyRequest>, Task> GroupParticipantsJoined { get; set; }

        /// <summary>
        /// Live <c>CallHandler</c> / <c>WaEventKind.Call</c> terminal statuses → chat chrome.
        /// </summary>
        public Func<IReadOnlyList<CallEventNotifyRequest>, Task> CallEvents { get; set; }

        /// <summary>
        /// <c>w:gp2</c> participant <c>remove</c> (leave / kick). Host inserts leave system lines.
        /// </summary>
        public Func<IReadOnlyList<GroupLeaveNotifyRequest>, Task> GroupParticipantsLeft { get; set; }

        /// <summary>
        /// <c>w:gp2</c> add/remove whose participant list may include this account.
        /// The façade decides whether any JID is self (Baileys <c>chat.readOnly</c>).
        /// Args: group JID, participant JIDs (and phone aliases), still a member.
        /// </summary>
        public Func<string, IReadOnlyList<string>, bool, Task> GroupSelfMembershipChanged { get; set; }

        /// <summary>
        /// Every <c>w:gp2</c> participants change (add / remove / promote / demote / modify),
        /// so the roster updates only the people it names.
        /// </summary>
        public Action<Unison.Core.Models.GroupRosterEvent> GroupRosterEventReceived { get; set; }

        /// <summary>A chat was deleted on another device.</summary>
        public Func<string, Task> ChatDeleted { get; set; }

        /// <summary>
        /// Produces a message we sent earlier, so a retry receipt can be answered after the
        /// socket's own short-lived cache has dropped it. A peer that was offline complains
        /// hours later, and by then the host's store is the only place the message still exists.
        /// Returning null is a valid answer and simply means the retry goes unanswered.
        /// </summary>
        public Func<string, string, Task<global::Proto.Message>> ResolveSentMessage { get; set; }

        /// <summary>
        /// A message was deleted for this account only. Deleting for everyone is a message rather
        /// than an app state change and arrives through the normal receive path.
        /// </summary>
        public Func<MessageEnvelopeKey, Task> MessageDeleted { get; set; }

        // -- State -----------------------------------------------------------

        public AuthState Auth
        {
            get { return _authState; }
        }

        /// <summary>
        /// The live session, or null between connections. Facades that already speak the new
        /// stack's language reach it through here instead of through this interface.
        /// </summary>
        public WhatsAppSession Session
        {
            get { return Current; }
        }

        public IKeyStore KeyStore
        {
            get { return _keyStore; }
        }

        public FileKeyStore PersistentKeyStore
        {
            get { return _keyStore; }
        }

        public bool IsConnected
        {
            get
            {
                var session = Current;
                return session != null && session.Connection.IsConnected;
            }
        }

        public bool IsHandshakeComplete
        {
            get { return _handshakeComplete; }
        }

        public bool IsAwaitingInitialSync
        {
            get { return _awaitingInitialSync; }
        }

        public bool IsSocketOwnedByBroker
        {
            get
            {
                var session = Current;
                return session != null && session.Connection.IsOwnedByBroker;
            }
        }

        public bool HasFreshConnection(TimeSpan maximumSilence)
        {
            if (!IsConnected || !_handshakeComplete)
            {
                return false;
            }

            // Experiment: trust the handler's last wire frame so a busy decode queue does
            // not look like a dead socket to the health monitor.
            if (ConnectionStabilityExperiment.UseWireFrameFreshness)
            {
                DateTimeOffset? wire = Current?.Connection?.LastReceivedAt;
                if (wire.HasValue)
                {
                    return DateTime.UtcNow - wire.Value.UtcDateTime <= maximumSilence;
                }
            }

            return _lastInboundFrameUtc != DateTime.MinValue &&
                   DateTime.UtcNow - _lastInboundFrameUtc <= maximumSilence;
        }

        /// <summary>
        /// True when the serial node-dispatch chain has held work longer than
        /// <paramref name="maximumStall"/>. Distinct from inbound-frame silence.
        /// </summary>
        public bool HasStalledNodeProcessing(TimeSpan maximumStall)
        {
            WhatsAppSession session = Current;
            return session != null &&
                session.Connection != null &&
                session.Connection.HasStalledNodeProcessing(maximumStall);
        }

        public bool IsDrainingOffline
        {
            get
            {
                MessageModule messages = TryGetMessages();
                return messages != null && messages.Nodes != null && messages.Nodes.IsDrainingOffline;
            }
        }

        public int PendingOfflineCount
        {
            get
            {
                MessageModule messages = TryGetMessages();
                return messages != null && messages.Nodes != null
                    ? messages.Nodes.PendingOfflineCount
                    : 0;
            }
        }

        public bool HasStalledOfflineProcessing(TimeSpan maximumStall)
        {
            MessageModule messages = TryGetMessages();
            return messages != null &&
                messages.Nodes != null &&
                messages.Nodes.HasStalledOfflineProcessing(maximumStall);
        }

        // -- Diagnostics -----------------------------------------------------

        public int QueuedNodeProcessingCount
        {
            get
            {
                WhatsAppSession session = Current;
                return session != null && session.Connection != null
                    ? session.Connection.QueuedNodeProcessingCount
                    : 0;
            }
        }

        public int PendingQueryCount
        {
            get
            {
                WhatsAppSession session = Current;
                return session != null && session.Connection != null
                    ? session.Connection.PendingQueryCount
                    : 0;
            }
        }

        public long LastDispatchDurationMs
        {
            get
            {
                WhatsAppSession session = Current;
                return session != null && session.Connection != null
                    ? session.Connection.LastDispatchDurationMs
                    : 0;
            }
        }

        public string LastDispatchNodeTag
        {
            get
            {
                WhatsAppSession session = Current;
                return session != null && session.Connection != null
                    ? session.Connection.LastDispatchNodeTag
                    : string.Empty;
            }
        }

        public long DecodedNodeCount
        {
            get { return Interlocked.Read(ref _decodedNodeCount); }
        }

        public long InboundFrameCount
        {
            get { return Interlocked.Read(ref _inboundFrameCount); }
        }

        public DateTime LastInboundFrameUtc
        {
            get { return _lastInboundFrameUtc; }
        }

        public DateTime LastNodeProcessingProgressUtc
        {
            get { return _lastNodeProcessingProgressUtc; }
        }

        public string TransportName
        {
            get { return _activeTransportName ?? "unison-socket/none"; }
        }

        // -- Lifecycle -------------------------------------------------------

        public async Task InitializeKeyStoreAsync()
        {
            await _keyStore.InitializeCriticalAsync();
            await RestoreDurableCredentialsAsync();

            var warm = Task.Run(async () =>
            {
                try
                {
                    // The socket and the chat list get first access to storage; everything else
                    // can arrive while the handshake is in flight.
                    await Task.Delay(1500);
                    await _keyStore.WarmSecondaryCachesAsync();
                }
                catch (Exception ex)
                {
                    RuntimeDiagnosticsService.Instance.RecordException(
                        "connection",
                        "key-store-secondary-warm-failed",
                        ex);
                }
            });

            GC.KeepAlive(warm);
        }

        /// <summary>
        /// Puts back the part of the credentials that never went into the auth-state json:
        /// the signed device identity, the one-time prekeys and the Signal sessions all live
        /// in the key store, and AuthState starts every process empty of them.
        ///
        /// Without this the account looks logged in and behaves like a stranger. The identity
        /// is what a first message to someone carries as proof of who signed it, the prekeys
        /// are what lets us open what a peer sends after fetching one of ours, and the sessions
        /// are the ratchets both sides are already halfway through - so a restart turned every
        /// conversation into one where nothing sent could be read.
        /// </summary>
        private async Task RestoreDurableCredentialsAsync()
        {
            if (_reuseLoadedKeyState)
            {
                // The process never died; the state in memory is the live one.
                Diag.W("[Bridge] Reusing loaded key state: sessions=" + _authState.Sessions.Count +
                       "; prekeys=" + _authState.PreKeys.Count +
                       "; account=" + (_authState.Account != null));
                return;
            }

            try
            {
                if (_authState.Account == null)
                {
                    var account = await _keyStore.GetAccountAsync();
                    if (account != null)
                    {
                        _authState.Account = account;
                        _persistedAccount = account;
                    }
                }

                var preKeys = await _keyStore.GetAllPreKeysAsync();
                foreach (var preKey in preKeys)
                {
                    if (!_authState.PreKeys.ContainsKey(preKey.Key))
                    {
                        _authState.PreKeys[preKey.Key] = preKey.Value;
                    }
                }

                await _signal.LoadSessionsFromStoreAsync();

                Diag.W("[Bridge] Restored credentials: sessions=" + _authState.Sessions.Count +
                       "; prekeys=" + _authState.PreKeys.Count +
                       "; account=" + (_authState.Account != null));
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "connection",
                    "key-store-credentials-restore-failed",
                    ex);
            }
        }

        /// <summary>
        /// <see cref="IWireConnection"/> entry. The live host must call
        /// <see cref="ConnectWithTransportsAsync"/> so WinRT construction stays outside the bridge.
        /// </summary>
        public Task ConnectAsync()
        {
            throw new InvalidOperationException(
                "SocketBridge requires ConnectWithTransportsAsync — the host supplies IWhatsAppTransport.");
        }

        /// <summary>
        /// Opens Noise over host-supplied transports (Init(IWaTransport) shape). Tries
        /// <paramref name="fallback"/> only when primary connect throws.
        /// </summary>
        public async Task ConnectWithTransportsAsync(
            IWhatsAppTransport primary,
            IWhatsAppTransport fallback = null)
        {
            if (primary == null)
            {
                throw new ArgumentNullException(nameof(primary));
            }

            // Reconnecting through the same instance is allowed; leaving the previous session
            // attached would give us two sockets raising the same events.
            if (Current != null)
            {
                Disconnect();
            }

            Raise(OnConnectionUpdate, "connecting");

            RuntimeDiagnosticsService.Instance.Write(
                "transport",
                "socket-bridge-connect-order",
                "primary=" + (primary.Name ?? "unknown") +
                "; fallback=" + (fallback != null ? (fallback.Name ?? "unknown") : "none"));

            bool usedFallback = false;
            try
            {
                await ConnectWithTransportAsync(primary).ConfigureAwait(false);
            }
            catch (Exception primaryFailure)
            {
                if (fallback == null)
                {
                    throw;
                }

                RuntimeDiagnosticsService.Instance.RecordException(
                    "transport",
                    "primary-connect-failed-fallback",
                    primaryFailure);
                Disconnect();
                usedFallback = true;
                await ConnectWithTransportAsync(fallback).ConfigureAwait(false);
            }
            finally
            {
                if (!usedFallback && fallback != null)
                {
                    try
                    {
                        fallback.Dispose();
                    }
                    catch
                    {
                    }
                }
            }

            _handshakeComplete = true;
            Raise(OnConnectionUpdate, "connected");
        }

        private async Task ConnectWithTransportAsync(IWhatsAppTransport innerTransport)
        {
            if (innerTransport == null)
            {
                throw new ArgumentNullException(nameof(innerTransport));
            }

            WhatsAppSession session = AttachSession(innerTransport, expectOfflineBacklog: _authState.Registered);
            await session.ConnectAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Adopts the socket the broker held before this process, in place of a connect. True
        /// only when the server answered a ping over <paramref name="noise"/>; on false nothing
        /// was reported, the transport is disposed and the caller connects fresh.
        /// </summary>
        public async Task<bool> TryResumeFromBrokerAsync(
            IWhatsAppTransport innerTransport,
            NoiseSessionState noise,
            TimeSpan livenessTimeout)
        {
            if (innerTransport == null)
            {
                throw new ArgumentNullException(nameof(innerTransport));
            }

            if (!_authState.Registered)
            {
                innerTransport.Dispose();
                return false;
            }

            if (Current != null)
            {
                Disconnect();
            }

            Raise(OnConnectionUpdate, "connecting");

            // An open session gets no new <ib offline>, so there is no backlog to wait for.
            WhatsAppSession session = AttachSession(innerTransport, expectOfflineBacklog: false);
            bool resumed;
            try
            {
                resumed = await session.ResumeFromBrokerAsync(
                    noise,
                    livenessTimeout,
                    () =>
                    {
                        _handshakeComplete = true;
                        Raise(OnConnectionUpdate, "connected");
                    }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException("socket-broker", "cold-restore-failed", ex);
                resumed = false;
            }

            if (!resumed)
            {
                Disconnect();
                return false;
            }

            await NoiseSessionStore.ClearAsync().ConfigureAwait(false);
            return true;
        }

        private WhatsAppSession AttachSession(IWhatsAppTransport innerTransport, bool expectOfflineBacklog)
        {
            var transport = new WaTransportAdapter(innerTransport);
            var session = new WhatsAppSession(transport, _authState, _config, _log, events: _events);

            var messages = BuildMessageModule(session);

            var offline = new OfflineSyncCoordinator(
                session.Connection,
                session.Events,
                _authState,
                _log,
                detail => RuntimeDiagnosticsService.Instance.Write(
                    "connection",
                    "offline-buffer-safety",
                    detail));
            offline.Attach();

            session.Connection.NodeReceived += OnNodeReceived;

            // Off the receive path on purpose: this handler is awaited while the login stanza is
            // being processed, and the post-login work waits on replies that have to arrive
            // through that same path.
            session.Opened += () =>
            {
                var work = Task.Run(() => OnOpenedAsync(session));
                GC.KeepAlive(work);
                return Done;
            };

            lock (_gate)
            {
                _session = session;
                _transport = transport;
                _messages = messages;
                _offline = offline;
                _awaitingInitialSync = expectOfflineBacklog;
            }

            // A first pairing has no backlog to buffer, and holding the pairing traffic back
            // would only delay the QR feedback.
            if (expectOfflineBacklog)
            {
                offline.BeginBuffering();
            }

            _activeTransportName = "unison-socket/" + (innerTransport.Name ?? "unknown");
            RuntimeDiagnosticsService.Instance.Write(
                "transport",
                "socket-bridge-transport",
                "name=" + (innerTransport.Name ?? "<none>") +
                "; transportName=" + _activeTransportName);

            return session;
        }

        /// <summary>
        /// Unlinks this device from the account, then tears the session down. The notice has to
        /// travel while the socket is still up, so it goes out before <see cref="Disconnect"/>
        /// rather than as part of it.
        /// </summary>
        public async Task LogoutAsync(string reason = null)
        {
            var session = Current;
            if (session != null)
            {
                try
                {
                    await session.LogoutAsync(reason).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Diag.W("[Bridge] Logout notice failed: " + ex.GetBaseException().Message);
                }
            }

            Disconnect();
        }

        public void Disconnect()
        {
            WhatsAppSession session;
            MessageModule messages;
            GroupsModule groups;
            IDisposable dirtyRoute;
            OfflineSyncCoordinator offline;
            WaTransportAdapter transport;

            lock (_gate)
            {
                session = _session;
                messages = _messages;
                groups = _groups;
                dirtyRoute = _dirtyRoute;
                offline = _offline;
                transport = _transport;

                _session = null;
                _messages = null;
                _media = null;
                _appState = null;
                _groups = null;
                _dirtyRoute = null;
                _offline = null;
                _handshakeComplete = false;
            }

            if (session != null)
            {
                session.Connection.NodeReceived -= OnNodeReceived;

                CloseWithoutDeadlocking(session);
            }

            // Before anything else that touches the bus: this releases the buffer the backlog was
            // being collected into. Left held, everything in it would sit there unseen until the
            // buffer's own timeout let it go.
            if (offline != null)
            {
                offline.Dispose();
            }

            if (dirtyRoute != null)
            {
                dirtyRoute.Dispose();
            }

            if (groups != null)
            {
                groups.Dispose();
            }

            if (messages != null)
            {
                messages.Dispose();
            }

            // The subscription is not touched here on purpose: it belongs to the bridge's bus,
            // which outlives any one connection.
            if (session != null)
            {
                session.Dispose();
            }

            if (transport != null)
            {
                transport.Dispose();
            }
        }

        /// <summary>
        /// Shuts the session down and waits, but never on the caller's thread and never forever.
        /// </summary>
        /// <remarks>
        /// Callers of <see cref="Disconnect"/> want the socket gone before they continue, and the
        /// signature gives them no way to await it. Waiting directly is what froze the app: the
        /// disconnect starts on the UI thread, the close needs the UI thread to finish - to
        /// resume a WinRT call, or to drain an event handler - and neither side moves again.
        /// Pushing the close onto the pool removes the dependency, and the timeout means even an
        /// unrelated stall costs a delay rather than the whole app.
        /// </remarks>
        private static void CloseWithoutDeadlocking(WhatsAppSession session)
        {
            try
            {
                if (!Task.Run(() => session.CloseAsync()).Wait(CloseTimeout))
                {
                    Diag.W("[Bridge] Close did not finish in time; abandoning the session");
                }
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] Close failed: " + ex.GetBaseException().Message);
            }
        }

        /// <summary>
        /// Round-trips a ping. A socket can look connected long after the other end stopped
        /// listening, and only a reply proves otherwise.
        /// </summary>
        public async Task<bool> ProbeConnectionAsync(int timeoutMs = 12000)
        {
            var session = Current;
            if (session == null || !session.Connection.IsConnected)
            {
                return false;
            }

            var ping = new BinaryNode(
                "iq",
                new Dictionary<string, string>
                {
                    { "id", session.Connection.GenerateMessageTag() },
                    { "to", JidUtils.ServerWhatsApp },
                    { "type", "get" },
                    { "xmlns", "w:p" }
                },
                new List<BinaryNode> { new BinaryNode("ping") });

            try
            {
                var response = await session.Connection
                    .QueryAsync(ping, TimeSpan.FromMilliseconds(timeoutMs))
                    .ConfigureAwait(false);

                if (response != null)
                {
                    _lastInboundFrameUtc = DateTime.UtcNow;
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] Ping failed: " + ex.GetBaseException().Message);
                return false;
            }
        }

        public async Task<bool> TransferSocketToBrokerAsync(string reason)
        {
            var session = Current;
            if (session == null || !_handshakeComplete)
            {
                return false;
            }

            bool transferred = await session.Connection.TransferToBrokerAsync(
                reason,
                (noise, socketId) => SaveBrokerCheckpointAsync(noise, socketId, reason)).ConfigureAwait(false);
            RuntimeDiagnosticsService.Instance.Write(
                "socket-broker",
                transferred ? "socket-client-transferred" : "socket-client-transfer-declined",
                "transport=" + TransportName + "; reason=" + reason);
            return transferred;
        }

        public async Task<bool> ReclaimSocketFromBrokerAsync()
        {
            var session = Current;
            if (session == null || !session.Connection.IsOwnedByBroker)
            {
                return false;
            }

            bool reclaimed = await session.Connection.ReclaimFromBrokerAsync().ConfigureAwait(false);
            if (reclaimed)
            {
                await NoiseSessionStore.ClearAsync().ConfigureAwait(false);
                RuntimeDiagnosticsService.Instance.Write(
                    "socket-broker",
                    "socket-client-reclaimed",
                    "transport=" + TransportName);
            }

            return reclaimed;
        }

        /// <summary>
        /// What the broker needs to read the socket while it holds it. Only the Noise state is
        /// required; the Signal snapshot lets toasts show message text, so its failure is
        /// recorded and the handoff goes ahead without it.
        /// </summary>
        private async Task SaveBrokerCheckpointAsync(NoiseSessionState noise, string socketId, string reason)
        {
            try
            {
                var senderKeys = await _keyStore.GetAllSenderKeysAsync().ConfigureAwait(false);
                await BackgroundSignalSnapshotStore.SaveAsync(_authState, senderKeys).ConfigureAwait(false);
                RuntimeDiagnosticsService.Instance.Write(
                    "socket-broker",
                    "signal-preview-snapshot-persisted",
                    "sessions=" + _authState.Sessions.Count +
                    "; prekeys=" + _authState.PreKeys.Count +
                    "; senderKeys=" + senderKeys.Count);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "socket-broker",
                    "signal-preview-snapshot-failed",
                    ex);
            }

            await NoiseSessionStore.SaveAsync(noise, socketId).ConfigureAwait(false);
            RuntimeDiagnosticsService.Instance.Write(
                "socket-broker",
                "noise-state-persisted",
                "transport=" + TransportName + "; reason=" + reason + "; phase=pre-transfer; id=" + socketId);
        }

        // -- Operations ------------------------------------------------------

        public string GenerateMessageId()
        {
            return MessageContent.GenerateMessageId(_authState.Me != null ? _authState.Me.Id : null);
        }

        public async Task<BinaryNode> QueryGroupMetadataAsync(
            string groupJid,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var response = await QueryAsync(
                new BinaryNode(
                    "iq",
                    new Dictionary<string, string>
                    {
                        { "id", NextTag() },
                        { "type", "get" },
                        { "xmlns", "w:g2" },
                        { "to", groupJid }
                    },
                    new List<BinaryNode>
                    {
                        new BinaryNode("query", new Dictionary<string, string> { { "request", "interactive" } })
                    }),
                timeout: null,
                cancellationToken).ConfigureAwait(false);

            await HarvestGroupMappingsAsync(response, "group-metadata").ConfigureAwait(false);
            return response;
        }

        public async Task<BinaryNode> QueryParticipatingGroupsAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var response = await QueryAsync(
                new BinaryNode(
                    "iq",
                    new Dictionary<string, string>
                    {
                        { "id", NextTag() },
                        { "to", "@g.us" },
                        { "xmlns", "w:g2" },
                        { "type", "get" }
                    },
                    new List<BinaryNode>
                    {
                        new BinaryNode("participating", null, new List<BinaryNode>
                        {
                            new BinaryNode("participants", null),
                            new BinaryNode("description", null)
                        })
                    }),
                timeout: null,
                cancellationToken).ConfigureAwait(false);

            await HarvestGroupMappingsAsync(response, "participating-groups").ConfigureAwait(false);
            return response;
        }

        public Task LeaveGroupAsync(string groupJid)
        {
            GroupsModule groups;
            lock (_gate)
            {
                groups = _groups;
            }

            if (groups == null)
            {
                throw new InvalidOperationException("Not connected: leave group was not sent.");
            }

            return groups.Settings.LeaveAsync(groupJid);
        }

        public async Task<IReadOnlyList<CommunityLinkedGroupSnapshot>> FetchCommunityLinkedGroupsAsync(
            string communityOrGroupJid,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            GroupsModule groups;
            lock (_gate)
            {
                groups = _groups;
            }

            if (groups == null)
            {
                throw new InvalidOperationException("Not connected: linked groups were not fetched.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            CommunityLinkedGroupsResult result = await groups.LinkedGroups
                .ExecuteAsync(communityOrGroupJid)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var list = new List<CommunityLinkedGroupSnapshot>();
            if (result?.LinkedGroups == null)
            {
                return list;
            }

            for (int i = 0; i < result.LinkedGroups.Count; i++)
            {
                CommunityLinkedGroupInfo info = result.LinkedGroups[i];
                if (info == null || string.IsNullOrWhiteSpace(info.Jid))
                {
                    continue;
                }

                list.Add(new CommunityLinkedGroupSnapshot
                {
                    Jid = info.Jid,
                    Subject = info.Subject,
                    CreationUnixSeconds = info.CreationUnixSeconds,
                    Owner = info.Owner,
                    Size = info.Size
                });
            }

            return list;
        }

        public async Task<bool> JoinGroupAsync(
            string groupJid,
            string inviteCode = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            GroupsModule groups;
            lock (_gate)
            {
                groups = _groups;
            }

            if (groups == null)
            {
                throw new InvalidOperationException("Not connected: join group was not sent.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(inviteCode))
            {
                JoinGroupResult accepted = await groups.Join
                    .AcceptInviteAsync(inviteCode)
                    .ConfigureAwait(false);
                return accepted != null && accepted.Succeeded;
            }

            string selfJid = _authState != null && _authState.Me != null
                ? _authState.Me.Id
                : null;

            JoinGroupResult joined = await groups.Join
                .JoinByJidAsync(groupJid, selfJid)
                .ConfigureAwait(false);
            return joined != null && joined.Succeeded;
        }

        public Task<string> CreateGroupAsync(string subject, IReadOnlyList<string> participantJids)
        {
            GroupsModule groups = RequireGroups("group create");
            return TraceCreateAsync(
                "group",
                "participants=" + (participantJids != null ? participantJids.Count : 0),
                () => groups.Create.ExecuteAsync(subject, participantJids));
        }

        public Task<string> CreateCommunityAsync(string subject, string description)
        {
            GroupsModule groups = RequireGroups("community create");
            return TraceCreateAsync(
                "community",
                "descriptionLen=" + (description != null ? description.Length : 0),
                () => groups.CreateCommunity.ExecuteAsync(subject, description));
        }

        /// <summary>The VM only shows a generic failure; the server's answer lands in Runtime Health.</summary>
        private static async Task<string> TraceCreateAsync(
            string kind,
            string detail,
            Func<Task<GroupMetadata>> create)
        {
            RuntimeDiagnosticsService.Instance.Write("groups", kind + "-create-begin", detail);
            try
            {
                GroupMetadata created = await create().ConfigureAwait(false);
                RuntimeDiagnosticsService.Instance.Write(
                    "groups",
                    kind + "-create-ok",
                    "jid=" + (created != null ? created.Id : "(none)") +
                    "; isCommunity=" + (created != null && created.IsCommunity));
                return created != null ? created.Id : null;
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "groups",
                    kind + "-create-failed",
                    ex.GetType().Name + ": " + ex.Message);
                throw;
            }
        }

        public Task UpdateGroupEphemeralAsync(string groupJid, int seconds)
        {
            GroupsModule groups = RequireGroups("group ephemeral");
            return groups.Settings.UpdateEphemeralAsync(groupJid, seconds);
        }

        public Task UpdateGroupLockedAsync(string groupJid, bool adminsOnly)
        {
            GroupsModule groups = RequireGroups("group locked");
            return groups.Settings.UpdateLockedAsync(groupJid, adminsOnly);
        }

        public Task UpdateGroupAnnouncementAsync(string groupJid, bool adminsOnly)
        {
            GroupsModule groups = RequireGroups("group announcement");
            return groups.Settings.UpdateAnnouncementAsync(groupJid, adminsOnly);
        }

        public Task UpdateGroupMemberAddModeAsync(string groupJid, bool adminsOnly)
        {
            GroupsModule groups = RequireGroups("group member-add");
            return groups.Settings.UpdateMemberAddModeAsync(groupJid, adminsOnly);
        }

        public Task UpdateGroupJoinApprovalAsync(string groupJid, bool required)
        {
            GroupsModule groups = RequireGroups("group join-approval");
            return groups.Settings.UpdateJoinApprovalAsync(groupJid, required);
        }

        public async Task UpdateGroupPictureAsync(string groupJid, byte[] jpeg)
        {
            RuntimeDiagnosticsService.Instance.Write(
                "groups",
                "picture-set-begin",
                "jid=" + (groupJid ?? "(none)") +
                "; bytes=" + (jpeg != null ? jpeg.Length : 0));
            try
            {
                var session = Require();
                await new Unison.Socket.UseCases.Profile.UpdateProfileUseCase(session.Connection)
                    .UpdatePictureAsync(groupJid, jpeg)
                    .ConfigureAwait(false);
                RuntimeDiagnosticsService.Instance.Write(
                    "groups",
                    "picture-set-ok",
                    "jid=" + (groupJid ?? "(none)"));
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "groups",
                    "picture-set-failed",
                    ex.GetType().Name + ": " + ex.Message);
                throw;
            }
        }

        private GroupsModule RequireGroups(string operation)
        {
            GroupsModule groups;
            lock (_gate)
            {
                groups = _groups;
            }

            if (groups == null)
            {
                throw new InvalidOperationException("Not connected: " + operation + " was not sent.");
            }

            return groups;
        }

        public Task UpdateBlockStatusAsync(string jid, bool block)
        {
            var session = Require();
            return new BlocklistUseCase(session.Connection).UpdateAsync(jid, block);
        }

        /// <summary>
        /// Reads the LID/phone pairs out of the participant lists the reply already carries.
        /// </summary>
        /// <remarks>
        /// One listing names everyone the account shares a group with, in both address spaces,
        /// which makes it the cheapest bulk source of mappings there is - and the host needs them
        /// as much as the crypto does, because a contact whose two addresses are not linked shows
        /// up as a bare number. The reply is being parsed for subjects anyway; this costs a walk.
        /// </remarks>
        private async Task HarvestGroupMappingsAsync(BinaryNode response, string source)
        {
            if (response == null)
            {
                return;
            }

            var mappings = new List<LidMapping>();
            foreach (var groupNode in response.FindAllDescendants("group"))
            {
                var metadata = GroupMetadataParser.Parse(groupNode);
                if (metadata == null)
                {
                    continue;
                }

                foreach (var mapping in GroupMetadataParser.ExtractLidMappings(metadata))
                {
                    mappings.Add(mapping);
                }
            }

            if (mappings.Count == 0)
            {
                return;
            }

            // Whole rosters: bulk discovery stays in storage until an async read asks for it.
            Store(mappings, source, true, cacheInMemory: false);
            await ForwardMappingsAsync(mappings, source).ConfigureAwait(false);
        }

        public async Task<ProfilePictureResult> GetProfilePictureUrlResultAsync(
            string jid,
            string type = "preview",
            bool revalidate = false)
        {
            if (string.IsNullOrEmpty(jid))
            {
                return new ProfilePictureResult { FailureReason = "empty-jid" };
            }

            // Channels need newsletterMetadata (WMex), not w:profile:picture.
            if (JidUtils.IsNewsletter(jid))
            {
                return await GetNewsletterProfilePictureResultAsync(jid).ConfigureAwait(false);
            }

            if (_pictureCache == null)
            {
                return await QueryProfilePictureAsync(jid, type).ConfigureAwait(false);
            }

            return await _pictureCache
                .GetAsync(jid, type, revalidate, () => QueryProfilePictureAsync(jid, type))
                .ConfigureAwait(false);
        }

        private async Task<ProfilePictureResult> QueryProfilePictureAsync(string jid, string type)
        {
            var session = Require();

            try
            {
                var fetch = new Unison.Socket.UseCases.Profile.FetchProfilePictureUrlUseCase(session.Connection);
                var token = await GetValidProfilePictureTokenAsync(jid).ConfigureAwait(false);
                var result = await fetch.ExecuteAsync(jid, type, token).ConfigureAwait(false);

                if (token != null &&
                    string.Equals(result.FailureReason, "401", StringComparison.OrdinalIgnoreCase))
                {
                    await ClearProfilePictureTokenAsync(jid).ConfigureAwait(false);
                    result = await fetch.ExecuteAsync(jid, type).ConfigureAwait(false);
                }

                return new ProfilePictureResult
                {
                    Url = result.Url,
                    Id = result.Id,
                    TargetJid = jid,
                    TokenLookupJid = jid,
                    IsNotFound = result.IsNotFound,
                    FailureReason = result.IsNotFound ? "not-found" : result.FailureReason
                };
            }
            catch (TimeoutException)
            {
                return new ProfilePictureResult
                {
                    TargetJid = jid,
                    IsTimeout = true,
                    FailureReason = "timeout"
                };
            }
            catch (Exception ex)
            {
                return new ProfilePictureResult
                {
                    TargetJid = jid,
                    FailureReason = ex.GetBaseException().Message
                };
            }
        }

        public async Task<Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult> GetNewsletterMetadataAsync(
            string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return new Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult
                {
                    IsNotFound = true,
                    FailureReason = "empty-jid"
                };
            }

            var session = Require();
            try
            {
                var fetch = new Unison.Socket.UseCases.Newsletter.FetchNewsletterMetadataUseCase(
                    session.Connection);
                return await fetch.ExecuteAsync(jid, "jid").ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult
                {
                    FailureReason = "timeout"
                };
            }
            catch (Exception ex)
            {
                return new Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult
                {
                    FailureReason = ex.GetBaseException().Message
                };
            }
        }

        public async Task<Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult> CreateNewsletterAsync(
            string name,
            string description)
        {
            var session = Require();
            RuntimeDiagnosticsService.Instance.Write(
                "channels",
                "channel-create-begin",
                "descriptionLen=" + (description != null ? description.Length : 0));
            Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult created =
                await new Unison.Socket.UseCases.Newsletter.CreateNewsletterUseCase(session.Connection)
                    .ExecuteAsync(name, description)
                    .ConfigureAwait(false);
            if (string.IsNullOrEmpty(created.Id))
            {
                // The VM only shows a generic failure; the server's answer lands in Runtime Health.
                RuntimeDiagnosticsService.Instance.Write(
                    "channels",
                    "channel-create-failed",
                    created.FailureReason ?? "(none)");
                throw new InvalidOperationException(created.FailureReason ?? "no-channel");
            }

            RuntimeDiagnosticsService.Instance.Write(
                "channels",
                "channel-create-ok",
                "jid=" + created.Id + "; role=" + (created.ViewerRole ?? "(none)"));
            return created;
        }

        public Task UpdateNewsletterPictureAsync(string newsletterJid, byte[] jpeg)
        {
            var session = Require();
            return new Unison.Socket.UseCases.Newsletter.UpdateNewsletterPictureUseCase(session.Connection)
                .ExecuteAsync(newsletterJid, jpeg);
        }

        private async Task<ProfilePictureResult> GetNewsletterProfilePictureResultAsync(string jid)
        {
            Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult meta =
                await GetNewsletterMetadataAsync(jid).ConfigureAwait(false);
            if (meta == null)
            {
                return new ProfilePictureResult
                {
                    TargetJid = jid,
                    IsNotFound = true,
                    FailureReason = "newsletter-null"
                };
            }

            string url = meta.ResolvedPictureUrl;
            if (!string.IsNullOrWhiteSpace(url))
            {
                return new ProfilePictureResult
                {
                    Url = url,
                    Id = meta.PictureId,
                    TargetJid = jid,
                    TokenLookupJid = jid
                };
            }

            return new ProfilePictureResult
            {
                TargetJid = jid,
                IsNotFound = meta.IsNotFound || string.IsNullOrEmpty(meta.FailureReason),
                FailureReason = meta.FailureReason ?? "not-found"
            };
        }

        private async Task<TcTokenData> GetValidProfilePictureTokenAsync(string jid)
        {
            var normalized = JidUtils.NormalizedUser(jid);
            if (!JidUtils.IsAnyPn(normalized) && !JidUtils.IsAnyLid(normalized))
            {
                return null;
            }

            var token = await _keyStore.GetTcTokenAsync(normalized).ConfigureAwait(false);
            if (token == null || token.Token == null || token.Token.Length == 0)
            {
                return null;
            }

            if (!IsTrustedContactTokenExpired(token.Timestamp))
            {
                return token;
            }

            await _keyStore.SetTcTokenAsync(normalized, new TcTokenData
            {
                SenderTimestamp = token.SenderTimestamp
            }).ConfigureAwait(false);
            Diag.W("[Bridge] Cleared expired trusted-contact token for " + normalized);
            return null;
        }

        /// <summary>
        /// meowcaller placeCall privacy child — echo the contact's tc/privacy token when stored.
        /// </summary>
        private async Task<byte[]> ResolveCallPrivacyTokenAsync(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid) || _keyStore == null)
            {
                return null;
            }

            TcTokenData token = await GetValidProfilePictureTokenAsync(jid).ConfigureAwait(false);
            return token != null && token.Token != null && token.Token.Length > 0
                ? token.Token
                : null;
        }

        /// <summary>
        /// Call path: if the store has no usable peer token, issue one via privacy IQ
        /// (Baileys issuePrivacyTokens) and persist the result before the offer goes out.
        /// </summary>
        private async Task<byte[]> EnsureCallPrivacyTokenAsync(string jid)
        {
            byte[] existing = await ResolveCallPrivacyTokenAsync(jid).ConfigureAwait(false);
            if (existing != null && existing.Length > 0)
            {
                return existing;
            }

            string normalized = JidUtils.NormalizedUser(jid);
            if (string.IsNullOrEmpty(normalized))
            {
                return null;
            }

            try
            {
                await IssueTrustedContactTokenForPeerAsync(normalized, "call-offer").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] privacy token issue before call failed for " + normalized + ": " +
                    ex.GetBaseException().Message);
            }

            return await ResolveCallPrivacyTokenAsync(normalized).ConfigureAwait(false);
        }

        private static bool ShouldSendNewTrustedContactToken(long? senderTimestamp)
        {
            if (!senderTimestamp.HasValue || senderTimestamp.Value <= 0)
            {
                return true;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return (now / TrustedContactTokenBucketDurationSeconds) >
                (senderTimestamp.Value / TrustedContactTokenBucketDurationSeconds);
        }

        /// <summary>
        /// Baileys fire-and-forget issuePrivacyTokens after a 1:1 send (bucket-gated).
        /// </summary>
        private async Task MaybeIssueTrustedContactTokenAfterSendAsync(
            string destinationJid,
            global::Proto.Message message)
        {
            if (message?.ProtocolMessage != null)
            {
                return;
            }

            string normalized = JidUtils.NormalizedUser(destinationJid);
            if (string.IsNullOrEmpty(normalized) ||
                (!JidUtils.IsAnyPn(normalized) && !JidUtils.IsAnyLid(normalized)))
            {
                return;
            }

            TcTokenData existing = await _keyStore.GetTcTokenAsync(normalized).ConfigureAwait(false);
            if (!ShouldSendNewTrustedContactToken(existing?.SenderTimestamp))
            {
                return;
            }

            lock (_tcTokenIssuanceLock)
            {
                if (!_tcTokenIssuanceInFlight.Add(normalized))
                {
                    return;
                }
            }

            try
            {
                await IssueTrustedContactTokenForPeerAsync(normalized, "after-send").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] privacy token issue after send failed for " + normalized + ": " +
                    ex.GetBaseException().Message);
            }
            finally
            {
                lock (_tcTokenIssuanceLock)
                {
                    _tcTokenIssuanceInFlight.Remove(normalized);
                }
            }
        }

        private async Task IssueTrustedContactTokenForPeerAsync(string peerJid, string reason)
        {
            WhatsAppSession session = Current;
            if (session == null || !session.Connection.IsConnected)
            {
                return;
            }

            string issueJid = peerJid;
            if (JidUtils.IsAnyPn(peerJid) && _lidMappings != null)
            {
                string lid = await _lidMappings.GetLidForPnAsync(peerJid).ConfigureAwait(false);
                string lidAccount = JidUtils.NormalizedUser(lid);
                if (!string.IsNullOrEmpty(lidAccount) && JidUtils.IsAnyLid(lidAccount))
                {
                    issueJid = lidAccount;
                }
            }

            long issuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var useCase = new IssueTrustedContactTokenUseCase(session.Connection);
            BinaryNode result = await useCase.ExecuteAsync(new[] { issueJid }, issuedAt).ConfigureAwait(false);

            IReadOnlyList<ChatUpdate> updates =
                IssueTrustedContactTokenUseCase.ParseResult(result, issueJid);
            int stored = 0;
            for (int i = 0; i < updates.Count; i++)
            {
                ChatUpdate update = updates[i];
                if (update == null || update.TcToken == null || update.TcToken.Length == 0)
                {
                    continue;
                }

                await StoreTcTokenAsync(
                    update.Id,
                    update.TcToken,
                    update.TcTokenTimestamp,
                    issuedAt,
                    "privacy token issuance (" + reason + ")").ConfigureAwait(false);
                stored++;

                // Mirror under the PN when we issued against a LID.
                if (JidUtils.IsAnyLid(issueJid) &&
                    JidUtils.IsAnyPn(peerJid) &&
                    !string.Equals(peerJid, issueJid, StringComparison.OrdinalIgnoreCase))
                {
                    await StoreTcTokenAsync(
                        peerJid,
                        update.TcToken,
                        update.TcTokenTimestamp,
                        issuedAt,
                        "privacy token issuance alias (" + reason + ")").ConfigureAwait(false);
                }
            }

            // Always bump senderTimestamp so bucket dedupe works even when the IQ
            // result carried no token bytes (peer will get a notification instead).
            TcTokenData current = await _keyStore.GetTcTokenAsync(issueJid).ConfigureAwait(false)
                ?? new TcTokenData();
            current.SenderTimestamp = issuedAt;
            await _keyStore.SetTcTokenAsync(issueJid, current).ConfigureAwait(false);
            if (JidUtils.IsAnyLid(issueJid) &&
                JidUtils.IsAnyPn(peerJid) &&
                !string.Equals(peerJid, issueJid, StringComparison.OrdinalIgnoreCase))
            {
                TcTokenData pnEntry = await _keyStore.GetTcTokenAsync(peerJid).ConfigureAwait(false)
                    ?? new TcTokenData();
                pnEntry.SenderTimestamp = issuedAt;
                await _keyStore.SetTcTokenAsync(peerJid, pnEntry).ConfigureAwait(false);
            }

            Diag.W(
                "[Bridge] Issued trusted-contact tctoken for " + issueJid +
                " reason=" + reason +
                " stored=" + stored +
                " t=" + issuedAt);
        }

        private async Task ClearProfilePictureTokenAsync(string jid)
        {
            var normalized = JidUtils.NormalizedUser(jid);
            if (!JidUtils.IsAnyPn(normalized) && !JidUtils.IsAnyLid(normalized))
            {
                return;
            }

            var token = await _keyStore.GetTcTokenAsync(normalized).ConfigureAwait(false);
            if (token == null || token.Token == null || token.Token.Length == 0)
            {
                return;
            }

            await _keyStore.SetTcTokenAsync(normalized, new TcTokenData
            {
                SenderTimestamp = token.SenderTimestamp
            }).ConfigureAwait(false);
            Diag.W("[Bridge] Cleared rejected trusted-contact token for " + normalized);
        }

        private static bool IsTrustedContactTokenExpired(long? timestamp)
        {
            if (!timestamp.HasValue || timestamp.Value <= 0)
            {
                return true;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long currentBucket = now / TrustedContactTokenBucketDurationSeconds;
            long cutoffBucket = currentBucket - (TrustedContactTokenBucketCount - 1);
            return timestamp.Value < cutoffBucket * TrustedContactTokenBucketDurationSeconds;
        }

        /// <summary>
        /// The expected ciphertext hash is not passed on: the downloader checks the MAC that
        /// travels with the blob, which is the stronger of the two and fails the same way.
        /// </summary>
        public Task<byte[]> DownloadAndDecryptMediaAsync(
            string url,
            string directPath,
            byte[] mediaKey,
            string mediaType,
            byte[] expectedFileEncSha256 = null)
        {
            // Deliberately not the module's downloader: fetching a blob is plain HTTP against a
            // CDN and works while the socket is down, which is when a user scrolling back through
            // old media most often asks for one.
            return _downloader.DownloadAsync(new EncryptedMediaRequest
            {
                Url = url,
                DirectPath = directPath,
                MediaKey = mediaKey,
                MediaType = mediaType
            });
        }

        /// <summary>
        /// Live <see cref="MediaModule"/> for on-demand download + phone media-retry.
        /// Null when the session is not open.
        /// </summary>
        internal MediaModule TryGetMediaModule()
        {
            lock (_gate)
            {
                return _media;
            }
        }

        /// <summary>
        /// rc14 presenceSubscribe: user JIDs carry their trusted-contact token, without which a
        /// contact who limits last seen to people they talk to never answers.
        /// </summary>
        public async Task PresenceSubscribeAsync(string toJid)
        {
            var session = Require();
            var token = await GetPresenceTokenAsync(toJid).ConfigureAwait(false);
            await CreatePresence(session)
                .SubscribeAsync(toJid, token != null ? token.Token : null)
                .ConfigureAwait(false);
        }

        public Task SendAvailabilityAsync(bool available)
        {
            return CreatePresence(Require()).ExecuteAsync(
                available ? PresenceState.Available : PresenceState.Unavailable);
        }

        private SendPresenceUseCase CreatePresence(WhatsAppSession session)
        {
            return new SendPresenceUseCase(
                session.Connection,
                () => _authState.Me != null ? _authState.Me.Id : null,
                () => _authState.Me != null ? _authState.Me.Lid : null,
                () => _authState.Me != null ? _authState.Me.Name : null);
        }

        /// <summary>Tokens are filed under whichever address the chat used, so try the LID too.</summary>
        private async Task<TcTokenData> GetPresenceTokenAsync(string jid)
        {
            var token = await GetValidProfilePictureTokenAsync(jid).ConfigureAwait(false);
            if (token != null)
            {
                return token;
            }

            var normalized = JidUtils.NormalizedUser(jid);
            if (!JidUtils.IsAnyPn(normalized))
            {
                return null;
            }

            var lid = await _lidMappings.GetLidForPnAsync(normalized).ConfigureAwait(false);
            return string.IsNullOrEmpty(lid)
                ? null
                : await GetValidProfilePictureTokenAsync(lid).ConfigureAwait(false);
        }

        /// <summary>
        /// Pins or unpins a conversation for the whole account. It is an app state change rather
        /// than a message, which is what makes the phone and every other linked device agree.
        /// </summary>
        public Task SetChatPinnedAsync(string jid, bool pinned)
        {
            return RequireAppState().Patch.ExecuteAsync(AppStatePatchFactory.Pin(jid, pinned));
        }

        /// <summary>
        /// Replaces the account Favourites list. Pass the complete desired JID set.
        /// </summary>
        public Task SetFavoritesListAsync(IEnumerable<string> jids, bool add)
        {
            return RequireAppState().Patch.ExecuteAsync(AppStatePatchFactory.Favorites(jids, add));
        }

        /// <summary>
        /// Re-emits pin/mute/archive mutations even when LT-hash says we are current.
        /// </summary>
        public async Task ResyncAppStateReportingAllAsync()
        {
            AppStateModule appState;
            lock (_gate)
            {
                appState = _appState;
            }

            if (appState == null)
            {
                return;
            }

            await appState.SyncAllAsync(reportAllMutations: true).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes a conversation for the whole account.
        /// </summary>
        /// <remarks>
        /// The range names the tail the deletion covers; the phone reads it to decide what
        /// "delete this chat" applies to. RC14's chatModify({ delete }) requires lastMessages for
        /// the same reason, so a caller with no tail to offer is better off not sending at all.
        ///
        /// The account never reports this back as a state: a deleted chat simply stops appearing.
        /// The local tombstone is what keeps it from returning on the next history sync.
        /// </remarks>
        public Task DeleteChatAsync(string jid, IEnumerable<RangeMessage> lastMessages)
        {
            return RequireAppState().Patch.ExecuteAsync(AppStatePatchFactory.DeleteChat(jid, lastMessages));
        }

        /// <summary>
        /// Deletes one message for this account only. Other parties keep their copy.
        /// </summary>
        public Task DeleteMessageForMeAsync(
            string jid,
            string messageId,
            bool fromMe,
            long messageTimestampUnixSeconds,
            bool deleteMedia = false)
        {
            return RequireAppState().Patch.ExecuteAsync(
                AppStatePatchFactory.DeleteMessageForMe(
                    jid,
                    messageId,
                    fromMe,
                    messageTimestampUnixSeconds,
                    deleteMedia));
        }

        /// <summary>
        /// The id we encode app-state writes with. RC14 reads this off creds.myAppStateKeyId;
        /// without it a pin patch cannot be built and the UI change is reverted.
        /// </summary>
        private string CurrentAppStateKeyId()
        {
            return !string.IsNullOrEmpty(_authState.MyAppStateKeyId)
                ? _authState.MyAppStateKeyId
                : _appStateKeyId;
        }

        private void RememberAppStateKeyId(string keyId)
        {
            if (string.IsNullOrEmpty(keyId))
            {
                return;
            }

            _appStateKeyId = keyId;
            if (string.Equals(_authState.MyAppStateKeyId, keyId, StringComparison.Ordinal))
            {
                return;
            }

            _authState.MyAppStateKeyId = keyId;
            RaiseAuthStateUpdate();
        }

        /// <summary>
        /// Puts the encoding key back after a restart. The phone only shares keys on pairing
        /// and rotation, so a companion that forgot the id can still decrypt incoming patches
        /// (they name the key) but cannot write mute/pin/archive until this is restored.
        /// </summary>
        private async Task EnsureAppStateKeyIdAsync()
        {
            if (!string.IsNullOrEmpty(CurrentAppStateKeyId()))
            {
                RememberAppStateKeyId(CurrentAppStateKeyId());
                return;
            }

            try
            {
                await _keyStore.WarmSecondaryCachesAsync().ConfigureAwait(false);
                var keys = await _keyStore.GetAllAppStateSyncKeysAsync().ConfigureAwait(false);
                string newestId = null;
                long newestTimestamp = long.MinValue;

                if (keys != null)
                {
                    foreach (var pair in keys)
                    {
                        if (string.IsNullOrEmpty(pair.Key) || pair.Value == null)
                        {
                            continue;
                        }

                        long timestamp = pair.Value.HasTimestamp ? pair.Value.Timestamp : 0;
                        if (newestId == null || timestamp >= newestTimestamp)
                        {
                            newestId = pair.Key;
                            newestTimestamp = timestamp;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(newestId))
                {
                    Diag.W("[Bridge] Restored app-state key id from the key store");
                    RememberAppStateKeyId(newestId);
                }
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] Could not restore the app-state key id: " + ex.GetBaseException().Message);
            }
        }

        /// <summary>
        /// Clears the conversation's unread state across the account.
        /// </summary>
        /// <remarks>
        /// This is the half that moves the badge; <see cref="MarkMessagesReadAsync"/> is the half
        /// that tells the sender. They are separate on the wire and doing only one is a common way
        /// to end up with a chat that reads as unread on the phone or a contact who never sees
        /// blue ticks, so callers normally want both.
        ///
        /// The range names the messages the mark covers, and the phone uses it to work out what
        /// "read up to here" means.
        /// </remarks>
        public Task MarkChatReadAsync(string jid, IEnumerable<RangeMessage> lastMessages)
        {
            return RequireAppState().Patch.ExecuteAsync(AppStatePatchFactory.MarkRead(jid, true, lastMessages));
        }

        /// <summary>
        /// Reports messages as read to whoever sent them, honouring the account's read-receipt
        /// privacy setting.
        /// </summary>
        public Task MarkMessagesReadAsync(IEnumerable<ReceiptTarget> targets)
        {
            return RequireMessages().Receipts.MarkReadAsync(targets);
        }

        public Task<string> SendTextMessageAsync(
            string jid,
            string text,
            string explicitMessageId = null,
            System.Collections.Generic.IList<string> mentions = null,
            bool mentionAll = false,
            OutgoingQuote quote = null,
            bool markAsForwarded = false,
            uint forwardingScore = 0)
        {
            var content = new TextContent(text)
            {
                MentionAll = mentionAll,
                MarkAsForwarded = markAsForwarded,
                ForwardingScore = forwardingScore
            };
            if (mentions != null)
            {
                for (int i = 0; i < mentions.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(mentions[i]))
                    {
                        content.Mentions.Add(mentions[i]);
                    }
                }
            }

            if (quote != null && !string.IsNullOrWhiteSpace(quote.MessageId))
            {
                content.Quoted = new Unison.Socket.Messages.Content.QuotedMessage
                {
                    Key = new Unison.Socket.Messages.MessageEnvelopeKey
                    {
                        Id = quote.MessageId,
                        RemoteJid = quote.ChatJid,
                        FromMe = quote.FromMe,
                        Participant = quote.ParticipantJid
                    },
                    Participant = quote.ParticipantJid,
                    Message = QuotedMessageStub.Create(quote)
                };
            }

            return SendAsync(jid, content, explicitMessageId);
        }

        public async Task<string> SendTextStatusAsync(
            string text,
            uint backgroundArgb,
            uint textArgb,
            int font,
            IList<string> statusJidList)
        {
            if (statusJidList == null || statusJidList.Count == 0)
            {
                throw new ArgumentException("A Status needs at least one recipient", nameof(statusJidList));
            }

            var content = new StatusTextContent(text)
            {
                BackgroundArgb = backgroundArgb,
                TextArgb = textArgb,
                Font = font
            };

            return await SendStatusAndAwaitAckAsync(content, statusJidList).ConfigureAwait(false);
        }

        public async Task<string> SendImageStatusAsync(
            byte[] imageBytes,
            string caption,
            IList<string> statusJidList)
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                throw new ArgumentException("An image Status needs image bytes", nameof(imageBytes));
            }

            if (statusJidList == null || statusJidList.Count == 0)
            {
                throw new ArgumentException("A Status needs at least one recipient", nameof(statusJidList));
            }

            var content = new MediaContent(imageBytes, Unison.Socket.Media.MediaType.Image)
            {
                Mimetype = "image/jpeg",
                Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
                Thumbnail = await BuildThumbnailAsync(imageBytes).ConfigureAwait(false)
            };

            return await SendStatusAndAwaitAckAsync(content, statusJidList).ConfigureAwait(false);
        }

        public async Task<string> SendVideoStatusAsync(
            byte[] videoBytes,
            string mimeType,
            int seconds,
            int width,
            int height,
            byte[] thumbnail,
            string caption,
            IList<string> statusJidList)
        {
            if (videoBytes == null || videoBytes.Length == 0)
            {
                throw new ArgumentException("A video Status needs video bytes", nameof(videoBytes));
            }

            if (statusJidList == null || statusJidList.Count == 0)
            {
                throw new ArgumentException("A Status needs at least one recipient", nameof(statusJidList));
            }

            var content = new MediaContent(videoBytes, Unison.Socket.Media.MediaType.Video)
            {
                Mimetype = string.IsNullOrWhiteSpace(mimeType) ? "video/mp4" : mimeType,
                Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
                Seconds = Math.Max(0, seconds),
                Width = Math.Max(0, width),
                Height = Math.Max(0, height),
                Thumbnail = thumbnail != null && thumbnail.Length > 0 ? thumbnail : null
            };

            return await SendStatusAndAwaitAckAsync(content, statusJidList).ConfigureAwait(false);
        }

        /// <summary>
        /// The relay returns once the stanza is written, and a refused Status is refused
        /// afterwards, so the id is minted here and registered before the send.
        /// </summary>
        private async Task<string> SendStatusAndAwaitAckAsync(
            OutgoingContent content,
            IList<string> statusJidList)
        {
            string messageId = GenerateMessageId();
            using (SentAckWait ack = RequireMessages().SentAcks.Expect(messageId))
            {
                string id = await SendAsync(JidUtils.StatusBroadcast, content, messageId, statusJidList)
                    .ConfigureAwait(false);

                string refusal = await ack.WaitAsync(StatusAckTimeout).ConfigureAwait(false);
                if (string.IsNullOrEmpty(refusal))
                {
                    return id;
                }

                string reason = MessageAckHandler.Describe(refusal);
                Debug.WriteLine("[Bridge] Status " + id + " refused: error=" + refusal + " (" + reason + ")");
                RaiseStatus(id, "failed", "ack " + refusal);
                throw new Unison.Core.Contracts.WhatsApp.StatusPublishRefusedException(refusal, reason, id);
            }
        }

        public async Task<string> SendImageMessageAsync(
            string jid,
            byte[] imageBytes,
            string caption = null,
            string explicitMessageId = null)
        {
            var content = new MediaContent(imageBytes, Unison.Socket.Media.MediaType.Image)
            {
                Mimetype = "image/jpeg",
                Caption = caption,
                Thumbnail = await BuildThumbnailAsync(imageBytes).ConfigureAwait(false)
            };

            return await SendAsync(jid, content, explicitMessageId).ConfigureAwait(false);
        }

        public Task<string> SendStickerMessageAsync(
            string jid,
            byte[] webpBytes,
            int width,
            int height,
            bool animated,
            string explicitMessageId = null)
        {
            if (webpBytes == null || webpBytes.Length == 0)
            {
                throw new ArgumentException("Sticker payload is empty", nameof(webpBytes));
            }

            var content = new MediaContent(webpBytes, Unison.Socket.Media.MediaType.Sticker)
            {
                Mimetype = "image/webp",
                Width = width,
                Height = height,
                IsAnimatedSticker = animated
            };

            return SendAsync(jid, content, explicitMessageId);
        }

        public Task<string> SendAudioMessageAsync(
            string jid,
            byte[] audioBytes,
            string mimeType,
            uint durationSeconds,
            bool isVoiceMessage = false,
            string explicitMessageId = null,
            bool viewOnce = false)
        {
            var content = new MediaContent(
                audioBytes,
                isVoiceMessage ? Unison.Socket.Media.MediaType.Ptt : Unison.Socket.Media.MediaType.Audio)
            {
                Mimetype = string.IsNullOrWhiteSpace(mimeType) ? "audio/mp4" : mimeType,
                Seconds = (int)durationSeconds,
                ViewOnce = viewOnce
            };

            return SendAsync(jid, content, explicitMessageId);
        }

        public Task<string> SendDocumentMessageAsync(
            string jid,
            byte[] documentBytes,
            string mimeType,
            string fileName,
            string caption = null,
            string explicitMessageId = null)
        {
            var content = new MediaContent(documentBytes, Unison.Socket.Media.MediaType.Document)
            {
                Mimetype = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType,
                FileName = string.IsNullOrWhiteSpace(fileName) ? "document" : fileName.Trim(),
                Caption = caption
            };

            return SendAsync(jid, content, explicitMessageId);
        }

        public Task<string> SendPinInChatMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            bool pin,
            uint durationSeconds = 604800)
        {
            if (targetKey == null || string.IsNullOrWhiteSpace(targetKey.Id))
            {
                throw new ArgumentException("A valid target message key is required", nameof(targetKey));
            }

            var key = new MessageEnvelopeKey
            {
                Id = targetKey.Id,
                RemoteJid = string.IsNullOrEmpty(targetKey.RemoteJid) ? jid : targetKey.RemoteJid,
                FromMe = targetKey.FromMe,
                Participant = targetKey.Participant
            };

            return SendAsync(jid, new PinContent(key, pin, (int)durationSeconds), null);
        }

        public Task<string> SendDeleteMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey)
        {
            if (targetKey == null || string.IsNullOrWhiteSpace(targetKey.Id))
            {
                throw new ArgumentException("A valid target message key is required", nameof(targetKey));
            }

            var key = new MessageEnvelopeKey
            {
                Id = targetKey.Id,
                RemoteJid = string.IsNullOrEmpty(targetKey.RemoteJid) ? jid : targetKey.RemoteJid,
                FromMe = targetKey.FromMe,
                Participant = targetKey.Participant
            };

            return SendAsync(jid, new DeleteContent(key), null);
        }

        public Task<string> SendEditMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            string newText)
        {
            if (targetKey == null || string.IsNullOrWhiteSpace(targetKey.Id))
            {
                throw new ArgumentException("A valid target message key is required", nameof(targetKey));
            }

            if (string.IsNullOrEmpty(newText))
            {
                throw new ArgumentException("Edited text is required", nameof(newText));
            }

            var key = new MessageEnvelopeKey
            {
                Id = targetKey.Id,
                RemoteJid = string.IsNullOrEmpty(targetKey.RemoteJid) ? jid : targetKey.RemoteJid,
                FromMe = targetKey.FromMe,
                Participant = targetKey.Participant
            };

            return SendAsync(jid, new EditContent(key, newText), null);
        }

        public Task<string> SendReactionMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            string emoji)
        {
            if (targetKey == null || string.IsNullOrWhiteSpace(targetKey.Id))
            {
                throw new ArgumentException("A valid target message key is required", nameof(targetKey));
            }

            var key = new MessageEnvelopeKey
            {
                Id = targetKey.Id,
                RemoteJid = string.IsNullOrEmpty(targetKey.RemoteJid) ? jid : targetKey.RemoteJid,
                FromMe = targetKey.FromMe,
                Participant = targetKey.Participant
            };

            return SendAsync(jid, new ReactionContent(key, emoji ?? string.Empty), null);
        }

        public Task StarMessageAsync(string jid, string messageId, bool fromMe, bool starred)
        {
            if (string.IsNullOrWhiteSpace(jid) || string.IsNullOrWhiteSpace(messageId))
            {
                return Task.CompletedTask;
            }

            return RequireAppState().Patch.ExecuteAsync(
                AppStatePatchFactory.Star(jid, messageId, fromMe, starred));
        }

        public Task<string> SendContactMessageAsync(
            string jid,
            string displayName,
            System.Collections.Generic.IList<string> vcards,
            string explicitMessageId = null)
        {
            if (vcards == null || vcards.Count == 0)
            {
                throw new ArgumentException("At least one vCard is required", nameof(vcards));
            }

            var content = new ContactContent
            {
                DisplayName = displayName ?? string.Empty
            };
            for (int i = 0; i < vcards.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(vcards[i]))
                {
                    content.Vcards.Add(vcards[i]);
                }
            }

            if (content.Vcards.Count == 0)
            {
                throw new ArgumentException("At least one vCard is required", nameof(vcards));
            }

            return SendAsync(jid, content, explicitMessageId);
        }

        public Task<string> SendLocationMessageAsync(
            string jid,
            double latitude,
            double longitude,
            string name,
            string address,
            string explicitMessageId = null)
        {
            var content = new LocationContent
            {
                Latitude = latitude,
                Longitude = longitude,
                Name = name,
                Address = address
            };

            return SendAsync(jid, content, explicitMessageId);
        }

        public Task<string> RequestHistorySyncOnDemandAsync(
            string jid,
            string lastMsgId,
            bool lastMsgFromMe,
            long lastMsgTimestamp,
            int count,
            string explicitStanzaId = null)
        {
            var module = RequireMessages();

            return module.FetchHistory.ExecuteAsync(
                count,
                new MessageEnvelopeKey
                {
                    RemoteJid = jid,
                    Id = lastMsgId,
                    FromMe = lastMsgFromMe
                },
                lastMsgTimestamp,
                explicitStanzaId);
        }

        public Task<string> RequestFullHistorySyncOnDemandAsync(
            string explicitStanzaId = null,
            string requestId = null)
        {
            return RequireMessages().FetchHistory.ExecuteFullAsync(explicitStanzaId, requestId);
        }

        public Task<string> RequestPlaceholderResendAsync(
            global::Proto.MessageKey messageKey,
            string explicitStanzaId = null)
        {
            if (messageKey == null)
            {
                throw new ArgumentNullException(nameof(messageKey));
            }

            return RequireMessages().Placeholders.ExecuteAsync(new MessageEnvelopeKey
            {
                Id = messageKey.Id,
                RemoteJid = messageKey.RemoteJid,
                FromMe = messageKey.FromMe,
                Participant = messageKey.Participant
            });
        }

        public async Task StoreTcTokenAsync(
            string jid,
            byte[] token,
            long? timestamp,
            long? senderTimestamp,
            string source)
        {
            if (string.IsNullOrWhiteSpace(jid) || token == null || token.Length == 0 ||
                !timestamp.HasValue || timestamp.Value <= 0)
            {
                return;
            }

            var normalized = JidUtils.NormalizedUser(jid);
            var existing = await _keyStore.GetTcTokenAsync(normalized);

            // Tokens are versioned by time and arrive out of order; an older one would undo a
            // newer one for no reason.
            if (existing != null && (existing.Timestamp ?? 0) > timestamp.Value)
            {
                return;
            }

            await _keyStore.SetTcTokenAsync(normalized, new TcTokenData
            {
                Token = (byte[])token.Clone(),
                Timestamp = timestamp,
                SenderTimestamp = senderTimestamp ?? (existing != null ? existing.SenderTimestamp : null)
            });
        }

        /// <summary>
        /// The legacy service calls these aliases; the new stack calls them LID mappings and
        /// keeps them in the database, so this is where the two vocabularies meet. A pair that is
        /// not one phone number and one LID is not a mapping and is dropped.
        /// </summary>
        public void RegisterJidAlias(string jidA, string jidB, string source, bool writeLog = true)
        {
            var mapping = LidMapping.TryFromAliasPair(jidA, jidB);
            if (mapping == null)
            {
                return;
            }

            Store(new List<LidMapping> { mapping }, source, writeLog, cacheInMemory: true);
        }

        public void RegisterJidAliases(IDictionary<string, string> aliases, string source)
        {
            if (aliases == null)
            {
                return;
            }

            var mappings = new List<LidMapping>();
            foreach (var alias in aliases)
            {
                var mapping = LidMapping.TryFromAliasPair(alias.Key, alias.Value);
                if (mapping != null)
                {
                    mappings.Add(mapping);
                }
            }

            // Alias-table snapshot: the table already holds these in RAM; storage only here.
            Store(mappings, source, true, cacheInMemory: false);
        }

        private void Store(List<LidMapping> mappings, string source, bool writeLog, bool cacheInMemory)
        {
            if (mappings.Count == 0)
            {
                return;
            }

            // Writing is not awaited: callers announce mappings from the receive path, and a
            // database round trip there would slow down message handling for a cache fill.
            // Not awaited is not the same as not watched, though - GC.KeepAlive observes
            // nothing, so a failed write took the pairing with it in silence and the contact
            // went back to showing a bare number.
            _ = ReportIfStoreFailsAsync(_lidMappings.StoreMappingsAsync(mappings, cacheInMemory), source);

            if (writeLog)
            {
                Diag.W("[Bridge] Stored " + mappings.Count + " LID mapping(s) from " + source);
            }
        }

        private static async Task ReportIfStoreFailsAsync(Task write, string source)
        {
            try
            {
                await write.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] Storing LID mappings from " + source + " failed: " + ex.Message);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Disconnect();

            // The bus is deliberately left alone. History chunks are downloaded and inflated on a
            // queue that keeps running after the connection that announced them is gone, and
            // disposing the bus here is what turned every one of those into an
            // ObjectDisposedException. It holds nothing that needs releasing on a schedule - the
            // buffer's own timeout stops its timers - so letting the queue finish and the whole
            // thing fall to the collector costs nothing and saves the tail of the sync.
        }

        // -- Assembly --------------------------------------------------------

        /// <summary>
        /// The server flagging state we missed while away. Only account_sync is answered here -
        /// groups are the groups module's - and only after the flag is cleared, because the
        /// resync it triggers may be deferred for minutes and the server would go on raising the
        /// same flag on every connect in the meantime.
        /// </summary>
        private async Task OnDirtyNodeAsync(BinaryNode node)
        {
            var dirty = node.GetChild("dirty");
            if (dirty == null)
            {
                return;
            }

            var type = dirty.GetAttribute("type") ?? string.Empty;
            var timestamp = dirty.GetAttribute("timestamp") ?? string.Empty;

            Diag.W("[Bridge] Dirty notification: type=" + type + ", timestamp=" + timestamp);

            // Cleared up to where we last caught up, not up to what was just announced - that is
            // the point rc14 is careful about. Acknowledging the new timestamp would tell the
            // server we have read changes we have not asked for yet, and it stops offering them.
            // The watermark moves forward only once the resync below has actually run.
            if (type == "account_sync" && !string.IsNullOrEmpty(timestamp) &&
                _authState.LastAccountSyncTimestamp > 0)
            {
                try
                {
                    var clean = new CleanDirtyBitsUseCase(Require().Connection);
                    await clean.ExecuteAsync(type, _authState.LastAccountSyncTimestamp).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Diag.W("[Bridge] Could not clear the account_sync flag: " + ex.GetBaseException().Message);
                }
            }

            var handler = OnDirtyNotificationReceived;
            if (handler != null)
            {
                await handler(this, new DirtyNotificationEventArgs { Type = type, Timestamp = timestamp })
                    .ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Builds the receive path: decryption and receipts, media, and app state. Everything is
        /// pointed at the real key store, unlike the diagnostic probe, because this is the
        /// account's own connection.
        /// </summary>
        private MessageModule BuildMessageModule(WhatsAppSession session)
        {
            var repository = new SignalRepositoryAdapter(_signal, _lidMappings);
            var preKeys = new AuthStatePreKeyProvider(_authState, _keyStore, RaiseAuthStateUpdate);

            var media = new MediaModule(
                session,
                () => _authState.Me != null ? _authState.Me.Id : null,
                _downloader);

            var module = new MessageModule(
                session,
                _authState,
                repository,
                preKeys,
                media.Downloader,
                _lidMappings,
                new HostMessageLookup(this),
                callPrivacyToken: EnsureCallPrivacyTokenAsync);

            module.Relay.GetTrustedContactToken = ResolveCallPrivacyTokenAsync;
            module.Relay.AfterDirectMessageSent = MaybeIssueTrustedContactTokenAfterSendAsync;

            module.Attach();
            media.Attach(module);

            if (module.History != null)
            {
                // The legacy service still owns what a history chunk means, so it gets the blob
                // rather than the parsed chunk the new stack would rather hand out.
                module.History.RawSyncReceived = sync =>
                {
                    var handler = OnHistorySyncReceived;
                    if (handler != null)
                    {
                        handler(this, sync);
                    }

                    return Done;
                };

                // Full syncs are requested explicitly, never accepted unasked.
                module.History.ShouldProcess = notification =>
                    notification.SyncType != global::Proto.Message.Types.HistorySyncType.Full ||
                    _config.SyncFullHistory;
            }

            module.Notifications.UploadPreKeys = () => UploadPreKeysAsync(session);

            var appState = new AppStateModule(
                session,
                new KeyStoreAppStateStore(_keyStore),
                new KeyStoreAppStateKeyStore(_keyStore),
                module.Peer,
                CurrentAppStateKeyId,
                media.Downloader);

            appState.PrimaryKeyIdChanged = RememberAppStateKeyId;
            appState.Actions.PushNameChanged = name =>
            {
                var changed = SelfPushNameChanged;
                return changed != null ? changed(name) : Done;
            };
            appState.Actions.FavoritesChanged = ids =>
            {
                var changed = FavoritesListChanged;
                return changed != null ? changed(ids) : Done;
            };

            appState.Attach(module);

            // Sharing the send path's metadata cache means a group read for a message and a group
            // read for the UI are the same read, and it is what answers the server's "your group
            // list is stale" flag - which the app otherwise discovers by polling.
            var groups = new GroupsModule(session, module.GroupMetadata);

            // The account_sync half of the same flag, which the app state service still owns. The
            // groups module answers its own; this one is forwarded to the host because deciding
            // when a resync may run is the host's problem - it declines while the first history
            // bootstrap is still arriving.
            var dirtyRoute = session.Connection.Dispatcher.Register("ib,,dirty", OnDirtyNodeAsync);

            lock (_gate)
            {
                _media = media;
                _appState = appState;
                _groups = groups;
                _dirtyRoute = dirtyRoute;
            }

            return module;
        }

        /// <summary>
        /// What the server expects before it sends anything worth reading: publish pre-keys so
        /// others can encrypt to us, then claim the foreground and read the account's settings.
        /// </summary>
        private async Task OnOpenedAsync(WhatsAppSession session)
        {
            try
            {
                await UploadPreKeysAsync(session).ConfigureAwait(false);
                await new SendPassiveIqUseCase(session.Connection).ExecuteAsync(true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Loud on purpose: without these the connection looks healthy and stays silent.
                Diag.W("[Bridge] Post-login setup failed: " + ex.GetBaseException().Message);
                RuntimeDiagnosticsService.Instance.RecordException("connection", "bridge-post-login-failed", ex);
            }

            Raise(OnSessionInitialized);

            await EnsureAppStateKeyIdAsync().ConfigureAwait(false);

            AppStateModule appState;
            lock (_gate)
            {
                appState = _appState;
            }

            if (appState != null)
            {
                // A device that has just paired has no sync keys yet; the phone shares them
                // moments later and the module syncs again by itself when they arrive.
                await appState.SyncAllAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Publishes prekeys when the server is running out of them.
        /// </summary>
        /// <remarks>
        /// The batch path raises the credentials callback once after minting and once after the
        /// ack, never per key: a host that saved the auth state on each of hundreds of keys would
        /// starve the receive path. Minted ids are saved even when the upload fails, so the next
        /// connect re-announces them instead of minting a fresh batch on top.
        /// </remarks>
        private async Task UploadPreKeysAsync(WhatsAppSession session)
        {
            var upload = new UploadPreKeysUseCase(
                session.Connection,
                _authState,
                new AuthStatePreKeyProvider(_authState, _keyStore, RaiseAuthStateUpdate),
                _log);

            var started = Stopwatch.StartNew();
            var uploaded = await new UploadPreKeysIfRequiredUseCase(
                    session.Connection,
                    upload,
                    _config,
                    _log)
                .ExecuteAsync()
                .ConfigureAwait(false);

            if (uploaded > 0)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "connection",
                    "prekey-upload",
                    "uploaded=" + uploaded +
                    "; batch=" + _config.InitialPreKeyCount +
                    "; firstUnuploaded=" + _authState.FirstUnuploadedPreKeyId +
                    "; milliseconds=" + started.ElapsedMilliseconds);
            }
        }

        // -- Translation -----------------------------------------------------

        private void OnNodeReceived(BinaryNode node)
        {
            Interlocked.Increment(ref _inboundFrameCount);
            Interlocked.Increment(ref _decodedNodeCount);
            _lastInboundFrameUtc = DateTime.UtcNow;
            _lastNodeProcessingProgressUtc = _lastInboundFrameUtc;

            var message = OnMessage;
            if (message != null)
            {
                message(this, node);
            }

            if (string.Equals(node.Tag, "receipt", StringComparison.OrdinalIgnoreCase))
            {
                var receipt = OnReceiptReceived;
                if (receipt != null)
                {
                    receipt(this, node);
                }
            }
        }

        private async Task OnEventBatchAsync(WaEventBatch batch)
        {
            try
            {
                ConnectionUpdate connection;
                if (batch.TryGet(WaEventKind.ConnectionUpdate, out connection))
                {
                    await ApplyConnectionAsync(connection).ConfigureAwait(false);
                }

                AuthState creds;
                if (batch.TryGet(WaEventKind.CredsUpdate, out creds))
                {
                    await PersistAccountAsync().ConfigureAwait(false);
                    RaiseAuthStateUpdate();
                }

                MessagesUpsert upsert;
                if (batch.TryGet(WaEventKind.MessagesUpsert, out upsert))
                {
                    await ApplyMessagesAsync(upsert).ConfigureAwait(false);
                }

                PresenceUpdate presence;
                if (batch.TryGet(WaEventKind.PresenceUpdate, out presence))
                {
                    ApplyPresence(presence);
                }

                MessagingHistorySet history;
                if (batch.TryGet(WaEventKind.MessagingHistorySet, out history))
                {
                    await ApplyHistoryMappingsAsync(history).ConfigureAwait(false);
                }

                await ApplyAppStateAsync(batch).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] Event batch failed: " + ex.GetBaseException().Message);
            }
        }

        /// <summary>
        /// Passes the LID/phone pairs a history chunk disclosed on to the host.
        /// </summary>
        /// <remarks>
        /// The chunk's pairs were already being written to the socket's own store, where the
        /// crypto reads them - and stopping there is why an account could finish a sync holding
        /// three thousand pairs while the chat list still showed bare numbers. The two sides keep
        /// separate maps, and only one of them was being filled. The blob itself goes to the host
        /// through the raw callback; this is the part of it the legacy history path does not read.
        /// </remarks>
        private async Task ApplyHistoryMappingsAsync(MessagingHistorySet history)
        {
            if (history == null)
            {
                return;
            }

            await ForwardMappingsAsync(history.LidMappings, "history").ConfigureAwait(false);
            await HarvestHistoryTcTokensAsync(history).ConfigureAwait(false);
        }

        /// <summary>
        /// Baileys stores Conversation.tcToken from history sync into the privacy-token
        /// keystore. Without this, placeCall goes out with privacy=0 and the peer/server
        /// rejects within ~1–2s.
        /// </summary>
        private async Task HarvestHistoryTcTokensAsync(MessagingHistorySet history)
        {
            if (history?.Chats == null || history.Chats.Count == 0 || _keyStore == null)
            {
                return;
            }

            int stored = 0;
            foreach (global::Proto.Conversation chat in history.Chats)
            {
                if (chat == null || !chat.HasTcToken || chat.TcToken == null || chat.TcToken.Length == 0)
                {
                    continue;
                }

                long? timestamp = chat.HasTcTokenTimestamp && chat.TcTokenTimestamp > 0
                    ? (long?)chat.TcTokenTimestamp
                    : null;
                long? senderTimestamp = chat.HasTcTokenSenderTimestamp && chat.TcTokenSenderTimestamp > 0
                    ? (long?)chat.TcTokenSenderTimestamp
                    : null;

                await StoreTcTokenAsync(
                    chat.Id,
                    chat.TcToken.ToByteArray(),
                    timestamp,
                    senderTimestamp,
                    "history-sync").ConfigureAwait(false);
                stored++;

                if (!string.IsNullOrEmpty(chat.LidJid) &&
                    !string.Equals(chat.LidJid, chat.Id, StringComparison.OrdinalIgnoreCase))
                {
                    await StoreTcTokenAsync(
                        chat.LidJid,
                        chat.TcToken.ToByteArray(),
                        timestamp,
                        senderTimestamp,
                        "history-sync-lid").ConfigureAwait(false);
                }

                if (!string.IsNullOrEmpty(chat.PnJid) &&
                    !string.Equals(chat.PnJid, chat.Id, StringComparison.OrdinalIgnoreCase))
                {
                    await StoreTcTokenAsync(
                        chat.PnJid,
                        chat.TcToken.ToByteArray(),
                        timestamp,
                        senderTimestamp,
                        "history-sync-pn").ConfigureAwait(false);
                }
            }

            if (stored > 0)
            {
                Diag.W("[Bridge] Harvested " + stored + " privacy token(s) from history sync");
            }
        }

        /// <summary>
        /// Hands a set of LID/phone pairs to the host as nameless contact updates, in one call.
        /// </summary>
        /// <remarks>
        /// Nameless because the host's contact path already knows how to read a pair and file the
        /// alias, so there is no second way in for it to disagree with.
        /// </remarks>
        private async Task ForwardMappingsAsync(IEnumerable<LidMapping> mappings, string origin)
        {
            var contactsChanged = ContactsChanged;
            var contactChanged = ContactChanged;
            if (mappings == null || (contactsChanged == null && contactChanged == null))
            {
                return;
            }

            var updates = new List<ContactUpdate>();
            foreach (var mapping in mappings)
            {
                if (string.IsNullOrEmpty(mapping.Pn) || string.IsNullOrEmpty(mapping.Lid))
                {
                    continue;
                }

                updates.Add(new ContactUpdate(mapping.Pn) { Lid = mapping.Lid, PhoneNumber = mapping.Pn });
            }

            if (updates.Count == 0)
            {
                return;
            }

            if (contactsChanged != null)
            {
                await contactsChanged(updates).ConfigureAwait(false);
            }
            else
            {
                foreach (var update in updates)
                {
                    await contactChanged(update).ConfigureAwait(false);
                }
            }

            Diag.W("[Bridge] Forwarded " + updates.Count + " " + origin + " LID pair(s) to the host");
        }

        private async Task ApplyConnectionAsync(ConnectionUpdate update)
        {
            if (!string.IsNullOrEmpty(update.Qr))
            {
                Raise(OnQRCodeReceived, update.Qr);
            }

            if (update.ReceivedPendingNotifications.HasValue && update.ReceivedPendingNotifications.Value)
            {
                _awaitingInitialSync = false;

                var pending = OnReceivedPendingNotifications;
                if (pending != null)
                {
                    OfflineSyncCoordinator offline;
                    lock (_gate)
                    {
                        offline = _offline;
                    }

                    await pending(this, offline != null ? offline.ReplayedCount : 0).ConfigureAwait(false);
                }
            }

            if (!update.Connection.HasValue)
            {
                return;
            }

            switch (update.Connection.Value)
            {
                case ConnectionStatus.Open:
                    // Raise open first so the host resets the first-release latch / arms the
                    // synced watchdog before a deferred safety claim can fire release.
                    Raise(OnConnectionUpdate, "open");

                    OfflineSyncCoordinator offlineOnOpen;
                    lock (_gate)
                    {
                        offlineOnOpen = _offline;
                    }

                    if (offlineOnOpen != null)
                    {
                        await offlineOnOpen.NotifyConnectedAsync().ConfigureAwait(false);
                    }

                    break;

                case ConnectionStatus.Close:
                    _handshakeComplete = false;

                    var reason = update.LastDisconnect != null ? update.LastDisconnect.Reason : null;
                    if (reason.HasValue)
                    {
                        Raise(OnStreamError, ((int)reason.Value).ToString());
                    }

                    if (update.LastDisconnect != null && update.LastDisconnect.Error != null)
                    {
                        Raise(OnError, update.LastDisconnect.Error);
                    }

                    // 515 right after pairing is routine and the service has a dedicated path
                    // for it, which the legacy vocabulary spells "restart".
                    Raise(
                        OnConnectionUpdate,
                        reason == Unison.Socket.Session.DisconnectReason.RestartRequired ? "restart" : "close");
                    break;
            }
        }

        private async Task ApplyMessagesAsync(MessagesUpsert upsert)
        {
            var handler = OnDecryptedMessageReceived;

            foreach (var envelope in upsert.Messages)
            {
                if (envelope.IsCiphertextStub)
                {
                    RaiseMissing(envelope);
                    continue;
                }

                if (envelope.Message == null || handler == null)
                {
                    continue;
                }

                await handler(this, Describe(envelope, upsert.Reason)).ConfigureAwait(false);
            }
        }

        private DecryptedMessageEventArgs Describe(MessageEnvelope envelope, MessageUpsertReason reason)
        {
            var key = envelope.Key;

            return new DecryptedMessageEventArgs
            {
                FromJid = key.RemoteJid,
                Participant = key.Participant,
                ParticipantAlt = key.ParticipantAlt,
                AddressingMode = key.AddressingMode,
                MessageId = key.Id,
                Message = envelope.Message,
                Timestamp = FromUnixSeconds(envelope.MessageTimestamp),
                IsFromMe = key.FromMe,
                PushName = envelope.PushName,
                VerifiedName = envelope.VerifiedBusinessName,
                SenderLid = JidUtils.IsAnyLid(key.ParticipantAlt) ? key.ParticipantAlt : null,
                RecipientJid = key.RemoteJidAlt,
                IsOffline = OfflineReplayUiPolicy.IsOfflineEnvelope(
                    reason == MessageUpsertReason.Append,
                    key.FromMe)
            };
        }

        private void RaiseMissing(MessageEnvelope envelope)
        {
            var handler = OnMissingMessageDetected;
            if (handler == null)
            {
                return;
            }

            handler(this, new MissingMessageEventArgs
            {
                ChatJid = envelope.Key.RemoteJid,
                Participant = envelope.Key.Participant,
                MessageId = envelope.Key.Id,
                IsFromMe = envelope.Key.FromMe,
                Timestamp = FromUnixSeconds(envelope.MessageTimestamp),
                Reason = envelope.StubParameters.Count > 0 ? envelope.StubParameters[0] : "undecryptable"
            });
        }

        private void ApplyPresence(PresenceUpdate update)
        {
            var handler = OnPresenceUpdate;
            if (handler == null)
            {
                return;
            }

            foreach (var entry in update.Presences)
            {
                handler(this, new PresenceUpdateEventArgs
                {
                    Jid = entry.Key,
                    Presence = WaPresenceParser.ToWire(entry.Value.LastKnownPresence),
                    LastSeen = entry.Value.LastSeen
                });
            }
        }

        /// <summary>
        /// App state changes, which in this mode are decoded by the session rather than by the
        /// legacy service. Only the host knows how to apply them, so they leave through the
        /// callbacks and not through the legacy events.
        /// </summary>
        private async Task ApplyAppStateAsync(WaEventBatch batch)
        {
            // Upsert (group create notify) and update (app-state flags) share one host callback.
            // Upsert carries ConversationTimestamp for empty-list order; update carries pin/mute.
            IList<ChatUpdate> upsertedChats;
            if (batch.TryGet(WaEventKind.ChatsUpsert, out upsertedChats))
            {
                await ForwardChatUpdatesAsync(upsertedChats).ConfigureAwait(false);
            }

            IList<ChatUpdate> chats;
            if (batch.TryGet(WaEventKind.ChatsUpdate, out chats))
            {
                await ForwardChatUpdatesAsync(chats).ConfigureAwait(false);
            }

            // Two events, one handler. An upsert is the address book arriving from app state and
            // is where names come from; an update is usually only an avatar sentinel. Listening
            // to the second alone - which is what happened for a while - leaves every chat
            // showing the number it is addressed by.
            IList<ContactUpdate> upserted;
            if (batch.TryGet(WaEventKind.ContactsUpsert, out upserted))
            {
                await ForwardContactsAsync(upserted).ConfigureAwait(false);
            }

            IList<ContactUpdate> contacts;
            if (batch.TryGet(WaEventKind.ContactsUpdate, out contacts))
            {
                InvalidateChangedPictures(contacts);
                await ForwardContactsAsync(contacts).ConfigureAwait(false);
            }

            await ApplyGroupNamesAsync(batch).ConfigureAwait(false);
            await ApplyGroupDescriptionsAsync(batch).ConfigureAwait(false);
            ApplyGroupRosterEvent(batch);
            await ApplyGroupParticipantsJoinedAsync(batch).ConfigureAwait(false);
            await ApplyGroupParticipantsLeftAsync(batch).ConfigureAwait(false);
            await ApplyGroupSelfMembershipAsync(batch).ConfigureAwait(false);
            await ApplyCallEventsAsync(batch).ConfigureAwait(false);

            IList<string> deletedChats;
            var chatDeleted = ChatDeleted;
            if (chatDeleted != null && batch.TryGet(WaEventKind.ChatsDelete, out deletedChats))
            {
                foreach (var jid in deletedChats)
                {
                    await chatDeleted(jid).ConfigureAwait(false);
                }
            }

            IList<MessageEnvelopeKey> deletedMessages;
            var messageDeleted = MessageDeleted;
            if (messageDeleted != null && batch.TryGet(WaEventKind.MessagesDelete, out deletedMessages))
            {
                foreach (var key in deletedMessages)
                {
                    await messageDeleted(key).ConfigureAwait(false);
                }
            }
        }

        private async Task ForwardChatUpdatesAsync(IList<ChatUpdate> chats)
        {
            if (chats == null || chats.Count == 0)
            {
                return;
            }

            foreach (var chat in chats)
            {
                if (chat == null)
                {
                    continue;
                }

                await StoreTcTokenAsync(
                    chat.Id,
                    chat.TcToken,
                    chat.TcTokenTimestamp,
                    chat.TcTokenSenderTimestamp,
                    "app-state privacy token").ConfigureAwait(false);

                var chatChanged = ChatSettingsChanged;
                if (chatChanged != null)
                {
                    await chatChanged(chat).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// A <c>picture</c> notification carries a sentinel, never the new URL: drop the cached
        /// IQ answer so the next fetch asks the server.
        /// </summary>
        private void InvalidateChangedPictures(IList<ContactUpdate> updates)
        {
            if (_pictureCache == null || updates == null)
            {
                return;
            }

            for (int i = 0; i < updates.Count; i++)
            {
                ContactUpdate update = updates[i];
                if (update != null &&
                    (update.ImgUrl == ContactImageState.Changed || update.ImgUrl == ContactImageState.Removed))
                {
                    _pictureCache.Invalidate(update.Id);
                    if (!string.IsNullOrEmpty(update.Lid))
                    {
                        _pictureCache.Invalidate(update.Lid);
                    }

                    if (!string.IsNullOrEmpty(update.PhoneNumber))
                    {
                        _pictureCache.Invalidate(update.PhoneNumber);
                    }
                }
            }
        }

        /// <summary>
        /// Hands a list of contacts to the host, preferring the batch callback when it is wired.
        /// </summary>
        private async Task ForwardContactsAsync(IList<ContactUpdate> updates)
        {
            if (updates == null || updates.Count == 0)
            {
                return;
            }

            var contactsChanged = ContactsChanged;
            if (contactsChanged != null)
            {
                await contactsChanged(updates as IReadOnlyList<ContactUpdate> ?? new List<ContactUpdate>(updates))
                    .ConfigureAwait(false);
                return;
            }

            var contactChanged = ContactChanged;
            if (contactChanged == null)
            {
                return;
            }

            foreach (var contact in updates)
            {
                await contactChanged(contact).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// A group announcing itself or being renamed. Without this the subject only ever arrives
        /// through history sync or an explicit metadata query, so a group created or renamed while
        /// the app is running keeps showing its id until the next cold start.
        /// Upsert refreshes the catalog only; update may also emit a rename timeline line.
        /// </summary>
        private async Task ApplyGroupNamesAsync(WaEventBatch batch)
        {
            var subjectChanged = GroupSubjectChanged;
            if (subjectChanged == null)
            {
                return;
            }

            IList<GroupMetadata> created;
            if (batch.TryGet(WaEventKind.GroupsUpsert, out created))
            {
                foreach (var group in created)
                {
                    if (group == null || string.IsNullOrEmpty(group.Subject)) continue;
                    await subjectChanged(new GroupSubjectChangeNotifyRequest
                    {
                        GroupJid = group.Id,
                        NewSubject = group.Subject,
                        AuthorJid = group.SubjectOwner,
                        TimestampUtc = DateTime.UtcNow,
                        EmitTimelineLine = false
                    }).ConfigureAwait(false);
                }
            }

            IList<GroupUpdate> updated;
            if (batch.TryGet(WaEventKind.GroupsUpdate, out updated))
            {
                foreach (var group in updated)
                {
                    if (group == null || string.IsNullOrEmpty(group.Subject)) continue;
                    await subjectChanged(new GroupSubjectChangeNotifyRequest
                    {
                        GroupJid = group.Id,
                        NewSubject = group.Subject,
                        AuthorJid = !string.IsNullOrWhiteSpace(group.Author)
                            ? group.Author
                            : group.SubjectOwner,
                        TimestampUtc = group.SubjectTime.HasValue
                            ? DateTimeOffset.FromUnixTimeSeconds(group.SubjectTime.Value).UtcDateTime
                            : DateTime.UtcNow,
                        EmitTimelineLine = true
                    }).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Group description from upsert/update. Deliberately a second pass rather than part of
        /// <see cref="ApplyGroupNamesAsync"/>: that one requires a subject, and a description
        /// change carries none. The two are independent and must stay that way.
        /// </summary>
        private async Task ApplyGroupDescriptionsAsync(WaEventBatch batch)
        {
            var descriptionChanged = GroupDescriptionChanged;
            if (descriptionChanged == null)
            {
                return;
            }

            IList<GroupMetadata> created;
            if (batch.TryGet(WaEventKind.GroupsUpsert, out created))
            {
                foreach (var group in created)
                {
                    // Null means the event said nothing about the description — notably avatar
                    // updates. Empty string is a real "description was cleared".
                    if (group == null || group.Description == null) continue;
                    await descriptionChanged(new GroupDescriptionChangeNotifyRequest
                    {
                        GroupJid = group.Id,
                        NewDescription = group.Description,
                        DescriptionId = group.DescriptionId,
                        AuthorJid = group.DescriptionOwner,
                        TimestampUtc = DateTime.UtcNow
                    }).ConfigureAwait(false);
                }
            }

            IList<GroupUpdate> updated;
            if (batch.TryGet(WaEventKind.GroupsUpdate, out updated))
            {
                foreach (var group in updated)
                {
                    if (group == null || group.Description == null) continue;
                    await descriptionChanged(new GroupDescriptionChangeNotifyRequest
                    {
                        GroupJid = group.Id,
                        NewDescription = group.Description,
                        DescriptionId = group.DescriptionId,
                        AuthorJid = group.Author,
                        TimestampUtc = DateTime.UtcNow
                    }).ConfigureAwait(false);
                }
            }
        }

        private void ApplyGroupRosterEvent(WaEventBatch batch)
        {
            var received = GroupRosterEventReceived;
            GroupParticipantsUpdate update;
            if (received == null ||
                !batch.TryGet(WaEventKind.GroupParticipantsUpdate, out update) ||
                update == null ||
                string.IsNullOrWhiteSpace(update.Id) ||
                update.Participants == null ||
                update.Participants.Count == 0)
            {
                return;
            }

            var participants = new List<Unison.Core.Models.GroupRosterEventParticipant>(update.Participants.Count);
            foreach (string jid in update.Participants)
            {
                string phone = null;
                if (update.ParticipantPhones != null)
                {
                    update.ParticipantPhones.TryGetValue(jid, out phone);
                }

                participants.Add(new Unison.Core.Models.GroupRosterEventParticipant(jid, phone));
            }

            received(new Unison.Core.Models.GroupRosterEvent(
                update.Id,
                (Unison.Core.Models.GroupRosterEventKind)(int)update.Action,
                participants,
                DateTime.UtcNow));
        }

        /// <summary>
        /// Live <c>CallHandler</c> statuses → Offer (toast), Missed/Completed (CallLog + chrome).
        /// </summary>
        private async Task ApplyCallEventsAsync(WaEventBatch batch)
        {
            var sink = CallEvents;
            if (sink == null)
            {
                return;
            }

            List<Unison.Socket.Models.CallOffer> calls;
            if (!batch.TryGet(WaEventKind.Call, out calls) || calls == null || calls.Count == 0)
            {
                return;
            }

            var requests = new List<CallEventNotifyRequest>();
            foreach (Unison.Socket.Models.CallOffer call in calls)
            {
                if (call == null)
                {
                    continue;
                }

                bool control = Unison.Core.Helpers.Calls.CallSignalingControl.IsControlTag(call.ActionTag);
                CallEventChromeKind? chrome = control
                    ? null
                    : Unison.Core.Helpers.Calls.CallEventChromeMap.FromStatusName(call.Status.ToString());
                if (chrome == null && !control)
                {
                    continue;
                }

                // Outer stanza "from" is often a @call relay — use call-creator / peer instead.
                string chatJid = Unison.Core.Helpers.Calls.CallPeerJid.Resolve(
                    call.ChatId,
                    call.From,
                    call.GroupJid,
                    call.IsGroup);
                // meowcaller m.from = offer outer from (ChatId before sanitize).
                string signalingTo = !string.IsNullOrWhiteSpace(call.ChatId)
                    ? call.ChatId
                    : call.From;
                if (string.IsNullOrWhiteSpace(chatJid) && !control)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(chatJid))
                {
                    chatJid = signalingTo;
                }

                DateTime stamp = Unison.Core.Helpers.Calls.CallWireMetrics.TimestampUtcFromUnix(
                    call.Date,
                    DateTime.UtcNow);

                string callerJid = call.From;
                if (string.IsNullOrWhiteSpace(callerJid) ||
                    Unison.Core.Helpers.JidHelper.IsCallRelayJid(callerJid))
                {
                    callerJid = chatJid;
                }

                requests.Add(new CallEventNotifyRequest
                {
                    ChatJid = chatJid,
                    CallId = call.Id,
                    Kind = chrome ?? CallEventChromeKind.Incoming,
                    IsVideo = call.IsVideo,
                    TimestampUtc = stamp,
                    CallerJid = callerJid,
                    SignalingToJid = signalingTo,
                    ActionTag = call.ActionTag,
                    Reason = call.Reason,
                    MuteState = call.MuteState,
                    TransportMessageType = call.TransportMessageType,
                    P2pCandRound = call.P2pCandRound,
                    DurationSeconds = Unison.Core.Helpers.Calls.CallWireMetrics.NormalizeDurationSeconds(
                        call.DurationSeconds),
                    IsSignalingControl = control,
                    CallCreatorJid = call.CallCreator,
                    MediaHints = Unison.WhatsAppClient.Calls.CallMediaHintsMapper.From(call),
                    VideoState = call.VideoState,
                    VideoOrientation = call.VideoOrientation,
                    HasVideoOrientation = call.HasVideoOrientation,
                    VideoDec = call.VideoDec
                });
            }

            if (requests.Count == 0)
            {
                return;
            }

            await sink(requests).ConfigureAwait(false);
        }

        /// <summary>
        /// <c>w:gp2</c> <c>add</c> — synthesize GroupJoin / added-by timeline lines.
        /// </summary>
        private async Task ApplyGroupParticipantsJoinedAsync(WaEventBatch batch)
        {
            var joined = GroupParticipantsJoined;
            if (joined == null)
            {
                return;
            }

            GroupParticipantsUpdate update;
            if (!batch.TryGet(WaEventKind.GroupParticipantsUpdate, out update) ||
                update == null ||
                update.Action != GroupParticipantAction.Add ||
                update.Participants == null ||
                update.Participants.Count == 0 ||
                string.IsNullOrWhiteSpace(update.Id))
            {
                return;
            }

            IReadOnlyList<GroupJoinNotifyRequest> requests =
                GroupJoinNotifyMap.FromAddParticipants(
                    update.Id,
                    update.Participants,
                    update.ParticipantPhones,
                    update.NotificationId,
                    DateTime.UtcNow,
                    update.Author);
            if (requests.Count == 0)
            {
                return;
            }

            await joined(requests).ConfigureAwait(false);
        }

        /// <summary>
        /// <c>w:gp2</c> <c>remove</c> — leave / removed-by timeline lines.
        /// </summary>
        private async Task ApplyGroupParticipantsLeftAsync(WaEventBatch batch)
        {
            var left = GroupParticipantsLeft;
            if (left == null)
            {
                return;
            }

            GroupParticipantsUpdate update;
            if (!batch.TryGet(WaEventKind.GroupParticipantsUpdate, out update) ||
                update == null ||
                update.Action != GroupParticipantAction.Remove ||
                update.Participants == null ||
                update.Participants.Count == 0 ||
                string.IsNullOrWhiteSpace(update.Id))
            {
                return;
            }

            IReadOnlyList<GroupLeaveNotifyRequest> requests =
                GroupJoinNotifyMap.FromRemoveParticipants(
                    update.Id,
                    update.Participants,
                    update.ParticipantPhones,
                    update.NotificationId,
                    DateTime.UtcNow,
                    update.Author);
            if (requests.Count == 0)
            {
                return;
            }

            await left(requests).ConfigureAwait(false);
        }

        /// <summary>
        /// Leave/remove and add. Baileys sets <c>chat.readOnly</c> when the account
        /// is in the participant list; the façade ignores everyone else's events.
        /// </summary>
        private async Task ApplyGroupSelfMembershipAsync(WaEventBatch batch)
        {
            var changed = GroupSelfMembershipChanged;
            if (changed == null)
            {
                return;
            }

            GroupParticipantsUpdate update;
            if (!batch.TryGet(WaEventKind.GroupParticipantsUpdate, out update) ||
                update == null ||
                string.IsNullOrWhiteSpace(update.Id) ||
                (update.Action != GroupParticipantAction.Add &&
                 update.Action != GroupParticipantAction.Remove))
            {
                return;
            }

            var jids = new List<string>();
            if (update.Participants != null)
            {
                for (int i = 0; i < update.Participants.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(update.Participants[i]))
                    {
                        jids.Add(update.Participants[i]);
                    }
                }
            }

            if (update.ParticipantPhones != null)
            {
                foreach (var phone in update.ParticipantPhones.Values)
                {
                    if (!string.IsNullOrWhiteSpace(phone))
                    {
                        jids.Add(phone);
                    }
                }
            }

            if (jids.Count == 0)
            {
                return;
            }

            await changed(update.Id, jids, update.Action == GroupParticipantAction.Add)
                .ConfigureAwait(false);
        }

        // -- Plumbing --------------------------------------------------------

        private WhatsAppSession Current
        {
            get
            {
                lock (_gate)
                {
                    return _session;
                }
            }
        }

        private WhatsAppSession Require()
        {
            var session = Current;
            if (session == null)
            {
                throw new InvalidOperationException("Not connected");
            }

            return session;
        }

        private AppStateModule RequireAppState()
        {
            AppStateModule module;
            lock (_gate)
            {
                module = _appState;
            }

            if (module == null)
            {
                throw new InvalidOperationException("Not connected");
            }

            return module;
        }

        /// <summary>Live message module (call offer / send path), or null when disconnected.</summary>
        internal MessageModule TryGetMessages()
        {
            lock (_gate)
            {
                return _messages;
            }
        }

        private MessageModule RequireMessages()
        {
            MessageModule module;
            lock (_gate)
            {
                module = _messages;
            }

            if (module == null)
            {
                throw new InvalidOperationException("Not connected");
            }

            return module;
        }

        private string NextTag()
        {
            return Require().Connection.GenerateMessageTag();
        }

        /// <summary>
        /// Asks the server and hands back whatever came, error node included.
        ///
        /// This is the legacy client's contract, and it has to stay that one: the service reads
        /// the reply itself and treats a refusal as an answer. A group we were removed from
        /// answers 403 forever, and turning that into an exception is what took a routine "this
        /// group is not ours anymore" and made it abort the whole name-resolution pass around it.
        /// Connection-level failures still throw, because those come from the transport rather
        /// than from the stanza.
        /// </summary>
        private Task<BinaryNode> QueryAsync(
            BinaryNode node,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return Require().Connection.QueryAllowingErrorAsync(node, timeout, cancellationToken);
        }

        /// <summary>
        /// Sends and reports the outcome the way the legacy client did, since the service tracks
        /// an outgoing message by those two events rather than by the returned id alone.
        /// </summary>
        private async Task<string> SendAsync(
            string jid,
            OutgoingContent content,
            string explicitMessageId,
            IList<string> statusJidList = null)
        {
            var module = RequireMessages();

            try
            {
                var sent = await module.Send
                    .ExecuteAsync(jid, content, explicitMessageId, statusJidList)
                    .ConfigureAwait(false);

                RaiseStatus(sent.Key.Id, "sent", null);
                return sent.Key.Id;
            }
            catch (Exception ex)
            {
                RaiseStatus(explicitMessageId, "failed", ex.GetBaseException().Message);
                throw;
            }
        }

        private void RaiseStatus(string messageId, string status, string error)
        {
            var handler = OnOutgoingMessageStatusChanged;
            if (handler == null || string.IsNullOrEmpty(messageId))
            {
                return;
            }

            handler(this, new OutgoingMessageStatusEventArgs
            {
                MessageId = messageId,
                Status = status,
                Error = error
            });
        }

        /// <summary>
        /// A small JPEG for the message bubble. A picture that cannot be thumbnailed is still
        /// worth sending, so a failure here is swallowed.
        /// </summary>
        private static async Task<byte[]> BuildThumbnailAsync(byte[] imageBytes)
        {
            try
            {
                using (var stream = new MemoryStream(imageBytes))
                {
                    return await MediaUtils.GenerateThumbnailAsync(
                        System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(stream));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Bridge] Thumbnail failed: " + ex.Message);
                return null;
            }
        }

        private static DateTime FromUnixSeconds(long seconds)
        {
            return seconds > 0
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                : DateTime.UtcNow;
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Writes the signed device identity pairing just produced to the key store. The
        /// auth-state json the host saves has no room for it, so this is the only copy that
        /// survives the process - and the first message of every new session carries it.
        /// </summary>
        private async Task PersistAccountAsync()
        {
            var account = _authState.Account;
            if (account == null || ReferenceEquals(account, _persistedAccount))
            {
                return;
            }

            try
            {
                await _keyStore.SetAccountAsync(account).ConfigureAwait(false);
                _persistedAccount = account;
                Diag.W("[Bridge] Saved the signed device identity to the key store");
            }
            catch (Exception ex)
            {
                Diag.W("[Bridge] Could not save the signed device identity: " + ex.GetBaseException().Message);
            }
        }

        /// <summary>
        /// Reports that the credentials moved, at most once every <see cref="AuthSaveInterval"/>.
        /// A report that arrives inside the window is not dropped: it is deferred to the end of
        /// it, so the last state always reaches disk.
        /// </summary>
        private void RaiseAuthStateUpdate()
        {
            TimeSpan delay;

            lock (_authGate)
            {
                var since = DateTime.UtcNow - _lastAuthSaveUtc;
                if (since >= AuthSaveInterval)
                {
                    _lastAuthSaveUtc = DateTime.UtcNow;
                    Raise(OnAuthStateUpdate);
                    return;
                }

                if (_authSaveScheduled)
                {
                    return;
                }

                _authSaveScheduled = true;
                delay = AuthSaveInterval - since;
            }

            var work = Task.Run(async () =>
            {
                await Task.Delay(delay).ConfigureAwait(false);

                lock (_authGate)
                {
                    _authSaveScheduled = false;
                    _lastAuthSaveUtc = DateTime.UtcNow;
                }

                Raise(OnAuthStateUpdate);
            });

            GC.KeepAlive(work);
        }

        private void Raise(EventHandler<string> handler, string value)
        {
            if (handler != null)
            {
                handler(this, value);
            }
        }

        private void Raise(EventHandler<Exception> handler, Exception value)
        {
            if (handler != null)
            {
                handler(this, value);
            }
        }

        /// <summary>
        /// Lets the socket ask this bridge's owner for a sent message. Nothing more than an
        /// adapter: the interface belongs to the socket, the delegate belongs to whoever built
        /// the bridge, and neither has to know about the other.
        /// </summary>
        private sealed class HostMessageLookup : IMessageLookup
        {
            private readonly SocketBridge _bridge;

            public HostMessageLookup(SocketBridge bridge)
            {
                _bridge = bridge;
            }

            public Task<global::Proto.Message> GetMessageAsync(global::Proto.MessageKey key)
            {
                var resolve = _bridge.ResolveSentMessage;
                if (resolve == null || key == null || string.IsNullOrEmpty(key.Id))
                {
                    return Task.FromResult<global::Proto.Message>(null);
                }

                return resolve(key.RemoteJid, key.Id);
            }
        }
    }
}
