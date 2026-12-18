using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Core.Preview;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Unison.Baileys.Client;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Services;
using Unison.Core.Diagnostics;
using Unison.Core.Factories;
using Unison.Core.Helpers;
using Unison.Core.Helpers.Background;
using Unison.Core.Helpers.Calls;
using Unison.Core.Helpers.Messages;
using Unison.Core.Mappers;
using Unison.WhatsAppClient.Mappers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Core.ViewModels;
using Unison.Socket.Abstractions;
using Unison.Socket.Media;
using Unison.Socket.Signal;
using Unison.Uwp.Client;
using Unison.Persistence;
using Unison.Uwp.Services;
using Unison.Uwp.Services.Calls;
using Unison.Uwp.Services.Desktop;
using Unison.Uwp.Services.Network;
using Unison.Uwp.Services.Socket;
using Unison.Uwp.Services.Themes;
using Unison.Uwp.Services.WhatsApp;
using Unison.WhatsAppClient.Channels;
using Unison.WhatsAppClient.Chats;
using Unison.WhatsAppClient.Connection;
using Unison.WhatsAppClient.Contacts;
using Unison.WhatsAppClient.Groups;
using Unison.WhatsAppClient.History;
using Unison.WhatsAppClient.Io.Chats;
using Unison.WhatsAppClient.Io.Messages;
using Unison.WhatsAppClient.Messages;
using Unison.WhatsAppClient.Status;
using AppSessionProvider = Unison.WhatsAppClient.Abstractions.IWhatsAppSessionProvider;
using AppProfileFacade = Unison.WhatsAppClient.Profiles.ProfileFacade;
using UwpSessionProvider = Unison.Uwp.Services.Socket.IWhatsAppSessionProvider;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Product;

namespace Unison.Uwp
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    sealed partial class App : Application
    {
        private int _memoryCleanupRunning;
        private int _resumeDispatchRunning;
        private bool _visibilityHooked;
        private bool _windowWasHidden;
        private bool _statusBarOrientationHooked;

        public static IServiceProvider Services { get; private set; }

        public static bool IsWindowVisible { get; private set; } = true;

        /// <summary>
        /// The connection façade, or null while the container is still being built, so an early
        /// lifecycle event is told there is nothing to act on yet.
        /// </summary>
        internal static IConnectionService GetConnectionService()
        {
            var services = Services;
            return services == null ? null : services.GetRequiredService<IConnectionService>();
        }

        /// <summary>
        /// Initializes the singleton application object.
        /// </summary>
        public App()
        {
            this.UnhandledException += App_UnhandledException;
            try
            {
                SQLitePCL.Batteries.Init();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] SQLitePCL Batteries.Init failed: " + ex.Message);
            }
            RuntimeDiagnosticsService.Instance.Start();
            MessageBubbleContentProbe.Attach(RuntimeDiagnosticsService.Instance);
            RuntimeDiagnosticsService.Instance.Write("lifecycle", "app-constructor");
            try
            {
                // Must run before InitializeComponent so ResourceLoader / x:Uid resolve correctly.
                ApplyLanguageOverrideEarly();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Early language: " + ex.Message);
            }
            try
            {
                this.InitializeComponent();
            }
            catch (Exception ex)
            {
                LogStartupFailure("App.InitializeComponent", ex);
            }
            this.Suspending += OnSuspending;
            this.Resuming += OnResuming;
            this.EnteredBackground += OnEnteredBackground;
            this.LeavingBackground += OnLeavingBackground;
            VerboseLog.InitializeLoggingSettings();

            // --- Monitor de memoria ---------------------------------------------
            // Em Windows 10 Mobile cada app tem um teto de memoria definido pelo
            // aparelho. Passar do teto faz o sistema encerrar o app -- e o que causava
            // o fechamento sozinho. Aqui registramos o teto e liberamos caches quando
            // o uso sobe, conforme recomenda a documentacao da plataforma.
            try
            {
                var limite = Windows.System.MemoryManager.AppMemoryUsageLimit / (1024 * 1024);
                var uso = Windows.System.MemoryManager.AppMemoryUsage / (1024 * 1024);
                System.Diagnostics.Debug.WriteLine($"[Memoria] Limite do app: {limite} MB | uso inicial: {uso} MB");

                Windows.System.MemoryManager.AppMemoryUsageIncreased += (s, e) =>
                {
                    var nivel = Windows.System.MemoryManager.AppMemoryUsageLevel;
                    var usoAtual = Windows.System.MemoryManager.AppMemoryUsage / (1024 * 1024);
                    System.Diagnostics.Debug.WriteLine($"[Memoria] Nivel={nivel}, uso={usoAtual} MB");
                    if (nivel == Windows.System.AppMemoryUsageLevel.High ||
                        nivel == Windows.System.AppMemoryUsageLevel.OverLimit)
                    {
                        RuntimeDiagnosticsService.Instance.Write(
                            "memory",
                            "pressure",
                            "level=" + nivel + "; usageMb=" + usoAtual + "; limitMb=" + limite);
                    }

                    if (nivel != Windows.System.AppMemoryUsageLevel.High &&
                        nivel != Windows.System.AppMemoryUsageLevel.OverLimit)
                    {
                        return;
                    }

                    // O handler antigo executava GC.Collect + WaitForPendingFinalizers de
                    // forma sincrona, congelando a interface. Coalescemos os avisos e
                    // liberamos referencias fora do callback do sistema.
                    if (Interlocked.Exchange(ref _memoryCleanupRunning, 1) != 0)
                    {
                        return;
                    }

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            // Memory pressure can arrive before the container is up, and there is
                            // nothing holding memory to release at that point anyway.
                            var connection = App.GetConnectionService();
                            if (connection != null)
                            {
                                await connection.ReleaseMemoryAsync();
                            }

                            if (nivel == Windows.System.AppMemoryUsageLevel.OverLimit)
                            {
                                GC.Collect();
                            }
                            System.Diagnostics.Debug.WriteLine("[Memoria] Recursos liberados para evitar encerramento");
                        }
                        catch (Exception ex)
                        {
                            RuntimeDiagnosticsService.Instance.RecordException(
                                "memory",
                                "cleanup-failed",
                                ex);
                            System.Diagnostics.Debug.WriteLine($"[Memoria] Falha na limpeza: {ex.Message}");
                        }
                        finally
                        {
                            Interlocked.Exchange(ref _memoryCleanupRunning, 0);
                        }
                    });
                };
            }
            catch { }
            // ---------------------------------------------------------------------
        }

        private static void ConfigureServices(Frame rootFrame)
        {
            var services = new ServiceCollection();

            services.AddSingleton<UiStallWatchdog>();
            services.AddSingleton<IUiWorkStage>(sp => sp.GetRequiredService<UiStallWatchdog>());
            services.AddSingleton<IDispatcher, DispatcherService>();
            // Not the IDispatcher above: before a window exists this one drops work instead of
            // running it inline. The client and its façades marshal bound-list edits through it.
            services.AddSingleton<AttachedUiDispatcher>();

            // Single owner of the in-memory chat state, and built before the service that fills
            // it: ConnectionHost receives this instance rather than creating one, so the store
            // outlives it and the view models that read it need nothing from that class.
            //
            // The concrete type is registered too because ConnectionHost still reaches the
            // transitional dictionaries on it. That registration goes away with those.
            services.AddSingleton<IAppDataPaths, WinRtAppDataPaths>();
            services.AddSingleton<ICallLogStore>(sp => new Unison.Persistence.CallLogStore(
                sp.GetRequiredService<IAppDataPaths>()));
            services.AddSingleton<ICallLogService>(sp => new CallLogService(
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<ICallLogStore>()));
            services.AddSingleton<ChatStateStore>(sp => new ChatStateStore(
                new UiThreadDispatcherService(sp.GetRequiredService<UiStallWatchdog>())));
            services.AddSingleton<IChatStateStore>(sp => sp.GetRequiredService<ChatStateStore>());
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IStartTilePinService, StartTilePinService>();
            services.AddSingleton<IMediaDiskUsageService, MediaDiskUsageService>();
            services.AddSingleton<ILocalSettings, LocalSettingsService>();
            services.AddSingleton<IWaWebClientVersionService, WaWebClientVersionService>();
            services.AddSingleton<IEmojiRecentStore, EmojiRecentStore>();
            services.AddSingleton<IAppMemoryInfo, WinRtAppMemoryInfo>();
            services.AddSingleton<ShellThemeService>();
            services.AddSingleton<IShellThemeService>(sp => sp.GetRequiredService<ShellThemeService>());
            services.AddSingleton<Unison.Uwp.Services.Themes.IShellNavigationStrategy>(
                sp => sp.GetRequiredService<ShellThemeService>());
            services.AddSingleton<INavigator>(sp =>
                new NavigatorService(
                    rootFrame,
                    sp.GetRequiredService<Unison.Uwp.Services.Themes.IShellNavigationStrategy>()));

            services.AddSingleton<SessionLoggerAdapter>();
            services.AddSingleton<ISessionLogger>(sp => sp.GetRequiredService<SessionLoggerAdapter>());
            services.AddSingleton<IProtocolLogger>(sp => sp.GetRequiredService<SessionLoggerAdapter>());

            services.AddSingleton<IMediaProcessor, MediaProcessorAdapter>();
            // One instance: it guards against writing an empty state over unreadable credentials.
            services.AddSingleton(sp => new AuthStore(
                new LocalSettingsAuthCredentialSlot(),
                sp.GetRequiredService<IAppDataPaths>()));
            services.AddSingleton<IAuthPersistence>(sp => sp.GetRequiredService<AuthStore>());
            services.AddSingleton<IKeyStore>(sp => new FileKeyStore(
                sp.GetRequiredService<IAppDataPaths>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new MessageStore(
                sp.GetRequiredService<IAppDataPaths>(),
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                CreateVerboseLog(),
                () => Unison.Uwp.Helpers.LocalizedStrings.Get("Chat_SelfFallbackName", "You")));
            services.AddSingleton<IMessageStore>(sp => sp.GetRequiredService<MessageStore>());
            services.AddSingleton<IIncomingIntakeJournal>(sp => new IncomingIntakeJournal(
                sp.GetRequiredService<MessageStore>().GetStoreRootPathAsync,
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton<IPersonStore, PersonStore>();
            services.AddSingleton<IGroupRosterStore>(sp =>
                new GroupRosterStore(
                    sp.GetRequiredService<IAppDataPaths>(),
                    sp.GetRequiredService<IGroupRosterStoreTuning>()));
            services.AddSingleton<IChatStore, ChatStore>();
            services.AddSingleton<IHistoryMigrationStore, HistoryMigrationStore>();
            services.AddSingleton<IHistoryChatPreviewStore, HistoryChatPreviewStore>();
            services.AddSingleton<IHistoryMessageStore, HistoryMessageStore>();
            services.AddSingleton<IHistoryStatusStore, HistoryStatusStore>();

            services.AddSingleton<IAvatarCache>(sp => new AvatarCacheService(sp.GetRequiredService<IAppDataPaths>()));
            services.AddSingleton(sp => new MediaCacheService(sp.GetRequiredService<IAppDataPaths>()));
            services.AddSingleton<IMediaCache>(sp => sp.GetRequiredService<MediaCacheService>());
            services.AddSingleton<IMediaCacheFiles>(sp => sp.GetRequiredService<MediaCacheService>());
            // Concrete cache: the transcoder needs BuildFileName + LocalFolderPath for StorageFolder.
            services.AddSingleton(sp => new MediaDerivationService(
                sp.GetRequiredService<MediaCacheService>()));
            // LidMappingStore before the client: SocketBridge + JidAliasTable share one cache (3.7b).
            // Write-behind policy needs the memory tier; resolve workload lazily (registered below).
            services.AddSingleton<ILidMappingRows>(sp => new SqliteLidMappingStorage(sp.GetRequiredService<IAppDataPaths>()));
            services.AddSingleton<ILidMappingStorage>(sp => new LidMappingStorageAdapter(sp.GetRequiredService<ILidMappingRows>()));
            services.AddSingleton<ILidMappingPersistPolicy>(sp =>
                new SyncWorkloadLidMappingPersistPolicy(sp.GetRequiredService<ILidMappingPersistTuning>()));
            services.AddSingleton(sp => new LidMappingStore(
                sp.GetRequiredService<ILidMappingStorage>(),
                log: null,
                policy: sp.GetRequiredService<ILidMappingPersistPolicy>()));
            services.AddSingleton(sp => new LidMappingPersistHost(sp.GetRequiredService<LidMappingStore>()));
            services.AddSingleton<ILidMappingDiskPersistGate>(sp =>
                sp.GetRequiredService<LidMappingPersistHost>());
            // Host owns WinRT transport construction; SocketBridge only asks the factory.
            services.AddSingleton<IWhatsAppTransportFactory, UwpWhatsAppTransportFactory>();
            // Shared peer-video renderer (MediaStreamSource); capture is per-call in the presenter.
            services.AddSingleton<Unison.Uwp.Services.Calls.UwpCallVideoRenderer>();
            // Lazy ActiveCall / system host: CallFacade → ICallIoFactory; sink start needs both.
            services.AddSingleton<Unison.Voip.Abstractions.ICallIoFactory>(sp =>
                new Unison.Uwp.Services.Calls.UwpCallIoFactory(
                    sp.GetRequiredService<IVoicePlaybackRoutingService>(),
                    RuntimeDiagnosticsService.Instance,
                    sp.GetService<IVoipSystemCallHost>(),
                    () => sp.GetService<Unison.Core.Contracts.WhatsApp.ICallService>()?.ActiveCall,
                    sp.GetRequiredService<Unison.Uwp.Services.Calls.UwpCallVideoRenderer>()));
            // Host owns SocketBridge build + wire + transport open; portable connect-open only calls this.
            services.AddSingleton(sp =>
                new ProfilePictureQueryCache(sp.GetRequiredService<IProfilePictureCacheTuning>()));
            services.AddSingleton(sp => new PersistedMessageLookup(
                sp.GetRequiredService<IHistoryMessageStore>(),
                sp.GetRequiredService<IJidResolver>()));
            services.AddSingleton<IConnectionSocketSessionFactory>(sp => new UwpConnectionSocketSessionFactory(
                sp.GetRequiredService<IWhatsAppTransportFactory>(),
                sp.GetRequiredService<ISystemInfoProvider>(),
                sp.GetRequiredService<ProfilePictureQueryCache>(),
                sp.GetRequiredService<ISocketBootstrapTuning>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<ICallService>(),
                sp.GetRequiredService<IWaWebClientVersionService>(),
                sp.GetRequiredService<PersistedMessageLookup>(),
                new SocketRemoteFacades
                {
                    Chats = () => sp.GetRequiredService<IChatService>(),
                    Contacts = () => sp.GetRequiredService<IContactService>(),
                    Messages = () => sp.GetRequiredService<IMessageWireIngress>(),
                    Groups = () => sp.GetRequiredService<IGroupService>()
                },
                sp.GetRequiredService<SocketEventHandlerWiring>(),
                sp.GetRequiredService<BrokerColdRestore>()));
            services.AddSingleton(sp => new BrokerColdRestore(
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new SocketEventHandlerWiring(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<QrCodeWireOwner>(),
                sp.GetRequiredService<SocketFacadeWireOwner>(),
                sp.GetRequiredService<InboundWireNodeOwner>(),
                sp.GetRequiredService<DecryptedMessageWireOwner>(),
                sp.GetRequiredService<ConnectionSessionHost>(),
                sp.GetRequiredService<OfflineReplayWireHost>(),
                message => sp.GetRequiredService<ConnectionHost>().PairingTrace(message)));
            services.AddSingleton<ILidMappingMemory>(sp =>
                new LidMappingMemoryAdapter(sp.GetRequiredService<LidMappingStore>()));
            services.AddSingleton(sp =>
            {
                var table = new JidAliasTable();
                table.AttachLidMappingMemory(sp.GetRequiredService<ILidMappingMemory>());
                return table;
            });
            services.AddSingleton<ISelfMarkerNaming, Unison.Uwp.Helpers.SelfMarkerNaming>();
            services.AddSingleton(sp => new ContactDisplayNames(
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ChatStateStore>().PushNames,
                sp.GetRequiredService<ChatStateStore>().AddressBookNames,
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<ISelfMarkerNaming>()));
            // What history was asked of the phone and is still owed. The client answers acks and
            // timeouts against it; HistoryFacade asks for chat pages through it.
            services.AddSingleton<HistoryOnDemandRegistry>();
            services.AddSingleton(_ => new HistoryCatchUpContinuation());
            // Contacts and avatars query the same rate-limited directory surface, so they queue
            // behind one gate even after they stop sharing an owner.
            services.AddSingleton<IUsyncGate, UsyncGate>();
            // Reaches the socket through the session provider's lazy accessor, so building it here
            // does not resolve the client it will eventually be handed to.
            services.AddSingleton(sp => new AvatarFetcher(
                sp.GetRequiredService<IAvatarSocketProvider>(),
                sp.GetRequiredService<IUsyncGate>(),
                sp.GetRequiredService<IAvatarCache>()));
            // One index for the client and ChatFacade: the client re-keys rows in place and
            // invalidates it, and a second index would never hear about that.
            services.AddSingleton(sp =>
            {
                ChatStateStore chatState = sp.GetRequiredService<ChatStateStore>();
                JidAliasTable aliases = sp.GetRequiredService<JidAliasTable>();
                // Peek only: GetCanonicalJid promotes misses and can fire Alias.Changed mid-Build,
                // which Invalidates the index and turns ClearUnread / FindConversation into a
                // multi-second rebuild loop on Mobile (267 rows × alias flood).
                return new ChatRowIndex(
                    () => chatState.Chats,
                    aliases.PeekCanonicalJid,
                    sp.GetRequiredService<IUiWorkStage>());
            });
            // One roster index for every device; Peek for the same reason as ChatRowIndex.
            services.AddSingleton(sp => new GroupRosterIndex(
                sp.GetRequiredService<JidAliasTable>().PeekCanonicalJid));
            // ChatFacade opens and closes the conversation; the client reads it in the incoming
            // pump and drops the previous conversation's messages from memory on a change.
            services.AddSingleton(sp => new ActiveChat(
                sp.GetRequiredService<JidAliasTable>().GetCanonicalJid));
            services.AddSingleton(sp =>
            {
                ILocalSettings settings = sp.GetRequiredService<ILocalSettings>();
                return new SyncStatusChannel(
                    sp.GetRequiredService<ActiveChat>(),
                    () => settings.Get<bool>(LocalSettingsConstants.ShowSyncStatus));
            });
            // Shared catalogue projection for every chat-list VM (Active / Channels / Archived).
            // Frugal vs desktop only changes when callers defer/rebuild — not which API they use.
            services.AddSingleton<IChatListCatalogContext>(sp =>
            {
                JidAliasTable aliases = sp.GetRequiredService<JidAliasTable>();
                return new ChatListCatalogContext(
                    sp.GetRequiredService<ChatStateStore>(),
                    aliases.PeekCanonicalJid,
                    () => aliases.ChangeGeneration);
            });
            // The client publishes first-sync progress; HistoryFacade and the budget read it.
            services.AddSingleton<InitialSyncProgressState>();
            // The socket is read lazily: the client takes this gate in its constructor.
            // Avatar network fetch also waits on first-sync list hold / safe mode (WhatsApp:
            // unlock chats, then load photos).
            services.AddSingleton(sp => new SyncWorkGate(
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                () => (sp.GetRequiredService<ConnectionHost>()).Socket?.IsAwaitingInitialSync ?? false,
                () => sp.GetRequiredService<HistoryCatchUpHost>().IsHistoryCatchUpActive,
                () =>
                {
                    IHistoryService history = sp.GetService<IHistoryService>();
                    if (history != null && history.IsAwaitingFirstHistorySync)
                    {
                        return true;
                    }

                    return sp.GetService<InitialSyncProgressState>()?.IsActive == true;
                }));
            // Enrichment waits until the chat list finishes its first post-sync paint.
            services.AddSingleton<ChatListInitialPaintGate>();
            // Toast/tile: hold chat-list x:Load until the conversation pane has loaded.
            services.AddSingleton<ChatListDeepLinkHoldGate>();
            services.AddSingleton<ChatListColdPopulateGate>();
            // Toast/deep-link chat open: pause tip-swapped UI while timeline SQLite loads.
            services.AddSingleton<ChatTimelineLoadPriorityGate>();
            // Hold DisplayRequest for the first-sync list hold; HistoryFacade calls Hold/Release.
            services.AddSingleton<IDisplayKeepAwakeService, DisplayKeepAwakeService>();
            services.AddSingleton<ICameraOrientationService, CameraOrientationService>();
            services.AddSingleton<SelfProfileState>();
            // Memory tier once: drives history caps, list release, avatars and the phone's quota ask.
            services.AddSingleton(sp =>
            {
                SyncWorkloadStrategy workload = SyncWorkloadStrategy.For(
                    sp.GetRequiredService<ISystemInfoProvider>().GetDeviceCategory());
                Unison.Socket.Sync.HistorySyncConfigFactory.DefaultStorageQuotaMb =
                    workload.HistoryStorageQuotaMb;
                return workload;
            });
            services.AddSingleton(sp => new SyncBudget(
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                () => sp.GetRequiredService<IAppMemoryInfo>().IsLow,
                sp.GetRequiredService<ISystemInfoProvider>().IsMobile(),
                sp.GetRequiredService<SyncWorkloadStrategy>()));
            // Product layer: tier + frugal become neutral knobs for the WhatsApp client.
            services.AddSingleton(sp => new SyncProductPolicy(
                sp.GetRequiredService<SyncWorkloadStrategy>(),
                () => sp.GetRequiredService<SyncBudget>().IsFrugal));
            services.AddSingleton<ISyncLoadMode>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IHistorySyncTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IMediaQualityTuning>(sp => new MediaQualityPolicy(
                sp.GetRequiredService<ISystemInfoProvider>().IsMobile()));
            services.AddSingleton<IEnrichmentTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IStartupMaintenanceTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<ISyncPhaseTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<ISocketBootstrapTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IProfilePictureCacheTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IGroupRosterStoreTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<ILidMappingPersistTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IChatListUiTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton<IChatWindowTuning>(sp => sp.GetRequiredService<SyncProductPolicy>());
            services.AddSingleton(sp => new StartupMaintenanceCoordinator(
                sp.GetRequiredService<IStartupMaintenanceTuning>()));
            services.AddSingleton(sp => new PostReplayMaintenanceCoordinator(
                sp.GetRequiredService<IStartupMaintenanceTuning>()));
            services.AddSingleton<InitGateOwner>();
            services.AddSingleton<ConnectionSessionFlags>();
            services.AddSingleton<ConnectionSlot<IWireConnection>>();
            services.AddSingleton<ConnectionSlot<AuthState>>();
            services.AddSingleton<ConnectionEventHub>();
            services.AddSingleton<SessionEstablishedGate>();
            services.AddSingleton<FirstSyncListHoldState>();
            services.AddSingleton<DecryptedEventCounter>();
            services.AddSingleton(sp =>
            {
                ConnectionSessionFlags flags = sp.GetRequiredService<ConnectionSessionFlags>();
                ConnectionEventHub events = sp.GetRequiredService<ConnectionEventHub>();
                ISessionLogger sessionLog = sp.GetRequiredService<ISessionLogger>();
                Action<string> writePairing = line =>
                {
                    try { sessionLog.WriteAlways(line); } catch { }
                };
                return new QrCodeWireOwner(
                    () => writePairing("[Pairing] Ignoring QR from stale socket"),
                    length => writePairing(
                        "[Pairing] WhatsAppService raising OnQRCodeReceived len=" + length),
                    () => flags.QrDeliveredThisConnection = true,
                    events.RaiseQrCodeReceived);
            });
            services.AddSingleton(sp => new SocketFacadeWireOwner(
                sp.GetRequiredService<IJidResolver>(),
                args => sp.GetRequiredService<IMessageWireIngress>().NotifyPresenceUpdated(args),
                (chatJid, participant, messageId, isFromMe, timestamp, reason) =>
                    _ = sp.GetRequiredService<IMessageWireIngress>().NoteMissingMessageAndRequestResendAsync(
                        chatJid,
                        participant,
                        messageId,
                        isFromMe,
                        timestamp,
                        reason,
                        "socket:" + (reason ?? string.Empty)),
                (messageId, status, error) => sp.GetRequiredService<IMessageWireIngress>()
                    .NotifyOutgoingStatusAsync(messageId, status, error),
                receipt => sp.GetRequiredService<IMessageWireIngress>().NotifyReceiptAsync(receipt)));
            services.AddSingleton(sp => new InboundWireNodeOwner(
                (ackClass, ackId, ackError) => sp.GetRequiredService<IMessageWireIngress>()
                    .NotifyInboundWireAck(ackClass, ackId, ackError),
                (fromJid, notify, participantJid) => sp.GetRequiredService<IContactService>()
                    .NotifyInboundMessageNode(fromJid, notify, participantJid)));
            services.AddSingleton(sp =>
            {
                DecryptedEventCounter counter = sp.GetRequiredService<DecryptedEventCounter>();
                return new DecryptedMessageWireOwner(
                    () => counter.Observe(DateTime.UtcNow),
                    sp.GetRequiredService<IncomingMessagePump>().Enqueue);
            });
            services.AddSingleton(sp => new CurrentSocketHealthHost(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionSessionFlags>()));
            services.AddSingleton(sp => new ReconnectLifecycleOwner(
                sp.GetRequiredService<ConnectionSessionHost>(),
                sp.GetRequiredService<ConnectionHealthHost>(),
                () => sp.GetRequiredService<ConnectionHost>().IsConnected,
                () => sp.GetRequiredService<ConnectionHost>().InitializeAsync(),
                () => sp.GetRequiredService<ConnectionHost>().ConnectAsync(),
                () => sp.GetRequiredService<ConnectionHost>().RunPairingStage2Async(),
                status => PublishConnectionUpdateDispatch.Run(sp.GetRequiredService<ConnectionHost>(), status),
                message => sp.GetRequiredService<ConnectionHost>().PairingTrace(message),
                reason => sp.GetRequiredService<ConnectionHost>().TraceScheduleAutoReconnectReason(reason)));
            services.AddSingleton<INetworkAccess, WinRtNetworkAccess>();
            services.AddSingleton(sp => new ReconnectHost(
                () => sp.GetRequiredService<ReconnectLifecycleOwner>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<CurrentSocketHealthHost>(),
                sp.GetRequiredService<ConnectionEventHub>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<INetworkAccess>()));
            services.AddSingleton<ISessionStorageWipe>(sp => new UwpSessionStorageWipe(
                sp.GetRequiredService<AuthStore>(),
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<IGroupRosterStore>(),
                sp.GetRequiredService<INotificationService>(),
                () => new FileKeyStore(
                    sp.GetRequiredService<IAppDataPaths>(),
                    sp.GetRequiredService<IRuntimeDiagnostics>())));
            services.AddSingleton(sp => new ActiveChatCacheSideEffects(
                sp.GetRequiredService<ActiveChat>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<SyncStatusChannel>()));
            services.AddSingleton(sp =>
            {
                ConnectionSlot<AuthState> auth = sp.GetRequiredService<ConnectionSlot<AuthState>>();
                return new BackgroundDisplayNamesPersistence(
                    sp.GetRequiredService<ChatStateStore>(),
                    sp.GetRequiredService<JidAliasTable>(),
                    () => auth.Current?.Me?.Id,
                    () => auth.Current?.Me?.Lid,
                    (names, meId, meLid) => Unison.Background.BackgroundDisplayNameStore.SaveAsync(names, meId, meLid),
                    sp.GetRequiredService<IRuntimeDiagnostics>());
            });
            services.AddSingleton(sp => new ConnectionHostDependencies(
                sp.GetRequiredService<ConnectionEventHub>(),
                sp.GetRequiredService<SessionEstablishedGate>(),
                sp.GetRequiredService<ReconnectHost>(),
                sp.GetRequiredService<CurrentSocketHealthHost>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<ConnectionSessionHost>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<StartupMaintenanceHost>(),
                sp.GetRequiredService<OfflineReplayWireHost>(),
                sp.GetRequiredService<AuthStore>(),
                sp.GetRequiredService<ISessionStorageWipe>(),
                sp.GetRequiredService<StartupQuietWaits>(),
                sp.GetRequiredService<PostSyncMaintenanceIo>(),
                sp.GetRequiredService<SelfAccountReader>(),
                sp.GetRequiredService<IAppVisibility>(),
                sp.GetRequiredService<SelfIdentityAliases>(),
                sp.GetRequiredService<ContactLabelDecisionLog>(),
                sp.GetRequiredService<ConnectionHealthHost>(),
                new BackgroundReconnectRequiredToast(),
                new SessionLoggerPairingTrace()));
            services.AddSingleton(sp => new ConnectionLifecycleHost(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<ConnectionHealthHost>(),
                sp.GetRequiredService<IncomingMessagePump>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<StartupMaintenanceHost>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                () => sp.GetRequiredService<IContactService>(),
                () => sp.GetRequiredService<IDeferredAvatarResolution>(),
                status => PublishConnectionUpdateDispatch.Run(sp.GetRequiredService<ConnectionHost>(), status)));
            services.AddSingleton(sp => new ConnectionBrokerTransferHost(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionHealthHost>(),
                sp.GetRequiredService<BackgroundDisplayNamesPersistence>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                () => sp.GetRequiredService<ConnectionLifecycleHost>().PrepareForSuspendAsync(),
                status => PublishConnectionUpdateDispatch.Run(sp.GetRequiredService<ConnectionHost>(), status)));
            services.AddSingleton(sp => new ConnectionResumeHost(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<ConnectionHealthHost>(),
                sp.GetRequiredService<IncomingMessagePump>(),
                sp.GetRequiredService<ReconnectHost>().Coordinator,
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                () => sp.GetRequiredService<BrokerReconnectConsumeHost>().ConsumeAsync(),
                () => sp.GetRequiredService<ConnectionHost>().IsRegisteredAsync(),
                (timeoutMs, forceFresh) => sp.GetRequiredService<ConnectionHost>().EnsureConnectedAsync(timeoutMs, forceFresh),
                () => sp.GetRequiredService<ConnectionHost>().HasSharedKeyStore,
                status => PublishConnectionUpdateDispatch.Run(sp.GetRequiredService<ConnectionHost>(), status)));
            services.AddSingleton(sp => new BrokerReconnectConsumeHost(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionHealthHost>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new ConnectionHealthHost(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<IncomingMessagePump>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<IUsyncGate>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<ReconnectHost>().Coordinator,
                sp.GetRequiredService<ConnectionSessionHost>(),
                sp.GetRequiredService<IHistorySyncTuning>()));
            services.AddSingleton(sp => new SelfIdentityAliases(
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                SlotBridge(sp),
                sp.GetRequiredService<JidAliasTable>()));
            services.AddSingleton(sp => new ContactLabelDecisionLog(
                sp.GetRequiredService<JidAliasTable>(),
                CreateVerboseLog()));
            services.AddSingleton(sp => new CatalogStoreWarmup(
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<IGroupRosterStore>(),
                sp.GetRequiredService<IChatStore>()));
            services.AddSingleton(sp => new SelfAccountReader(
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<ISelfMarkerNaming>()));
            services.AddSingleton(sp => new PostSyncMaintenanceIo(
                new PostSyncMaintenanceIo.ReplayPolicy
                {
                    QuietWait = () => sp.GetRequiredService<PostReplayMaintenanceCoordinator>().QuietWait,
                    RunDelayedBulkAfterReplay = offlineCount =>
                        sp.GetRequiredService<PostReplayMaintenanceCoordinator>().RunDelayedBulkAfterReplay(offlineCount)
                },
                new PostSyncMaintenanceIo.LateBound
                {
                    Chats = () => sp.GetRequiredService<IChatService>(),
                    Contacts = () => sp.GetRequiredService<IContactService>(),
                    Groups = () => sp.GetRequiredService<IGroupService>(),
                    DeferredAvatars = () => sp.GetRequiredService<IDeferredAvatarResolution>(),
                    Startup = () => sp.GetRequiredService<StartupMaintenanceHost>()
                },
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<IAppVisibility>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<ChatListInitialPaintGate>(),
                sp.GetRequiredService<StartupQuietWaits>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<IEnrichmentTuning>(),
                sp.GetRequiredService<IAppMemoryInfo>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton<SendDiagnosticsCounters>();
            services.AddSingleton(sp => new StartupQuietWaits(
                sp.GetRequiredService<ActiveChat>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<FirstSyncListHoldState>(),
                sp.GetRequiredService<ISyncPhaseTuning>(),
                sp.GetRequiredService<ISyncLoadMode>(),
                sp.GetRequiredService<IAppMemoryInfo>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<IAppVisibility>()));
            services.AddSingleton(sp => new OfflineReplayWireHost(
                () => sp.GetRequiredService<IHistoryWireIngress>(),
                () => sp.GetRequiredService<IMessageWireIngress>(),
                sp.GetRequiredService<IConnectionSocketControl>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<StartupMaintenanceHost>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new ChatCatalogPersistenceHost(
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<IHistoryChatPreviewStore>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                () => sp.GetRequiredService<IHistoryWireIngress>(),
                sp.GetRequiredService<PendingMessageQueue>(),
                sp.GetRequiredService<LiveMessagePersist>(),
                sp.GetRequiredService<IAppMemoryInfo>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new HistoryCatchUpHostPortOwner(
                reason => sp.GetRequiredService<ConnectionHost>().StopConnectionHealthMonitor(reason),
                status => PublishConnectionUpdateDispatch.Run(sp.GetRequiredService<ConnectionHost>(), status),
                sp.GetRequiredService<PostSyncMaintenanceIo>(),
                sp.GetRequiredService<StartupQuietWaits>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>()));
            services.AddSingleton(sp => new HistoryCatchUpHost(
                () => sp.GetRequiredService<HistoryCatchUpHostPortOwner>(),
                () => sp.GetRequiredService<IConnectionEnsureHost>(),
                () => sp.GetRequiredService<IHistoryWireIngress>(),
                () => sp.GetRequiredService<IContactService>(),
                () => sp.GetRequiredService<IMessageWireIngress>(),
                () => sp.GetRequiredService<IChatService>(),
                () => sp.GetRequiredService<IDeferredAvatarResolution>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<HistoryCatchUpContinuation>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<SyncProductPolicy>(),
                sp.GetRequiredService<FirstSyncListHoldState>(),
                sp.GetRequiredService<ChatListInitialPaintGate>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<IConnectionSocketControl>(),
                sp.GetRequiredService<IHistoryOnDemandSocket>(),
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<ReconnectHost>().Coordinator,
                sp.GetRequiredService<ConnectionEventHub>(),
                sp.GetRequiredService<IAppVisibility>(),
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton<IConnectionSocketControl>(sp => new SlotConnectionSocketControl(
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>()));
            services.AddSingleton(sp => new ConnectionSessionHost(
                () => sp.GetRequiredService<ConnectionHost>(),
                () => sp.GetRequiredService<IHistoryWireIngress>(),
                sp.GetRequiredService<IConnectionSocketControl>(),
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<SessionEstablishedGate>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<ReconnectHost>(),
                sp.GetRequiredService<ReconnectHost>().Coordinator,
                sp.GetRequiredService<ConnectionEventHub>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new StartupMaintenanceHost(
                () => sp.GetRequiredService<ConnectionHost>(),
                () => sp.GetRequiredService<PostSyncMaintenanceIo>(),
                () => sp.GetRequiredService<IContactService>(),
                () => sp.GetRequiredService<IChatService>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<ConnectionSessionHost>(),
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<SelfProfileState>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ActiveChat>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<IHistoryChatPreviewStore>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<IAppMemoryInfo>(),
                sp.GetRequiredService<INotificationService>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<StartupMaintenanceCoordinator>(),
                sp.GetRequiredService<SyncProductPolicy>(),
                sp.GetRequiredService<FirstSyncListHoldState>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<ISelfMarkerNaming>()));
            services.AddSingleton(sp => new ChatPreviewReconciler(
                sp.GetRequiredService<IHistoryMessageStore>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                () => sp.GetRequiredService<ISyncLoadMode>().PreferFrugal,
                sp.GetRequiredService<IUiWorkHolds>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IUiWorkStage>()));
            services.AddSingleton<IUiWorkHolds>(sp => new UiWorkHolds(
                () =>
                {
                    IChatService chats = sp.GetService<IChatService>();
                    return new Unison.Core.Helpers.Ui.UiHoldSnapshot
                    {
                        DeepLinkHeld = sp.GetRequiredService<ChatListDeepLinkHoldGate>().IsHeld,
                        TimelineHeld = sp.GetRequiredService<ChatTimelineLoadPriorityGate>().IsHeld,
                        WindowVisible = sp.GetRequiredService<IAppVisibility>().IsWindowVisible,
                        ColdPopulate = sp.GetRequiredService<ChatListColdPopulateGate>().IsHeld,
                        OfflineTipBusy = chats != null && chats.IsOfflineReplayTipBusy,
                    };
                },
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new ChatNameRefresh(
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<ContactDisplayNames>(),
                sp.GetRequiredService<ISelfMarkerNaming>(),
                sp.GetRequiredService<IGroupNaming>(),
                () => sp.GetRequiredService<ISyncLoadMode>().PreferFrugal,
                uiHolds: sp.GetRequiredService<IUiWorkHolds>()));
            services.AddSingleton(sp => new StoredChatPreviewRefresh(
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<ContactDisplayNames>(),
                sp.GetRequiredService<ISelfMarkerNaming>(),
                sp.GetRequiredService<IStringResources>()));
            services.AddSingleton(sp => new ChatListDeduper(
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ChatStateStore>().PushNames,
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton(sp => new ChatListAliasMerge(
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ChatListDeduper>(),
                sp.GetRequiredService<ISelfMarkerNaming>()));
            services.AddSingleton(sp => new UsyncAliasFiling(
                sp.GetRequiredService<JidAliasTable>()));
            // Shared with MessageFacade.QueueIncomingPersist and Persistence flush.
            services.AddSingleton(_ => new PendingMessageQueue(
                flushMessageThreshold: 12,
                flushInterval: TimeSpan.FromMilliseconds(750),
                maxMessagesPerChatBatch: 1500));
            // Shared by send/receipt/pin/open — one hold table for statuses and pins.
            services.AddSingleton(_ => new PendingMessageState());
            services.AddSingleton(sp => new HeldStatusPersist(
                sp.GetRequiredService<IHistoryMessageStore>().PromoteOutgoingSendStatesAsync));
            // Concrete first so host ports resolve ConnectionHost without an aggregating façade contract.
            // Decrypted inbound queue owns enqueue + drain; the client only forwards health/reset.
            services.AddSingleton(sp => new IncomingMessagePump(
                () => sp.GetRequiredService<IMessageWireIngress>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                intakeJournal: sp.GetRequiredService<IIncomingIntakeJournal>(),
                flushHandedOff: sp.GetRequiredService<IMessageStore>().FlushPendingIncomingJournalAsync));
            services.AddSingleton<IIncomingMessageEnqueueHost>(
                sp => sp.GetRequiredService<IncomingMessagePump>());
            services.AddSingleton<IIncomingPumpControl>(
                sp => sp.GetRequiredService<IncomingMessagePump>());
            services.AddSingleton(sp => new LiveMessagePersist(
                sp.GetRequiredService<IHistoryMessageStore>()));
            services.AddSingleton<ILiveMessagePersist>(
                sp => sp.GetRequiredService<LiveMessagePersist>());
            services.AddSingleton(sp => new ConnectionHost(
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ContactDisplayNames>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<SelfProfileState>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<ISystemInfoProvider>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<LidMappingStore>(),
                sp.GetRequiredService<IConnectionSocketSessionFactory>(),
                sp.GetRequiredService<IAppMemoryInfo>(),
                sp.GetRequiredService<ILocalSettings>(),
                () => sp.GetRequiredService<IContactService>(),
                () => sp.GetRequiredService<IMessageWireIngress>(),
                () => sp.GetRequiredService<IChatService>(),
                () => sp.GetRequiredService<IHistoryWireIngress>(),
                () => sp.GetRequiredService<IDeferredAvatarResolution>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<InitGateOwner>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<ConnectionHostDependencies>()));
            services.AddSingleton<IRuntimeSnapshotSource>(sp => new RuntimeSnapshotOwner(
                new RuntimeSnapshotHostFacts
                {
                    IsConnecting = () => sp.GetRequiredService<ConnectionHost>().IsConnecting,
                    LastConnectionEventUtc = () => sp.GetRequiredService<ConnectionHost>().LastConnectionEventUtc,
                    AddPlatformFields = Unison.Uwp.Services.Diagnostics.WebPSnapshotFields.Apply
                },
                sp.GetRequiredService<ConnectionEventHub>(),
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<ConnectionSessionFlags>(),
                sp.GetRequiredService<ReconnectHost>().Coordinator,
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<DecryptedEventCounter>(),
                sp.GetRequiredService<IncomingMessagePump>(),
                sp.GetRequiredService<SendDiagnosticsCounters>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<ChatStateStore>(),
                () => sp.GetRequiredService<IChatService>(),
                sp.GetRequiredService<IAppMemoryInfo>(),
                sp.GetRequiredService<LidMappingStore>()));
            // The send flow lives on MessageFacade; only ensure-connected still goes through the client.
            services.AddSingleton<IOutgoingMessageHost>(sp => new OutgoingMessageOwner(
                () => sp.GetRequiredService<IConnectionEnsureHost>(),
                SlotBridge(sp),
                sp.GetRequiredService<LiveMessagePersist>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<ConnectionSessionHost>(),
                sp.GetRequiredService<ConnectionEventHub>(),
                sp.GetRequiredService<SendDiagnosticsCounters>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            // Asking "is this the same person?" no longer means naming the client.
            services.AddSingleton<IJidResolver>(
                sp => new JidResolver(sp.GetRequiredService<JidAliasTable>()));
#if DEBUG
            // Dev-only tooling: file-watch based debug send. Never attached/started in Release.
            services.AddSingleton<IDebugSendService>(sp => new DebugSendService(
                sp.GetRequiredService<IAppDataPaths>(),
                sp.GetRequiredService<AppSessionProvider>(),
                sp.GetRequiredService<IMessageService>(),
                sp.GetRequiredService<IJidResolver>()));
#endif
            // The connection is a SocketBridge, so there is always a session to hand out.
            // UWP façades take the bridge-extended provider; Application façades take the portable one.
            services.AddSingleton<BridgeSessionProvider>(sp => new BridgeSessionProvider(
                () => (sp.GetRequiredService<ConnectionHost>()).Socket));
            services.AddSingleton<UwpSessionProvider>(sp => sp.GetRequiredService<BridgeSessionProvider>());
            services.AddSingleton<AppSessionProvider>(
                sp => sp.GetRequiredService<BridgeSessionProvider>());
            services.AddSingleton<IAvatarSocketProvider>(
                sp => sp.GetRequiredService<BridgeSessionProvider>());
            services.AddSingleton<Unison.Voip.Abstractions.ICallSignalingChannel>(sp =>
                new Unison.WhatsAppClient.Calls.SocketCallSignalingChannel(
                    sp.GetRequiredService<AppSessionProvider>(),
                    () =>
                    {
                        var bridge = sp.GetRequiredService<ConnectionHost>().Socket as SocketBridge;
                        return bridge != null ? bridge.TryGetMessages() : null;
                    }));
            services.AddSingleton<Unison.Core.Contracts.WhatsApp.ICallService>(sp =>
            {
                var facade = new Unison.WhatsAppClient.Calls.CallFacade(
                    sp.GetRequiredService<Unison.Voip.Abstractions.ICallSignalingChannel>(),
                    // Device LID (:n@lid) must count as self — exact IsSelfJid misses companions.
                    jid => sp.GetRequiredService<JidAliasTable>().IsSelfLinked(jid),
                    log: line => RuntimeDiagnosticsService.Instance.Write("call", "facade", line),
                    ioFactory: sp.GetRequiredService<Unison.Voip.Abstractions.ICallIoFactory>(),
                    // VoIP E2E needs the device-qualified companion LID. IResolvedNameApplyHost.SelfLid
                    // is JidHelper.Normalize'd (strips :device) and would key SRTP as :0.
                    selfLid: () => sp.GetRequiredService<ConnectionHost>().AuthState?.Me?.Lid);
                RuntimeDiagnosticsService.Instance.AttachCallDiagnosticsSource(
                    () => facade.CaptureRuntimeDiagnostics());
                return facade;
            });
            services.AddSingleton<IHistoryOnDemandSocket>(sp => new BridgeHistoryOnDemandSocket(
                LiveSocket(sp)));
            services.AddSingleton<ISelfIdentityHealHost>(sp => new SelfIdentityHealOwner(
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<JidAliasTable>(),
                reason => sp.GetRequiredService<ConnectionSessionHost>().PersistAuthState.RunAsync(null, reason),
                CreateVerboseLog()));
            services.AddSingleton<ISocketAliasRegistrar>(sp => new BridgeSocketAliasRegistrar(
                LiveSocket(sp),
                sp.GetRequiredService<ISelfIdentityHealHost>()));

            services.AddSingleton<IProfileService>(sp => new AppProfileFacade(
                sp.GetRequiredService<AppSessionProvider>(),
                sp.GetRequiredService<IConnectionService>(),
                sp.GetRequiredService<SelfProfileState>(),
                sp.GetRequiredService<IAvatarCache>(),
                sp.GetRequiredService<IProfilePictureEncoder>()));

            // Falls back to the startup host's resync when the socket is down and the session
            // provider has nothing to give it.
            services.AddSingleton<IConversationResyncHost>(sp => new ConversationResyncOwner(
                sp.GetRequiredService<StartupMaintenanceHost>(),
                () => (sp.GetRequiredService<ConnectionSlot<IWireConnection>>().Current as SocketBridge)
                    ?.ResyncAppStateReportingAllAsync()));
            services.AddSingleton<IHistorySyncHost>(
                sp => sp.GetRequiredService<HistoryCatchUpHost>());
            services.AddSingleton<IHistoryCatchUpHost>(
                sp => sp.GetRequiredService<HistoryCatchUpHost>());
            services.AddSingleton(sp => new HistoryThumbnailMaterializer(sp.GetRequiredService<MediaCacheService>()));
            services.AddSingleton<IStatusThumbnailMaterializer>(sp => sp.GetRequiredService<HistoryThumbnailMaterializer>());
            services.AddSingleton<IHistoryMessageThumbnailMaterializer>(sp => sp.GetRequiredService<HistoryThumbnailMaterializer>());
            services.AddSingleton(sp => new HistoryFacade(
                sp.GetRequiredService<AppSessionProvider>(),
                () => sp.GetRequiredService<IConnectionService>(),
                () => sp.GetRequiredService<IMessageWireIngress>(),
                sp.GetRequiredService<IConversationResyncHost>(),
                sp.GetRequiredService<IHistorySyncHost>(),
                sp.GetRequiredService<IHistoryCatchUpHost>(),
                sp.GetRequiredService<IConnectionSoftReconnect>(),
                sp.GetRequiredService<HistoryCatchUpContinuation>(),
                sp.GetRequiredService<IJidAliasPersistence>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<IHistoryOnDemandSocket>(),
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<ISyncLoadMode>(),
                sp.GetRequiredService<IHistorySyncTuning>(),
                sp.GetRequiredService<IHistoryChatPreviewStore>(),
                sp.GetRequiredService<IHistoryMigrationStore>(),
                sp.GetRequiredService<IHistoryMessageStore>(),
                sp.GetRequiredService<IHistoryStatusStore>(),
                sp.GetRequiredService<INotificationService>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<IDisplayKeepAwakeService>(),
                sp.GetRequiredService<ChatListInitialPaintGate>(),
                sp.GetRequiredService<IAppVisibility>(),
                sp.GetRequiredService<IHistoryMessageThumbnailMaterializer>(),
                sp.GetRequiredService<IStatusThumbnailMaterializer>(),
                sp.GetRequiredService<ILidMappingDiskPersistGate>(),
                () => sp.GetService<IChatService>(),
                sp.GetRequiredService<IMediaQualityTuning>()));
            services.AddSingleton<IHistoryService>(sp => sp.GetRequiredService<HistoryFacade>());
            services.AddSingleton<IHistoryWireIngress>(sp => sp.GetRequiredService<HistoryFacade>());

            services.AddSingleton<IStatusWireActions>(sp => new BridgeStatusWireActions(
                LiveSocket(sp)));
            services.AddSingleton(sp => new StatusFacade(
                sp.GetRequiredService<IHistoryStatusStore>(),
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<IMessageService>(),
                sp.GetRequiredService<IStatusThumbnailMaterializer>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<IStatusWireActions>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IMediaCache>()));
            services.AddSingleton<IStatusService>(sp => sp.GetRequiredService<StatusFacade>());
            services.AddSingleton<IStatusWireIngress>(sp => sp.GetRequiredService<StatusFacade>());

            services.AddSingleton<IMediaDownloadHost>(sp => new QuietMediaMessagePersist(
                sp.GetRequiredService<IOutgoingMessageHost>()));
            // The save debounce stays on the client until its shutdown path moves (phase 4);
            // façades reach it only through this port.
            services.AddSingleton<IChatCatalogPersistence>(
                sp => sp.GetRequiredService<ChatCatalogPersistenceHost>());
            services.AddSingleton<IChatIdentityPersistence>(sp => new ChatIdentityPersistence(
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<IHistoryChatPreviewStore>(),
                sp.GetRequiredService<AttachedUiDispatcher>()));
            services.AddSingleton<IDeferredAvatarResolution>(sp =>
            {
                IEnrichmentTuning tuning = sp.GetRequiredService<IEnrichmentTuning>();
                return new DeferredAvatarResolution(
                    () => sp.GetRequiredService<IContactService>(),
                    () => tuning.DeferredAvatarRetryDelay,
                    () => tuning.DeferredAvatarMaxRetries);
            });
            services.AddSingleton<IBackgroundResolutionGate>(sp => new BackgroundResolutionGateOwner(
                sp.GetRequiredService<StartupQuietWaits>(),
                sp.GetRequiredService<ConnectionSlot<IWireConnection>>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton<IConnectionSoftReconnectHost>(sp => new SoftReconnectHostOwner(
                sp.GetRequiredService<ReconnectHost>().Coordinator,
                sp.GetRequiredService<HistoryCatchUpHost>()));
            services.AddSingleton<IConnectionLifecycleHost>(
                sp => sp.GetRequiredService<ConnectionLifecycleHost>());
            services.AddSingleton<IConnectionEnsureHost>(
                sp => sp.GetRequiredService<ConnectionHost>());
            services.AddSingleton<IConnectionResumeHost>(
                sp => sp.GetRequiredService<ConnectionResumeHost>());
            services.AddSingleton<IConnectionBrokerTransferHost>(
                sp => sp.GetRequiredService<ConnectionBrokerTransferHost>());
            services.AddSingleton<IConnectionEventSource>(
                sp => sp.GetRequiredService<ConnectionEventHub>());
            services.AddSingleton<IConnectionSessionHost>(
                sp => sp.GetRequiredService<ConnectionHost>());
            services.AddSingleton<IUsyncAliasHost>(sp => new UsyncAliasHost(
                sp.GetRequiredService<UsyncAliasFiling>(),
                sp.GetRequiredService<ISocketAliasRegistrar>()));
            services.AddSingleton<IStartupUiHost>(sp => sp.GetRequiredService<StartupMaintenanceHost>());
            services.AddSingleton<IForgetChatStorageHost>(sp => new ForgetChatStorageHost(
                sp.GetRequiredService<IHistoryChatPreviewStore>(),
                sp.GetRequiredService<IHistoryMessageStore>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<AttachedUiDispatcher>()));
            services.AddSingleton<IAppStateLocalHost>(sp => new AppStateLocalHost(
                sp.GetRequiredService<IForgetChatStorageHost>()));
            services.AddSingleton<IEncryptedMediaDownloader>(_ => new HttpEncryptedMediaDownloader(
                new DelegateSocketLog(line => Diag.W("[Media] " + line))));
            services.AddSingleton(sp => new MediaDownloadGate(
                () => sp.GetRequiredService<ISystemInfoProvider>().IsMobile()));
            // SocketBridge is owned by ConnectionHost (rebuilt on reconnect), not a DI singleton.
            services.AddSingleton<IMediaSocketDownload>(sp => new BaileysMediaDownload(
                () =>
                {
                    var bridge = sp.GetRequiredService<ConnectionHost>().Socket as SocketBridge;
                    return bridge != null ? bridge.TryGetMediaModule() : null;
                }));
            services.AddSingleton<IMediaAvailability>(sp => new MediaAvailability(
                sp.GetRequiredService<IConnectionService>(),
                sp.GetRequiredService<IMediaDownloadHost>(),
                sp.GetRequiredService<AppSessionProvider>(),
                () => sp.GetRequiredService<IMessageService>(),
                sp.GetRequiredService<IEncryptedMediaDownloader>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IMediaCache>(),
                sp.GetRequiredService<MediaDerivationService>(),
                sp.GetRequiredService<MediaDownloadGate>(),
                sp.GetRequiredService<IChatCatalogPersistence>(),
                sp.GetRequiredService<ISessionLogger>(),
                sp.GetRequiredService<IMediaSocketDownload>()));
            services.AddSingleton<IMessageWireActions>(sp => new BridgeMessageWireActions(
                LiveSocket(sp)));
            services.AddSingleton<IOutgoingReceiptHost>(sp => new OutgoingReceiptHost(
                sp.GetRequiredService<JidAliasTable>(),
                SlotBridge(sp)));
            services.AddSingleton<IBoundMutationGate>(sp => new UiBoundMutationGate(sp.GetRequiredService<AttachedUiDispatcher>()));
            services.AddSingleton(sp => sp.GetRequiredService<ChatCatalogPersistenceHost>().OfflineReplayFlush);
            services.AddSingleton<IPendingMessageFlushHost>(
                sp => sp.GetRequiredService<OfflineReplayFlush>());
            services.AddSingleton<IMessageService>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IMessageWireIngress>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IMessageTextIo>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IMessageMediaIo>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IMessageReactIo>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IMessagePinIo>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IMessageDeleteIo>(sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton(sp => new MessageFacade(
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<IChatMessagePayloadMapper>(),
                sp.GetRequiredService<IReactionPayloadMapper>(),
                sp.GetRequiredService<IHistoryWireIngress>(),
                sp.GetRequiredService<IHistoryMessageStore>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<INotificationService>(),
                sp.GetRequiredService<IOutgoingMessageHost>(),
                sp.GetRequiredService<ILiveMessagePersist>(),
                sp.GetRequiredService<IMediaCache>(),
                sp.GetRequiredService<IMediaAvailability>(),
                sp.GetRequiredService<IChatCatalogPersistence>(),
                sp.GetRequiredService<IMessageWireActions>(),
                sp.GetRequiredService<IOutgoingReceiptHost>(),
                sp.GetRequiredService<IBoundMutationGate>(),
                sp.GetRequiredService<IPendingMessageFlushHost>(),
                sp.GetRequiredService<PendingMessageQueue>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<ActiveChat>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<PendingMessageState>(),
                sp.GetRequiredService<IPlaceholderResendSocket>(),
                sp.GetRequiredService<IIncomingMessageEnqueueHost>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                () => sp.GetRequiredService<IChatService>(),
                () => sp.GetRequiredService<IContactService>(),
                () => sp.GetRequiredService<IStatusWireIngress>(),
                () => sp.GetRequiredService<IGroupService>(),
                () => sp.GetRequiredService<IConnectionService>(),
                sp.GetRequiredService<IOfflineReplayHost>(),
                sp.GetRequiredService<SelfProfileState>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<IAppVisibility>(),
                () => sp.GetRequiredService<UwpSessionProvider>().Bridge?.IsAwaitingInitialSync ?? false,
                sp.GetRequiredService<IChatStore>(),
                sp.GetService<IStringResources>(),
                sp.GetRequiredService<ISystemInfoProvider>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<IGroupNaming>(),
                sp.GetRequiredService<ICallLogService>(),
                sp.GetRequiredService<HeldStatusPersist>(),
                sp.GetRequiredService<ISyncLoadMode>(),
                () => sp.GetRequiredService<ICallService>(),
                sp.GetRequiredService<IMediaQualityTuning>(),
                sp.GetRequiredService<IConnectionEventSource>()));
            // AttachedUiDispatcher (not IDispatcher/DispatcherService): PropertyChanged from the
            // incoming pump must marshal onto the live frame dispatcher, or IsRevoked/HasReactions
            // bindings throw RPC_E_WRONG_THREAD on Mobile.
            services.AddSingleton<IGifPlaybackCoordinator>(sp => new GifPlaybackCoordinator(
                sp.GetRequiredService<ISystemInfoProvider>().GetDeviceCategory()));
            services.AddSingleton<IChatMessageVmFactory>(sp => new ChatMessageVmFactory(
                sp.GetService<IStringResources>(),
                sp.GetService<IMessageService>(),
                sp.GetService<IDialogService>(),
                sp.GetService<IUriLauncher>(),
                sp.GetService<IFilePicker>(),
                sp.GetService<IAudioExportService>(),
                sp.GetService<ISessionLogger>(),
                sp.GetService<IRuntimeDiagnostics>(),
                sp.GetService<IHistoryMessageStore>(),
                sp.GetService<ICopyService>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<ISystemInfoProvider>().GetDeviceCategory(),
                sp.GetRequiredService<IGifPlaybackCoordinator>(),
                sp.GetService<IContactService>(),
                sp.GetService<IChatService>(),
                sp.GetService<IPersonStore>(),
                jid => sp.GetService<ShellViewModel>()?.QueueOpenChatFromActivation(
                    "chat=" + Uri.EscapeDataString(jid),
                    delayChatListUntilConversationReady: false)));
            services.AddSingleton<IChatDetailInfoViewModelFactory, ChatDetailInfoViewModelFactory>();
            services.AddSingleton<INewChatDialogViewModelFactory, NewChatDialogViewModelFactory>();
            services.AddSingleton<IGroupPreviewDialogViewModelFactory, GroupPreviewDialogViewModelFactory>();
            services.AddSingleton<IChatExportService, Unison.Core.Services.ChatExportService>();
            services.AddSingleton<ILocalContactsService, LocalContactsService>();

            services.AddSingleton<IAvatarFetchActions>(sp => sp.GetRequiredService<AvatarFetcher>());
            services.AddSingleton<IChatAvatarFetch>(sp => new ChatAvatarFetch(
                sp.GetRequiredService<IAvatarSocketProvider>(),
                sp.GetRequiredService<IGroupService>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IChatStateStore>(),
                () => sp.GetRequiredService<IContactService>(),
                sp.GetRequiredService<AvatarFetcher>(),
                sp.GetRequiredService<IAvatarCache>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IChatCatalogPersistence>()));
            services.AddSingleton<IContactBlockActions>(sp => new BridgeContactBlockActions(
                LiveSocket(sp)));
            services.AddSingleton<IContactService>(sp => new ContactFacade(
                sp.GetRequiredService<AppSessionProvider>(),
                sp.GetRequiredService<ILocalContactsService>(),
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<LidMappingStore>(),
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IUsyncGate>(),
                sp.GetRequiredService<IGroupService>(),
                sp.GetRequiredService<IAvatarFetchActions>(),
                sp.GetRequiredService<IChatAvatarFetch>(),
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<IAvatarCache>(),
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ChatStateStore>().PushNames,
                sp.GetRequiredService<ChatStateStore>().AddressBookNames,
                sp.GetRequiredService<ChatStateStore>().GroupSubjects,
                sp.GetRequiredService<ISelfMarkerNaming>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IChatCatalogPersistence>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<ContactDisplayNames>(),
                sp.GetRequiredService<ISyncLoadMode>(),
                sp.GetRequiredService<IEnrichmentTuning>(),
                sp.GetRequiredService<InitialSyncProgressState>(),
                sp.GetRequiredService<ChatNameRefresh>(),
                sp.GetRequiredService<ChatListAliasMerge>(),
                sp.GetRequiredService<IDeferredAvatarResolution>(),
                sp.GetRequiredService<IBackgroundResolutionGate>(),
                sp.GetRequiredService<IUsyncAliasHost>(),
                sp.GetRequiredService<IAppLifecycle>(),
                sp.GetRequiredService<ChatListDeduper>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<IJidAliasPersistence>(),
                sp.GetRequiredService<IChatIdentityPersistence>(),
                sp.GetRequiredService<IResolvedNameApplyHost>(),
                sp.GetRequiredService<ChatTimelineLoadPriorityGate>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<IContactBlockActions>(),
                uiHolds: sp.GetRequiredService<IUiWorkHolds>(),
                memory: sp.GetRequiredService<IAppMemoryInfo>()));
            services.AddSingleton<IJidAliasPersistence>(sp => new JidAliasPersistence(
                sp.GetRequiredService<JidAliasTable>(),
                sp.GetRequiredService<ISocketAliasRegistrar>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                () => sp.GetRequiredService<IContactService>()));
            services.AddSingleton<IResolvedNameApplyHost>(sp => new ResolvedNameApplyOwner(
                sp.GetRequiredService<ConnectionSlot<AuthState>>(),
                sp.GetRequiredService<SelfProfileState>(),
                sp.GetRequiredService<ISelfMarkerNaming>(),
                reason => sp.GetRequiredService<ConnectionSessionHost>().PersistAuthState.RunAsync(null, reason)));
            services.AddSingleton<IOfflineReplayHost>(sp => new OfflineReplayHostOwner(
                sp.GetRequiredService<ActiveChat>(),
                sp.GetRequiredService<IAppVisibility>(),
                sp.GetRequiredService<HistoryCatchUpHost>(),
                sp.GetRequiredService<ChatCatalogPersistenceHost>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                status => PublishConnectionUpdateDispatch.Run(sp.GetRequiredService<ConnectionHost>(), status)));
            services.AddSingleton<IPlaceholderResendSocket>(sp => new PlaceholderResendSocketOwner(SlotBridge(sp)));
            // After IMessageService: ChatFacade forgets repairs when a row is deleted/collapsed.
            services.AddSingleton<IMissingMessageChatHost>(
                sp => sp.GetRequiredService<MessageFacade>());
            services.AddSingleton<IChatAccountActions>(sp => new BridgeChatAccountActions(
                LiveSocket(sp)));
            services.AddSingleton<SessionTipAuthorCache>();
            services.AddSingleton(sp => new ChatFacade(
                sp.GetRequiredService<IChatAccountActions>(),
                sp.GetRequiredService<IAppStateLocalHost>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<ChatRowIndex>(),
                sp.GetRequiredService<ActiveChat>(),
                sp.GetRequiredService<IOfflineReplayHost>(),
                sp.GetRequiredService<IContactService>(),
                sp.GetRequiredService<INotificationService>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IChatCatalogPersistence>(),
                sp.GetRequiredService<IChatStore>(),
                sp.GetRequiredService<IShortcutService>(),
                sp.GetRequiredService<StoredChatPreviewRefresh>(),
                sp.GetRequiredService<ChatPreviewReconciler>(),
                sp.GetRequiredService<ChatListDeduper>(),
                sp.GetRequiredService<IChatIdentityPersistence>(),
                sp.GetRequiredService<ChatListAliasMerge>(),
                sp.GetRequiredService<ISelfMarkerNaming>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<IHistoryMessageStore>(),
                sp.GetRequiredService<IHistoryChatPreviewStore>(),
                sp.GetRequiredService<IMessageStore>(),
                sp.GetRequiredService<IMissingMessageChatHost>(),
                sp.GetRequiredService<HistoryOnDemandRegistry>(),
                sp.GetRequiredService<PendingMessageQueue>(),
                () => sp.GetRequiredService<IHistoryService>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<SessionTipAuthorCache>(),
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<IUiWorkHolds>(),
                () => sp.GetRequiredService<SyncWorkGate>().IsReplayDrainActive,
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<ISyncLoadMode>()));
            services.AddSingleton<IChatService>(sp => sp.GetRequiredService<ChatFacade>());
            services.AddSingleton<IChatFlagsIo>(sp => sp.GetRequiredService<ChatFacade>());
            // After IChatService: the projection persists resolved strip rows so cold start keeps names.
            // AttachedUiDispatcher (not IDispatcher/DispatcherService): same live frame as
            // GroupMetadataApply / ChatFacade so strip passes share the pump; DispatcherService
            // also ran inline on HasThreadAccess and stacked BeginSweep inside metadata hops.
            services.AddSingleton<IChatAuthorProjection>(sp => new ChatAuthorProjection(
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IContactService>(),
                sp.GetRequiredService<IChatService>(),
                timelinePriority: sp.GetRequiredService<ChatTimelineLoadPriorityGate>(),
                preferFrugalUi: () => sp.GetRequiredService<ISyncLoadMode>().PreferFrugal,
                sessionLog: sp.GetService<ISessionLogger>(),
                diagnostics: sp.GetService<IRuntimeDiagnostics>()));
            // The group apply and the roster restore live in Core and run from GroupFacade; they
            // label members and rows through the shared contact-name resolver.
            services.AddSingleton<IGroupNaming>(sp => new GroupNaming(
                sp.GetRequiredService<ContactDisplayNames>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<ISelfMarkerNaming>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<ChatStateStore>().GroupSubjects));
            services.AddSingleton<IGroupWireActions>(sp => new BridgeGroupWireActions(
                LiveSocket(sp)));
            services.AddSingleton<IGroupAvatarActions>(sp => sp.GetRequiredService<AvatarFetcher>());
            // One applier for GroupFacade and the receipt path (lazy Func on ConnectionHost).
            services.AddSingleton(sp =>
            {
                ISyncLoadMode loadMode = sp.GetRequiredService<ISyncLoadMode>();
                return new GroupMetadataApply(
                    sp.GetRequiredService<IGroupNaming>(),
                    sp.GetRequiredService<AttachedUiDispatcher>(),
                    sp.GetRequiredService<IChatCatalogPersistence>(),
                    sp.GetRequiredService<GroupRosterWriter>(),
                    sp.GetRequiredService<IJidResolver>(),
                    sp.GetRequiredService<IChatStateStore>(),
                    sp.GetRequiredService<ChatRowIndex>(),
                    sp.GetRequiredService<ChatStateStore>().GroupSubjects,
                    utcNow: null,
                    timelinePriority: sp.GetRequiredService<ChatTimelineLoadPriorityGate>(),
                    rosterBuildChunkSize: sp.GetRequiredService<IEnrichmentTuning>().GroupRosterBuildChunkSize,
                    rosterIndex: sp.GetRequiredService<GroupRosterIndex>(),
                    preferFrugalUi: () => loadMode.PreferFrugal,
                    chatStore: sp.GetRequiredService<IChatStore>());
            });
            services.AddSingleton(sp => new GroupRosterWriter(
                sp.GetRequiredService<IGroupRosterStore>(),
                sp.GetRequiredService<IPersonStore>()));
            // Members land one by one from events; the full list only when @ / Members asks.
            // Low: longer debounce so RoleChange storms (busy groups after days offline)
            // coalesce into fewer low-priority UI flushes instead of hopping every 250ms.
            services.AddSingleton(sp =>
            {
                TimeSpan? flushDebounce = sp.GetRequiredService<IEnrichmentTuning>().GroupRosterFlushDebounce;
                return new GroupRosterDemand(
                    sp.GetRequiredService<GroupRosterIndex>(),
                    sp.GetRequiredService<AttachedUiDispatcher>(),
                    sp.GetRequiredService<IJidResolver>(),
                    sp.GetRequiredService<IChatStateStore>(),
                    sp.GetRequiredService<ChatRowIndex>(),
                    sp.GetRequiredService<IGroupNaming>(),
                    sp.GetRequiredService<IGroupRosterStore>(),
                    sp.GetRequiredService<GroupRosterWriter>(),
                    sp.GetRequiredService<ChatTimelineLoadPriorityGate>(),
                    sp.GetRequiredService<IRuntimeDiagnostics>(),
                    flushDebounce: flushDebounce);
            });
            services.AddSingleton<IGroupService>(sp => new GroupFacade(
                sp.GetRequiredService<IGroupWireActions>(),
                sp.GetRequiredService<IGroupNaming>(),
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<IJidResolver>(),
                () => sp.GetRequiredService<IContactService>(),
                sp.GetRequiredService<IPersonStore>(),
                sp.GetRequiredService<GroupMetadataApply>(),
                sp.GetRequiredService<GroupRosterDemand>(),
                sp.GetRequiredService<IGroupAvatarActions>(),
                sp.GetRequiredService<IUsyncGate>(),
                sp.GetRequiredService<SyncStatusChannel>(),
                sp.GetRequiredService<SyncWorkGate>(),
                sp.GetRequiredService<IEnrichmentTuning>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IChatCatalogPersistence>(),
                sp.GetRequiredService<ChatNameRefresh>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<IAppVisibility>(),
                sp.GetRequiredService<IProfilePictureEncoder>(),
                new GroupSelfRoleRestore(
                    sp.GetRequiredService<IGroupRosterStore>(),
                    sp.GetRequiredService<IJidResolver>(),
                    sp.GetRequiredService<AttachedUiDispatcher>()),
                uiHolds: sp.GetRequiredService<IUiWorkHolds>()));
            services.AddSingleton<IProfilePictureEncoder, ProfilePictureEncoder>();
            services.AddSingleton<IChannelWireActions>(sp => new BridgeChannelWireActions(
                LiveSocket(sp)));
            services.AddSingleton<IChannelService>(sp => new ChannelFacade(
                sp.GetRequiredService<IChannelWireActions>(),
                sp.GetRequiredService<AttachedUiDispatcher>(),
                sp.GetRequiredService<IChatStore>(),
                sp.GetRequiredService<IProfilePictureEncoder>()));
            services.AddSingleton<ILiveTilesService>(_ => LiveTilesService.Instance);
            services.AddSingleton<IShortcutService, ShortcutService>();
            services.AddSingleton<INotificationService>(sp =>
            {
                var notifications = NotificationService.Instance;
                notifications.AttachLiveTiles(sp.GetRequiredService<ILiveTilesService>());
                notifications.AttachShortcuts(sp.GetRequiredService<IShortcutService>());
                notifications.AttachDesktopTray(sp.GetRequiredService<IDesktopTrayHost>());
                return notifications;
            });
            services.AddSingleton<IRuntimeDiagnostics>(_ => RuntimeDiagnosticsService.Instance);
            services.AddSingleton<ChatOpenMetadataProbe>();
            services.AddSingleton<ISocketBrokerService>(_ => SocketBrokerCoordinator.Instance);
            services.AddSingleton<IPeriodicCatchUpOnWake, PeriodicCatchUpOnWakeService>();

            services.AddSingleton<IBackgroundAccessService, BackgroundAccessService>();
            services.AddSingleton<IAppLifecycle, AppLifecycleService>();
            services.AddSingleton<IAppVisibility, AppVisibilityService>();
            services.AddSingleton<IBackgroundAccessPrompt, BackgroundAccessPrompt>();
            services.AddSingleton<IUriLauncher, UriLauncherService>();
            services.AddSingleton<ICopyService, CopyService>();
            services.AddSingleton<IFilePicker, FilePickerService>();
            services.AddSingleton<IContactCardPicker, ContactCardPickerService>();
            services.AddSingleton<IStickerPicker, StickerPickerService>();
            services.AddSingleton<ILocationPicker, LocationPickerService>();
            services.AddSingleton<ICameraPickService, Unison.Core.Services.CameraPickService>();
            services.AddSingleton<IAudioExportService, AudioExportService>();
            services.AddSingleton<IShareService, ShareService>();
            services.AddSingleton<ShareTargetSession>();
            services.AddSingleton<IShareTargetSession>(sp => sp.GetRequiredService<ShareTargetSession>());
            services.AddSingleton<IAudioRecordingService, AudioRecordingService>();
            services.AddSingleton<IUiSoundService, UiSoundService>();
            services.AddSingleton<IVoicePlaybackRoutingService, VoicePlaybackRoutingService>();
            services.AddSingleton<IChatAudioPlaybackService, ChatAudioPlaybackService>();
            services.AddSingleton<IReactionPayloadMapper, ReactionPayloadMapper>();
            services.AddSingleton<IReactionMapper>(sp => sp.GetRequiredService<IReactionPayloadMapper>());
            services.AddSingleton<IChatMessagePayloadMapper, ChatMessageMapper>();
            services.AddSingleton<IChatMessageMapper>(sp => sp.GetRequiredService<IChatMessagePayloadMapper>());
            services.AddSingleton<IStringResources, StringResourcesService>();
            services.AddSingleton<ConnectionFacade>(sp => new ConnectionFacade(
                sp.GetRequiredService<ILocalSettings>(),
                sp.GetRequiredService<INotificationService>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<AppSessionProvider>(),
                sp.GetRequiredService<ILocalContactsService>(),
                sp.GetRequiredService<IShortcutService>(),
                sp.GetRequiredService<ILiveTilesService>(),
                sp.GetRequiredService<IShellThemeService>(),
                sp.GetRequiredService<IStartupUiHost>(),
                sp.GetRequiredService<INetworkAccess>(),
                sp.GetRequiredService<IConnectionEnsureHost>(),
                sp.GetRequiredService<IConnectionResumeHost>(),
                sp.GetRequiredService<IConnectionBrokerTransferHost>(),
                sp.GetRequiredService<IConnectionSoftReconnectHost>(),
                sp.GetRequiredService<IConnectionLifecycleHost>(),
                sp.GetRequiredService<IConnectionEventSource>(),
                sp.GetRequiredService<IConnectionSessionHost>(),
                sp.GetRequiredService<IRuntimeDiagnostics>(),
                sp.GetRequiredService<ICallService>()));
            services.AddSingleton<IConnectionService>(sp => sp.GetRequiredService<ConnectionFacade>());
            services.AddSingleton<IConnectionSoftReconnect>(sp => sp.GetRequiredService<ConnectionFacade>());
            services.AddSingleton<ISystemInfoProvider, SystemInfoProvider>();
            services.AddSingleton<IStatusBarService, StatusBarService>();
            services.AddSingleton<ILocationKeepAliveService, LocationKeepAliveService>();
            services.AddSingleton<IStartupLaunchService, StartupLaunchService>();
            services.AddSingleton<DesktopTrayHost>();
            services.AddSingleton<IDesktopTrayHost>(sp => sp.GetRequiredService<DesktopTrayHost>());
            services.AddSingleton<IAppLanguageService, AppLanguageService>();

            // Validation harness for the Unison.Socket rewrite. Reachable only from the debug
            // pane and runs on throwaway credentials, so it cannot affect the signed-in session.
            services.AddSingleton<ISocketSliceProbe, SocketSliceProbe>();

            // Read side of diagnostics, for the debug pane only. Code that merely records events
            // keeps injecting ISessionLogger / IRuntimeDiagnostics directly.
            services.AddSingleton<IDiagnosticsConsole, DiagnosticsConsole>();

            services.AddTransient<LoginViewModel>();
            services.AddTransient<StartViewModel>();
            // AttachedUiDispatcher as IUrgentDispatcher: create-busy dismiss must beat Normal
            // ContactFacade name-batch hops (DispatcherService alone has no High priority).
            services.AddSingleton(sp => new NewConversationViewModel(
                sp.GetRequiredService<IChatStateStore>(),
                sp.GetRequiredService<IContactService>(),
                sp.GetRequiredService<IChatService>(),
                sp.GetRequiredService<IProfileService>(),
                sp.GetRequiredService<IJidResolver>(),
                sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<INewChatDialogViewModelFactory>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetRequiredService<IDispatcher>(),
                sp.GetService<ILocalContactsService>(),
                sp.GetService<IFilePicker>(),
                sp.GetService<IGroupService>(),
                sp.GetService<INotificationService>(),
                sp.GetService<IChannelService>(),
                sp.GetRequiredService<AttachedUiDispatcher>()));
            services.AddSingleton<ShellViewModel>();
            services.AddSingleton<IForwardMessagePicker>(sp =>
                sp.GetRequiredService<ShellViewModel>());
            services.AddSingleton(sp => new CallScreenUiHop(sp.GetRequiredService<IDispatcher>()));
            services.AddSingleton(sp => new CallScreenViewModel(
                sp.GetRequiredService<Unison.Core.Contracts.WhatsApp.ICallService>(),
                sp.GetRequiredService<ChatStateStore>(),
                sp.GetRequiredService<CallScreenUiHop>(),
                sp.GetRequiredService<IStringResources>(),
                sp.GetService<IContactService>(),
                sp.GetService<IVoicePlaybackRoutingService>(),
                utcNow: null,
                jids: sp.GetService<IJidResolver>(),
                sounds: sp.GetService<IUiSoundService>()));
            services.AddSingleton<ICallScreenPresenter>(sp => new CallScreenPresenter(
                sp.GetRequiredService<CallScreenViewModel>(),
                jid => sp.GetRequiredService<ShellViewModel>().QueueOpenChatFromActivation(
                    "chat=" + Uri.EscapeDataString(jid),
                    delayChatListUntilConversationReady: false),
                sp.GetRequiredService<ISystemInfoProvider>(),
                sp.GetRequiredService<ICallService>(),
                sp.GetRequiredService<CallScreenUiHop>(),
                sp.GetRequiredService<Unison.Uwp.Services.Calls.UwpCallVideoRenderer>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddSingleton<IVoipSystemCallHost, UwpVoipSystemCallHost>();
            services.AddSingleton(sp => new VoipIncomingCallWakeBridge(
                sp.GetRequiredService<ICallService>(),
                sp.GetRequiredService<IVoipSystemCallHost>(),
                sp.GetRequiredService<IAppVisibility>(),
                call =>
                {
                    if (call == null)
                    {
                        return null;
                    }

                    IJidResolver jids = sp.GetService<IJidResolver>();
                    string phoneLookup = CallPeerPhone.PreferPhoneJid(call.PeerJid, jids);
                    ChatStateStore chats = sp.GetRequiredService<ChatStateStore>();
                    ChatItem chat = chats.FindChat(call.PeerJid) ?? chats.FindChat(phoneLookup);
                    if (CallPeerPhone.IsUsableDisplayName(chat?.Name, call.PeerJid))
                    {
                        return chat.Name;
                    }

                    IContactService contacts = sp.GetService<IContactService>();
                    string resolved = contacts?.ResolveDisplayName(call.PeerJid, "voip-wake");
                    if (CallPeerPhone.IsUsableDisplayName(resolved, call.PeerJid))
                    {
                        return resolved;
                    }

                    if (!string.Equals(phoneLookup, call.PeerJid, StringComparison.OrdinalIgnoreCase))
                    {
                        resolved = contacts?.ResolveDisplayName(phoneLookup, "voip-wake");
                        if (CallPeerPhone.IsUsableDisplayName(resolved, phoneLookup))
                        {
                            return resolved;
                        }
                    }

                    return null;
                },
                callId => UwpVoipSystemCallHost.ActivateAppForAnswerAsync(callId),
                ensureProcessKeepAlive: () =>
                    sp.GetRequiredService<ILocationKeepAliveService>().ApplyConfigAsync(),
                resolveContactNumber: call =>
                {
                    if (call == null)
                    {
                        return null;
                    }

                    string digits = CallPeerPhone.TryResolveDigits(
                        call.PeerJid,
                        sp.GetService<IJidResolver>(),
                        sp.GetService<IContactService>());
                    return CallPeerPhone.FormatDisplayLine(digits);
                }));
            services.AddSingleton<IAppActivationRouter>(sp => new AppActivationRouter(
                sp.GetRequiredService<ShellViewModel>(),
                sp.GetRequiredService<IChatService>(),
                sp.GetRequiredService<IRuntimeDiagnostics>()));
            services.AddTransient<ChatListViewModel>();
            services.AddTransient<FavoritesViewModel>();
            services.AddTransient<CallsViewModel>();
            services.AddTransient<ChatDetailViewModel>();
            services.AddTransient<StatusComposerViewModel>();
            services.AddTransient<StatusListViewModel>();
            services.AddTransient<StatusDetailViewModel>();
            services.AddTransient<DebugViewModel>();
            services.AddTransient<ProfileViewModel>();
            services.AddTransient<NewChatDialogViewModel>();
            services.AddTransient<MessageReactionsViewModel>();
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<LegacySettingsViewModel>();

            Services = services.BuildServiceProvider(validateScopes: true);
            var runtimeDiagnostics = Services.GetRequiredService<IRuntimeDiagnostics>();
            Services.GetRequiredService<ConnectionHost>();
            _ = Services.GetRequiredService<CatalogStoreWarmup>().StartAsync();
            // Subscribes to ActiveChat.Changed in its ctor; must exist before the first chat opens.
            Services.GetRequiredService<ActiveChatCacheSideEffects>();
            // The root frame was built on the UI thread, so its dispatcher is the one the client
            // has to marshal onto. Done here rather than from a page's Loaded so the client is
            // never without one: whichever surface happens to come up first, the container is
            // already built by then.
            Services.GetRequiredService<AttachedUiDispatcher>().Attach(rootFrame?.Dispatcher);
            Services.GetRequiredService<UiStallWatchdog>().Start(rootFrame?.Dispatcher);
            // Message/Chat/Contact façades resolve lazily via Func in the ConnectionHost ctor.
            // ConnectionFacade hooks IConnectionEventSource in its ctor (same ConnectionHost).
            Services.GetRequiredService<IConnectionService>();
            // The remaining facades subscribe to client events in their constructors, and they can
            // only hear what they were around for. Build them now rather than when a screen first asks.
            Services.GetRequiredService<IGroupService>();
            Services.GetRequiredService<IProfileService>();
            Services.GetRequiredService<IHistoryService>();
            Services.GetRequiredService<IStatusService>();
            // Display keep-awake is owned by HistoryFacade Hold/Release (constructed above).
            // Rewrites group author strips as names resolve, list open or not.
            Services.GetRequiredService<IChatAuthorProjection>().Start();
            // Call Recents survive process restarts (unison.db call_log).
            _ = Services.GetRequiredService<ICallLogService>().InitializeAsync();
            Services.GetRequiredService<ICallScreenPresenter>().Start();
            Services.GetRequiredService<VoipIncomingCallWakeBridge>().Start();
            // Spike C: drain TimeTrigger pending flag when the socket comes up.
            Services.GetRequiredService<IPeriodicCatchUpOnWake>().Start();
#if DEBUG
            Services.GetRequiredService<IDebugSendService>().Start();
#endif
            RuntimeDiagnosticsService.Instance.AttachSnapshotSource(Services.GetRequiredService<IRuntimeSnapshotSource>());

            // Seed LocalSettings WaWebClientVersion with the pinned embedded version. The
            // Baileys refresh stays off: its 2.3000.1057620564 breaks the prekey fetch (400).
            IWaWebClientVersionService waWebVersion =
                Services.GetRequiredService<IWaWebClientVersionService>();
            waWebVersion.ResolveForConnect();
        }

        /// <summary>
        /// Invoked when the application is launched normally by the end user.
        /// </summary>
        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            RuntimeDiagnosticsService.Instance.Write(
                "lifecycle",
                "launched",
                "prelaunch=" + e.PrelaunchActivated + "; previousState=" + e.PreviousExecutionState);
            RuntimeDiagnosticsService.Instance.StartHealthSampling();
            TouchForegroundAliveHeartbeat();
            NotificationService.Instance.Initialize();
            LiveTilesService.Instance.Initialize();
            EnsureWindowVisibilityTracking();
            EnsureTitleBarHook();
            EnsureStatusBarOrientationHook();

            Frame rootFrame = EnsureRootFrame();

            // PrimaryLanguageOverride from LocalSettings (ctor also applies early for x:Uid).
            ReloadLanguageFromSettings();

            ApplyShellThemeFromSettings();

            ApplyTimeFormatFromSettings();

            _ = ApplyLocationKeepAliveConfigAsync();

            if (e.PrelaunchActivated)
            {
                return;
            }

            // Title bar colors require an activated view; apply at window bootstrap
            // (and again on the next dispatcher turns — the OS can reset caption chrome).
            Window.Current.Activate();
            ApplyWindowChromeBootstrap();
            // FullTrustProcessLauncher after Activate — launching before the view is up
            // surfaces as winrt::hresult_error / UnauthorizedAccessException in the debugger.
            StartDesktopTray();

            // Classic: empty frame → Boot once. Warm process keeps current page (Login/Shell).
            // Do not remount Boot/Login for language — Mobile Exit + cold start handles that.
            if (rootFrame.Content == null)
            {
                var launchArguments = e.Arguments;
                _ = rootFrame.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    NavigateRootToBoot(launchArguments);
                });
                return;
            }

            HandleActivationArguments(e.Arguments, e.PreviousExecutionState);
        }

        protected override void OnActivated(IActivatedEventArgs args)
        {
            RuntimeDiagnosticsService.Instance.Write(
                "lifecycle",
                "activated",
                "kind=" + (args == null ? "<null>" : args.Kind.ToString()) +
                "; previousState=" + (args == null ? "<null>" : args.PreviousExecutionState.ToString()));
            RuntimeDiagnosticsService.Instance.StartHealthSampling();
            if (args is ProtocolActivatedEventArgs protocolArgs)
            {
                string scheme = protocolArgs.Uri?.Scheme;
                if (string.Equals(scheme, UwpVoipSystemCallHost.SystemProtocolScheme, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(scheme, UwpVoipSystemCallHost.ProtocolScheme, StringComparison.OrdinalIgnoreCase))
                {
                    // ms-voip-call (system / Unigram) or unison-call:answer — foreground call UI.
                    RuntimeDiagnosticsService.Instance.Write(
                        "call",
                        "protocol-activated",
                        "scheme=" + scheme + "; uri=" + (protocolArgs.Uri?.OriginalString ?? string.Empty));
                    NotificationService.Instance.Initialize();
                    LiveTilesService.Instance.Initialize();
                    EnsureWindowVisibilityTracking();
                    ActivateWithRouter(args.PreviousExecutionState, null, null);
                    try
                    {
                        Window.Current?.Activate();
                    }
                    catch
                    {
                    }

                    return;
                }

                if (string.Equals(scheme, PeopleProfileScheme, StringComparison.OrdinalIgnoreCase))
                {
                    // People "Open profile": ms-contact-profile:?ContactRemoteIds=…
                    string peopleRemoteId = null;
                    ActivateWithRouter(
                        args.PreviousExecutionState,
                        router =>
                        {
                            peopleRemoteId = router.TryReadPeopleRemoteId(protocolArgs.Uri?.Query);
                            return router.BuildPeopleLaunchArguments(peopleRemoteId, openProfile: true);
                        },
                        (router, _) => router.RoutePeopleProfile(
                            peopleRemoteId,
                            WasAppAlreadyOpen(args.PreviousExecutionState)));
                    return;
                }

                if (string.Equals(scheme, PeopleMessageScheme, StringComparison.OrdinalIgnoreCase))
                {
                    // People "Message": ms-ipmessaging:?ContactRemoteIds=…
                    string peopleRemoteId = null;
                    ActivateWithRouter(
                        args.PreviousExecutionState,
                        router =>
                        {
                            peopleRemoteId = router.TryReadPeopleRemoteId(protocolArgs.Uri?.Query);
                            return router.BuildPeopleLaunchArguments(peopleRemoteId, openProfile: false);
                        },
                        (router, _) => router.RoutePeopleMessage(
                            peopleRemoteId,
                            WasAppAlreadyOpen(args.PreviousExecutionState)));
                    return;
                }
            }

            if (args != null && args.Kind == ActivationKind.ContactPanel)
            {
                var contactArgs = args as ContactPanelActivatedEventArgs;
                string remoteId = contactArgs?.Contact?.RemoteId;
                ActivateWithRouter(
                    args.PreviousExecutionState,
                    router => router.BuildPeopleLaunchArguments(remoteId, openProfile: true),
                    (router, _) => router.RouteContactPanel(
                        remoteId,
                        WasAppAlreadyOpen(args.PreviousExecutionState)));
                return;
            }

            if (args != null && args.Kind == ActivationKind.ToastNotification)
            {
                NotificationService.Instance.Initialize();
                LiveTilesService.Instance.Initialize();
                EnsureWindowVisibilityTracking();

                var toastArgs = args as ToastNotificationActivatedEventArgs;
                string toastArgument = toastArgs?.Argument ?? string.Empty;

                RuntimeDiagnosticsService.Instance.Write(
                    "lifecycle",
                    "toast-activated",
                    "argLength=" + toastArgument.Length +
                    "; hasChat=" + (toastArgument.IndexOf("chat=", StringComparison.OrdinalIgnoreCase) >= 0));

                ActivateWithRouter(
                    args.PreviousExecutionState,
                    _ => toastArgument,
                    (router, _) => router.RouteLaunchArguments(
                        toastArgument,
                        WasAppAlreadyOpen(args.PreviousExecutionState)));
                return;
            }

            if (args != null && args.Kind == ActivationKind.StartupTask)
            {
                // "Start with Windows": same boot as a tile launch, with no deep link.
                RuntimeDiagnosticsService.Instance.Write(
                    "lifecycle",
                    "startup-task",
                    "previousState=" + args.PreviousExecutionState);
                NotificationService.Instance.Initialize();
                LiveTilesService.Instance.Initialize();
                EnsureWindowVisibilityTracking();
                ReloadLanguageFromSettings();
                ApplyTimeFormatFromSettings();
                _ = ApplyLocationKeepAliveConfigAsync();
                ActivateWithRouter(args.PreviousExecutionState, null, null);
                StartDesktopTray();
                return;
            }

            base.OnActivated(args);
        }

        /// <summary>In-process app service: the desktop tray connecting (desktop package only).</summary>
        protected override void OnBackgroundActivated(BackgroundActivatedEventArgs args)
        {
            base.OnBackgroundActivated(args);
            if (Services?.GetService<DesktopTrayHost>()?.TryAttach(args?.TaskInstance) == true)
            {
                return;
            }

            RuntimeDiagnosticsService.Instance.Write(
                "lifecycle",
                "background-activated-unhandled",
                "trigger=" + (args?.TaskInstance?.TriggerDetails?.GetType().Name ?? "<null>"));
        }

        private bool _desktopTrayExitHooked;
        private bool _closeRequestedHooked;

        /// <summary>
        /// Desktop package: Unigram-shaped tray launch (<c>SystemTrayGroup</c>). Store/Mobile has
        /// no full-trust process — <see cref="IDesktopTrayHost.StartAsync"/> returns false.
        /// </summary>
        private void StartDesktopTray()
        {
            IDesktopTrayHost tray = Services?.GetService<IDesktopTrayHost>();
            if (tray == null || !tray.IsAvailable)
            {
                return;
            }

            if (!_desktopTrayExitHooked)
            {
                _desktopTrayExitHooked = true;
                CoreDispatcher dispatcher = Window.Current?.Dispatcher;
                tray.ExitRequested += (s, e) =>
                {
                    if (dispatcher == null)
                    {
                        Exit();
                        return;
                    }

                    _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, Exit);
                };
            }

            EnsureCloseToTrayHook(tray);
            _ = tray.StartAsync();
        }

        /// <summary>
        /// <c>rescap:confirmAppClose</c> (desktop package): cancel close and ask the tray stub
        /// to hide the ApplicationFrameWindow (close-to-tray). Process + socket stay alive.
        /// </summary>
        private void EnsureCloseToTrayHook(IDesktopTrayHost tray)
        {
            if (_closeRequestedHooked || tray == null || !tray.IsAvailable)
            {
                return;
            }

            if (!ApiInformation.IsTypePresent(
                    "Windows.UI.Core.Preview.SystemNavigationManagerPreview"))
            {
                return;
            }

            try
            {
                SystemNavigationManagerPreview.GetForCurrentView().CloseRequested += (s, e)
                    =>
                {
                    e.Handled = true;
                    tray.NotifyCloseRequested(TryGetCoreWindowHandle());
                    RuntimeDiagnosticsService.Instance.Write("desktop-tray", "close-to-tray");
                };
                _closeRequestedHooked = true;
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.Write(
                    "desktop-tray",
                    "close-hook-failed",
                    "reason=" + ex.GetType().Name);
            }
        }

        /// <summary>The bridge in the socket slot, read on every call: it is replaced on each reconnect.</summary>
        private static Func<SocketBridge> SlotBridge(IServiceProvider sp)
        {
            var slot = sp.GetRequiredService<ConnectionSlot<IWireConnection>>();
            return () => slot.Current as SocketBridge;
        }

        /// <summary>The live bridge when its session is up, read on every call: it is replaced on each reconnect.</summary>
        private static Func<SocketBridge> LiveSocket(IServiceProvider sp)
        {
            var provider = sp.GetRequiredService<BridgeSessionProvider>();
            return () => provider.Bridge;
        }

        /// <summary>
        /// Same gate as <see cref="VerboseLog.Write"/> (DEBUG + VerboseLog). That method cannot be
        /// bound to an Action because of [Conditional("DEBUG")]; null in Release.
        /// </summary>
        private static Action<string> CreateVerboseLog()
        {
#if DEBUG
            return line =>
            {
                if (VerboseLog.IsEnabled)
                {
                    System.Diagnostics.Debug.WriteLine(line);
                }
            };
#else
            return null;
#endif
        }

        /// <summary>CoreWindow hwnd for the tray stub (Win32 hide/show of the frame).</summary>
        private static long TryGetCoreWindowHandle()
        {
            try
            {
                CoreWindow core = Window.Current?.CoreWindow;
                if (core == null)
                {
                    return 0;
                }

                var interop = (ICoreWindowInterop)(object)core;
                return interop.WindowHandle.ToInt64();
            }
            catch
            {
                return 0;
            }
        }

        [ComImport]
        [System.Runtime.InteropServices.Guid("45D64A29-A63E-4CB6-B498-5781D298CB4F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICoreWindowInterop
        {
            IntPtr WindowHandle { get; }

            bool MessageHandled { set; }
        }

        protected override async void OnShareTargetActivated(ShareTargetActivatedEventArgs args)
        {
            ShareOperation operation = args?.ShareOperation;
            if (operation == null)
            {
                return;
            }

            bool appWasAlreadyOpen = WasAppAlreadyOpen(args.PreviousExecutionState);
            RuntimeDiagnosticsService.Instance.Write(
                "lifecycle",
                "share-target-activated",
                "previousState=" + args.PreviousExecutionState +
                "; warm=" + appWasAlreadyOpen);

            try
            {
                // Same window as Unigram on Mobile: the Share Target host IS the app
                // window. Warm (Running/Suspended) reuses Frame content; cold boots then
                // opens the picker on that host. Do not LaunchUriAsync / ReportCompleted
                // handoff — that dismisses the only window (splash→exit).
                // IShareTargetSession.Complete only after cancel / media apply / suspend —
                // never here during activation (would dismiss the Mobile share host).
                NotificationService.Instance.Initialize();
                LiveTilesService.Instance.Initialize();
                EnsureWindowVisibilityTracking();

                IncomingSharePayload payload = await ShareActivationMaterializer.MaterializeAsync(operation);
                try
                {
                    operation.ReportDataRetrieved();
                }
                catch
                {
                }

                if (payload == null || payload.IsEmpty)
                {
                    try
                    {
                        operation.ReportCompleted();
                    }
                    catch
                    {
                    }

                    return;
                }

                // Ensure DI before Bind so Complete() on cancel/apply/suspend can find the session.
                EnsureRootFrame();
                Services?.GetService<ShareTargetSession>()?.Bind(operation);

                ActivateWithRouter(
                    args.PreviousExecutionState,
                    _ => string.Empty,
                    (router, _) => router.RouteShare(payload));
            }
            catch (Exception ex)
            {
                try
                {
                    operation.ReportError(ex.Message);
                }
                catch
                {
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "lifecycle",
                    "share-target-fail",
                    ex.Message);
            }
        }

        private const string PeopleMessageScheme = "ms-ipmessaging";
        private const string PeopleProfileScheme = "ms-contact-profile";

        private static bool WasAppAlreadyOpen(ApplicationExecutionState previousExecutionState)
        {
            return previousExecutionState == ApplicationExecutionState.Running ||
                   previousExecutionState == ApplicationExecutionState.Suspended;
        }

        /// <summary>
        /// Host chrome + boot navigation, then deep-link routing via <see cref="IAppActivationRouter"/>.
        /// </summary>
        private void ActivateWithRouter(
            ApplicationExecutionState previousExecutionState,
            Func<IAppActivationRouter, string> resolveBootArguments,
            Action<IAppActivationRouter, string> route)
        {
            _ = previousExecutionState;
            Frame rootFrame = EnsureRootFrame();
            ApplyShellThemeFromSettings();
            ConfigureAppChrome();
            EnsureTitleBarHook();
            EnsureStatusBarOrientationHook();

            IAppActivationRouter router = Services?.GetService<IAppActivationRouter>();
            string navigateArgs = string.Empty;
            if (router != null && resolveBootArguments != null)
            {
                navigateArgs = resolveBootArguments(router) ?? string.Empty;
            }

            if (rootFrame.Content == null || !IsKnownRootContent(rootFrame.Content))
            {
                NavigateRootToBoot(navigateArgs);
            }

            if (router != null && route != null)
            {
                route(router, navigateArgs);
            }

            Window.Current.Activate();
            ApplyWindowChromeBootstrap();
        }

        /// <summary>Secondary tile / toast <c>chat=</c> or <c>profile=</c> deep link.</summary>
        private void HandleActivationArguments(
            string arguments,
            ApplicationExecutionState previousExecutionState)
        {
            Services?.GetService<IAppActivationRouter>()?.RouteLaunchArguments(
                arguments,
                WasAppAlreadyOpen(previousExecutionState));
        }

        /// <summary>Creates the root Frame and DI if needed.</summary>
        private Frame EnsureRootFrame()
        {
            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
            }

            if (Services == null)
            {
                ConfigureServices(rootFrame);
            }

            return rootFrame;
        }

        /// <summary>
        /// Entry route only — does not inspect session. BootView + ShellViewModel decide.
        /// </summary>
        private void NavigateRootToBoot(object parameter = null)
        {
            try
            {
                if (Services == null)
                {
                    EnsureRootFrame();
                }

                Services.GetRequiredService<INavigator>()
                    .NavigateAndClear(Unison.Core.Models.NavigationDestination.Boot, parameter);
            }
            catch (Exception ex)
            {
                LogStartupFailure("Navigator.Boot", ex);
                try
                {
                    var frame = Window.Current.Content as Frame;
                    frame?.Navigate(typeof(UI.Views.BootView), parameter);
                }
                catch (Exception fallbackEx)
                {
                    ShowStartupFailureFallback("Boot navigation failed", fallbackEx);
                }
            }
        }

        /// <summary>
        /// True when the root frame already hosts a normal entry surface. Toast / People
        /// activation must not remount Boot over a live shell — that replayed the intro
        /// and left WhatsApp Legacy on a black screen (Legacy AppShell is
        /// <c>ShellView</c>, not <see cref="MainView"/>).
        /// </summary>
        private bool IsKnownRootContent(object content)
        {
            if (content == null)
            {
                return false;
            }

            if (content is MainView
                || content is UI.Views.BootView
                || content is UI.Views.StartView
                || content is UI.Views.LoginView
                || content is Shell.WhatsAppLegacy.Views.ShellView)
            {
                return true;
            }

            // Future shells: whatever the active strategy maps AppShell to.
            try
            {
                IShellNavigationStrategy nav = Services?.GetService<IShellNavigationStrategy>();
                Type appShellPage = nav?.ResolveRootPage(NavigationDestination.AppShell);
                if (appShellPage != null && appShellPage.IsInstanceOfType(content))
                {
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        private void EnsureWindowVisibilityTracking()
        {
            if (_visibilityHooked || Window.Current?.CoreWindow == null)
            {
                return;
            }

            IsWindowVisible = Window.Current.CoreWindow.Visible;
            Window.Current.CoreWindow.VisibilityChanged += CoreWindow_VisibilityChanged;
            _visibilityHooked = true;
        }

        private void CoreWindow_VisibilityChanged(CoreWindow sender, VisibilityChangedEventArgs args)
        {
            IsWindowVisible = args.Visible;
            (Services?.GetService<IAppVisibility>() as AppVisibilityService)?.RaiseChanged();
            RuntimeDiagnosticsService.Instance.Write(
                "lifecycle",
                "visibility-changed",
                "visible=" + args.Visible);
            if (!args.Visible)
            {
                _windowWasHidden = true;
                return;
            }

            TouchForegroundAliveHeartbeat();

            // Do not start a second connection during the first visible event of a cold
            // launch. Only a window that was previously hidden represents a resume path.
            if (_windowWasHidden)
            {
                _windowWasHidden = false;
                _ = ResumeConnectionWhenVisibleAsync();
            }
        }

        private async System.Threading.Tasks.Task ResumeConnectionWhenVisibleAsync()
        {
            if (Interlocked.Exchange(ref _resumeDispatchRunning, 1) != 0)
            {
                return;
            }

            try
            {
                // Share Target cold start can raise visibility before DI/connection exist
                // (NRE → journal "visibility-reconnect-failed" then process dies).
                IConnectionService connection = App.GetConnectionService();
                if (connection == null)
                {
                    RuntimeDiagnosticsService.Instance.Write(
                        "lifecycle",
                        "visibility-reconnect-skipped",
                        "reason=connection-not-ready");
                    return;
                }

                await connection.ResumeAsync();
                await TryConsumePeriodicCatchUpPendingAsync();
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "lifecycle",
                    "visibility-reconnect-failed",
                    ex);
                System.Diagnostics.Debug.WriteLine($"[App] Visibility reconnect failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _resumeDispatchRunning, 0);
            }
        }

        /// <summary>
        /// Spike C: TimeTrigger may have left PeriodicCatchUpPending while the process was dead.
        /// </summary>
        private async System.Threading.Tasks.Task TryConsumePeriodicCatchUpPendingAsync()
        {
            try
            {
                IPeriodicCatchUpOnWake catchUp = Services?.GetService<IPeriodicCatchUpOnWake>();
                if (catchUp == null)
                {
                    return;
                }

                await catchUp.TryRunAsync();
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "periodic-catch-up",
                    "resume-consume-failed",
                    ex);
            }
        }

        /// <summary>Spike C2: tell the TimeTrigger this process still holds the in-process path.</summary>
        private static void TouchForegroundAliveHeartbeat()
        {
            try
            {
                ForegroundAliveHeartbeat.Touch(Helpers.LocalSettingsAccess.Current);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] TouchForegroundAlive: " + ex.Message);
            }
        }

        /// <summary>Full suspend / broker handoff — timer may start a silent connect path.</summary>
        private static void ClearForegroundAliveHeartbeat()
        {
            try
            {
                ForegroundAliveHeartbeat.Clear(Helpers.LocalSettingsAccess.Current);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] ClearForegroundAlive: " + ex.Message);
            }
        }

        /// <summary>
        /// Invoked when Navigation to a certain page fails
        /// </summary>
        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            LogStartupFailure($"NavigationFailed:{e.SourcePageType?.FullName}", e.Exception);
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        private void App_UnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            object rootContent = (Window.Current?.Content as Frame)?.Content;
            bool pastBoot = IsPastBoot(rootContent);
            RuntimeDiagnosticsService.Instance.RecordException(
                "runtime",
                "xaml-unhandled-exception",
                e.Exception,
                "phase=" + (pastBoot ? "runtime" : "boot")
                    + "; root=" + (rootContent?.GetType().Name ?? "-")
                    + "; message=" + e.Message);
            _ = RuntimeDiagnosticsService.Instance.FlushAsync("xaml-unhandled");
            LogStartupFailure("UnhandledException", e.Exception);

            // The startup screen replaces Window.Current.Content. Mid-session (e.g. a
            // LayoutCycleException while a chat timeline lays out) that detached the live
            // shell and left the last frame on screen with no working navigation.
            if (!pastBoot)
            {
                ShowStartupFailureFallback("Unhandled startup error", e.Exception);
            }

            e.Handled = true;
        }

        /// <summary>True once the root frame hosts a shell or entry page other than Boot.</summary>
        private bool IsPastBoot(object rootContent)
        {
            return rootContent != null
                && !(rootContent is UI.Views.BootView)
                && IsKnownRootContent(rootContent);
        }

        private static async void LogStartupFailure(string stage, Exception ex)
        {
            try
            {
                var lines =
                    $"[{DateTimeOffset.Now:O}] {stage}{Environment.NewLine}" +
                    (ex?.ToString() ?? "<no exception>") +
                    Environment.NewLine +
                    "----------------------------------------" +
                    Environment.NewLine;

                System.Diagnostics.Debug.WriteLine($"[App] Startup failure during {stage}: {ex}");

                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                    "StartupFailure.txt",
                    CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(file, lines);
            }
            catch
            {
                // Best-effort diagnostics only.
            }
        }

        private static void ShowStartupFailureFallback(string stage, Exception ex)
        {
            try
            {
                // Match BootView splash green so a failed boot still looks like Unison.
                var brandGreen = Color.FromArgb(0xFF, 0x20, 0xC0, 0x64);
                var whiteBrush = new SolidColorBrush(Colors.White);
                var greenBrush = new SolidColorBrush(brandGreen);

                string report =
                    $"[{DateTimeOffset.Now:O}] {stage}{Environment.NewLine}" +
                    (ex?.ToString() ?? "<no exception>");

                var root = new Grid
                {
                    Background = greenBrush
                };

                var scroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    ZoomMode = ZoomMode.Disabled
                };

                var stack = new StackPanel
                {
                    MaxWidth = 520,
                    Margin = new Thickness(24, 32, 24, 32),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var logo = new Image
                {
                    Width = 96,
                    Height = 96,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Source = new BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.altform-unplated_targetsize-256.png"))
                };

                var title = new TextBlock
                {
                    Text = "Unison failed to start",
                    Margin = new Thickness(0, 24, 0, 8),
                    TextAlignment = TextAlignment.Center,
                    FontSize = 24,
                    Foreground = whiteBrush
                };

                var details = new TextBlock
                {
                    Text =
                        $"{stage}{Environment.NewLine}{ex?.GetType().Name}: {ex?.Message}" +
                        $"{Environment.NewLine}{Environment.NewLine}" +
                        "A copy was also appended to StartupFailure.txt in LocalState.",
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = whiteBrush
                };

                var saveStatus = new TextBlock
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = whiteBrush
                };

                var saveButton = new Button
                {
                    Content = "Save to disk",
                    Margin = new Thickness(0, 24, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Background = whiteBrush,
                    Foreground = greenBrush,
                    Padding = new Thickness(16, 10, 16, 10)
                };
                saveButton.Click += async (sender, args) =>
                {
                    saveButton.IsEnabled = false;
                    saveStatus.Text = "Saving…";
                    try
                    {
                        string path = await SaveStartupFailureReportAsync(report).ConfigureAwait(true);
                        saveStatus.Text = string.IsNullOrWhiteSpace(path)
                            ? "Save failed."
                            : "Saved: " + path;
                    }
                    catch (Exception saveEx)
                    {
                        saveStatus.Text = "Save failed: " + saveEx.Message;
                    }
                    finally
                    {
                        saveButton.IsEnabled = true;
                    }
                };

                stack.Children.Add(logo);
                stack.Children.Add(title);
                stack.Children.Add(details);
                stack.Children.Add(saveButton);
                stack.Children.Add(saveStatus);
                scroll.Content = stack;
                root.Children.Add(scroll);

                Window.Current.Content = root;
                Window.Current.Activate();
            }
            catch
            {
                // Nothing else we can do here.
            }
        }

        private static async Task<string> SaveStartupFailureReportAsync(string report)
        {
            try
            {
                var picker = new FileSavePicker();
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeChoices.Add("Text report", new[] { ".txt" });
                picker.SuggestedFileName =
                    "unison_startup_failure_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                StorageFile picked = await picker.PickSaveFileAsync();
                if (picked != null)
                {
                    await FileIO.WriteTextAsync(picked, report ?? string.Empty);
                    return picked.Path;
                }
            }
            catch
            {
                // Mobile / picker unavailable: fall through to LocalState.
            }

            StorageFile local = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                "StartupFailure_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt",
                CreationCollisionOption.GenerateUniqueName);
            await FileIO.WriteTextAsync(local, report ?? string.Empty);
            return local.Path;
        }


        private async void OnEnteredBackground(object sender, EnteredBackgroundEventArgs e)
        {
            var deferral = e.GetDeferral();
            RuntimeDiagnosticsService.Instance.Write("lifecycle", "entered-background");
            try
            {
                string holdReason = ReasonToKeepSocketInProcess();
                if (holdReason != null)
                {
                    // In-process hold (keep-alive): renew alive stamp; do not clear.
                    TouchForegroundAliveHeartbeat();
                    RuntimeDiagnosticsService.Instance.Write(
                        "socket-broker",
                        "entered-background-result",
                        "transferred=false; reason=" + holdReason);
                    return;
                }

                bool transferred = await App.GetConnectionService().TransferActiveSocketToBrokerAsync("entered-background");
                if (transferred)
                {
                    ClearForegroundAliveHeartbeat();
                }

                RuntimeDiagnosticsService.Instance.Write(
                    "socket-broker",
                    "entered-background-result",
                    "transferred=" + transferred);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "socket-broker",
                    "entered-background-failed",
                    ex);
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>
        /// "Modo em segundo plano" on: the socket never goes to the broker (1.8 behavior).
        /// The broker only reads and sends WebSocket pings, never the WhatsApp <c>w:p</c>
        /// keep-alive, so the server closes a brokered session and the user sees
        /// "Unison desconectado". ExtendedExecution keeps this process, and its ping, alive.
        /// </summary>
        private static bool KeepsSocketInProcess()
        {
            try
            {
                return Services?.GetService<ILocalSettings>()?
                    .Get<bool>(LocalSettingsConstants.LocationKeepAliveEnabled) == true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] KeepsSocketInProcess: " + ex.Message);
                return false;
            }
        }

        private static bool IsInitialSyncActive()
        {
            try
            {
                return Services?.GetService<IHistoryService>()?.IsInitialSyncSafeMode == true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] IsInitialSyncActive: " + ex.Message);
                return false;
            }
        }

        /// <summary>Null when the socket may go to the broker; otherwise the journal reason.</summary>
        private static bool HasActiveIncomingCall()
        {
            try
            {
                ActiveCallSnapshot call = Services?.GetService<ICallService>()?.ActiveCall;
                return call != null &&
                       call.IsInbound &&
                       call.Phase == ActiveCallPhase.Ringing;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] HasActiveIncomingCall: " + ex.Message);
                return false;
            }
        }

        private static string ReasonToKeepSocketInProcess()
        {
            return BrokerHandoffHold.ReasonToKeepSocket(
                KeepsSocketInProcess(),
                IsInitialSyncActive(),
                HasActiveIncomingCall());
        }

        private void OnLeavingBackground(object sender, LeavingBackgroundEventArgs e)
        {
            RuntimeDiagnosticsService.Instance.Write("lifecycle", "leaving-background");
            TouchForegroundAliveHeartbeat();
            ApplyWindowChromeBootstrap();
            _ = ResumeConnectionWhenVisibleAsync();
        }

        /// <summary>
        /// Invoked when application execution is being suspended.
        /// </summary>
        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            RuntimeDiagnosticsService.Instance.Write("lifecycle", "suspending-start");
            try
            {
                // Text-only share leaves the contract open so the composer stays usable;
                // end it on suspend so the source app is not stuck waiting.
                try
                {
                    Services?.GetService<IShareTargetSession>()?.Complete();
                }
                catch (Exception shareEx)
                {
                    System.Diagnostics.Debug.WriteLine(
                        "[App] ShareTarget Complete on suspend: " + shareEx.Message);
                }

                try
                {
                    LidMappingPersistHost lidPersist = Services?.GetService<LidMappingPersistHost>();
                    if (lidPersist != null)
                    {
                        await lidPersist.FlushAsync("suspending");
                    }
                }
                catch (Exception lidEx)
                {
                    System.Diagnostics.Debug.WriteLine(
                        "[App] LID mapping flush on suspend failed: " + lidEx.Message);
                }

                try
                {
                    HeldStatusPersist heldStatuses = Services?.GetService<HeldStatusPersist>();
                    if (heldStatuses != null)
                    {
                        await heldStatuses.FlushAsync();
                    }
                }
                catch (Exception statusEx)
                {
                    System.Diagnostics.Debug.WriteLine(
                        "[App] Held receipt flush on suspend failed: " + statusEx.Message);
                }

                try
                {
                    ICallService calls = Services?.GetService<ICallService>();
                    if (calls != null && calls.ActiveCall != null)
                    {
                        await calls.EndActiveCallAsync();
                    }
                }
                catch (Exception callEx)
                {
                    System.Diagnostics.Debug.WriteLine(
                        "[App] End call on suspend failed: " + callEx.Message);
                }

                var connection = App.GetConnectionService();
                string holdReason = ReasonToKeepSocketInProcess();
                if (holdReason != null)
                {
                    RuntimeDiagnosticsService.Instance.Write(
                        "socket-broker",
                        "suspending-transfer-skipped",
                        "reason=" + holdReason);
                }

                bool brokered = holdReason == null &&
                                await connection.TransferActiveSocketToBrokerAsync("suspending");
                if (brokered)
                {
                    await connection.PrepareForSuspendAsync();
                    RuntimeDiagnosticsService.Instance.Write(
                        "lifecycle",
                        "suspending-broker-complete");
                }
                else
                {
                    await connection.ShutdownAsync(persist: true);
                    RuntimeDiagnosticsService.Instance.Write(
                        "lifecycle",
                        "suspending-shutdown-complete");
                }

                // Full suspend path: clear so TimeTrigger may StartSilentConnect.
                // Keep-alive that only skipped EnteredBackground transfer renews via
                // LocationKeepAlive ApplyConfig / Geolocator ticks while the process lives.
                ClearForegroundAliveHeartbeat();
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "lifecycle",
                    "suspending-shutdown-failed",
                    ex);
                System.Diagnostics.Debug.WriteLine($"[App] Suspend shutdown failed: {ex.Message}");
            }
            finally
            {
                try
                {
                    var diagnosticsFlush = RuntimeDiagnosticsService.Instance.FlushAsync("suspending");
                    await System.Threading.Tasks.Task.WhenAny(
                        diagnosticsFlush,
                        System.Threading.Tasks.Task.Delay(250));
                }
                catch
                {
                }
                deferral.Complete();
            }
        }

        private async void OnResuming(object sender, object e)
        {
            RuntimeDiagnosticsService.Instance.Write("lifecycle", "resuming-start");
            try
            {
                TouchForegroundAliveHeartbeat();
                // Mobile often survives shell-change Exit(); resume never hits OnLaunched.
                // Do not remount Theme.xaml on every resume (FileOpenPicker white flash on
                // Legacy) — only when SelectedShell changed or a pending shell toast is owed.
                ApplyShellThemeFromSettingsIfChanged();
                ApplyWindowChromeBootstrap();
                // Suspension intentionally closes the WebSocket. On Windows 10 Mobile
                // OnLaunched is not called again when the process is resumed, so the
                // connection must be restored explicitly.
                await ResumeConnectionWhenVisibleAsync();
                await TryConsumePeriodicCatchUpPendingAsync();
                await ApplyLocationKeepAliveConfigAsync();
                RuntimeDiagnosticsService.Instance.Write(
                    "lifecycle",
                    "resuming-complete",
                    "connected=" + App.GetConnectionService().IsConnected);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticsService.Instance.RecordException(
                    "lifecycle",
                    "resume-reconnect-failed",
                    ex);
                System.Diagnostics.Debug.WriteLine($"[App] Resume reconnect failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Swaps Themes/{Shell}/Theme.xaml, rebuilds navigation strategy, shows pending
        /// "Shell applied" toast. Safe when DI is not ready yet.
        /// </summary>
        private void ApplyShellThemeFromSettings()
        {
            try
            {
                if (Services == null)
                {
                    return;
                }

                Services.GetRequiredService<IShellThemeService>().ApplyFromSettings();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Apply shell theme: " + ex.Message);
            }
        }

        /// <summary>
        /// Resume path: skip Theme.xaml remount when the shell dictionaries are already current.
        /// </summary>
        private void ApplyShellThemeFromSettingsIfChanged()
        {
            try
            {
                if (Services == null)
                {
                    return;
                }

                Services.GetRequiredService<IShellThemeService>().ApplyFromSettingsIfShellChanged();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Apply shell theme if changed: " + ex.Message);
            }
        }

        /// <summary>
        /// Re-reads selected language and applies PrimaryLanguageOverride (no UI remount).
        /// </summary>
        private void ReloadLanguageFromSettings()
        {
            try
            {
                if (Services != null)
                {
                    Services.GetRequiredService<IAppLanguageService>().ApplyFromSettings();
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Apply language (DI): " + ex.Message);
            }

            try
            {
                ApplyLanguageOverrideEarly();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Apply language (early): " + ex.Message);
            }
        }

        private static void ApplyTimeFormatFromSettings()
        {
            try
            {
                int raw = Helpers.LocalSettingsAccess.Current.Get<int>(LocalSettingsConstants.TimeFormat);
                WhatsAppMapper.CurrentTimeFormat = Enum.IsDefined(typeof(TimeFormat), raw)
                    ? (TimeFormat)raw
                    : TimeFormat.Hours24;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Apply time format: " + ex.Message);
            }
        }

        private static void ApplyLanguageOverrideEarly()
        {
            int raw = Helpers.LocalSettingsAccess.Current.Get<int>(LocalSettingsConstants.SelectedLanguage);
            var language = Core.Helpers.AppLanguageInfo.FromStored(raw);
            AppLanguageService.ApplyOverride(language);
        }

        private static async Task ApplyLocationKeepAliveConfigAsync()
        {
            try
            {
                if (Services == null)
                {
                    return;
                }

                await Services.GetRequiredService<ILocationKeepAliveService>().ApplyConfigAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] KeepAlive ApplyConfig: " + ex.Message);
            }
        }

        /// <summary>
        /// Delegates title/status chrome to the active shell strategy.
        /// </summary>
        private static void ConfigureAppChrome()
        {
            try
            {
                Services?.GetService<IShellThemeService>()?.ApplyChrome();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] ConfigureAppChrome: " + ex.Message);
            }
        }

        /// <summary>
        /// Applies title-bar (and mobile status-bar) colors during window bootstrap.
        /// Must run after <see cref="Window.Activate"/> — setting ApplicationView.TitleBar
        /// too early is ignored or overwritten by the OS on desktop.
        /// </summary>
        private static void ApplyWindowChromeBootstrap()
        {
            ConfigureAppChrome();

            try
            {
                var dispatcher = Window.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    return;
                }

                // Re-apply after the first layout/paint pass; caption colors can reset once.
                _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, ConfigureAppChrome);
                _ = dispatcher.RunAsync(CoreDispatcherPriority.Low, ConfigureAppChrome);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] ApplyWindowChromeBootstrap: " + ex.Message);
            }
        }

        private void EnsureTitleBarHook()
        {
            try
            {
                Window.Current.Activated -= Window_ActivatedForTitleBar;
                Window.Current.Activated += Window_ActivatedForTitleBar;
            }
            catch
            {
            }
        }

        private void EnsureStatusBarOrientationHook()
        {
            if (_statusBarOrientationHooked)
            {
                return;
            }

            try
            {
                if (!ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
                {
                    return;
                }

                DisplayInformation.GetForCurrentView().OrientationChanged -= Display_OrientationChangedForStatusBar;
                DisplayInformation.GetForCurrentView().OrientationChanged += Display_OrientationChangedForStatusBar;
                _statusBarOrientationHooked = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] EnsureStatusBarOrientationHook: " + ex.Message);
            }
        }

        private void Display_OrientationChangedForStatusBar(DisplayInformation sender, object args)
        {
            try
            {
                var theme = Services?.GetService<IShellThemeService>();
                if (theme != null)
                {
                    _ = theme.ApplyMobileStatusBarAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[App] Orientation chrome: " + ex.Message);
            }
        }

        private void Window_ActivatedForTitleBar(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState != CoreWindowActivationState.Deactivated)
            {
                ConfigureAppChrome();
            }
        }
    }
}
