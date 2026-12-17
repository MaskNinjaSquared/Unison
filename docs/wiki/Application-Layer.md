# Application layer

UWP hosts the app. Core holds contracts and ViewModels. WhatsApp **facades** are the API screens should use. `WhatsAppService` remains the compatibility client underneath several of those facades.

Rules for new code (MVVM, DI, folders): [Coding standards](Coding-Standards).

## Unison.Core and Unison.Domain

Both netstandard2.0, no XAML, no WinRT, same `Unison.Core.*` namespaces. Domain holds what WhatsAppClient and Persistence read; Core sits on top with the UI-only parts. The same folder exists on both sides; the type lives on the side that needs it.

```
Unison.Domain/
  Contracts/           platform adapters + stores the client or Persistence touches
  Contracts/WhatsApp/  domain façades ViewModels consume (host ports live in WhatsAppClient/Abstractions)
  Models/  State/  Mappers/  Product/  Helpers/  Constants/

Unison.Core/
  ViewModels/
  Factories/
  Navigation/
  Contracts/  Models/  State/  Helpers/  Constants/   UI-only leftovers (NavigationRoutes, …)
```

### WhatsApp contracts

| Interface | Implementation | Responsibility |
|---|---|---|
| `IJidResolver` | `JidResolver` (UWP) | Canonical JID + PN/LID alias lookup (wraps the client table until it moves) |
| `IConnectionService` | `ConnectionFacade` (WhatsAppClient) | Pairing (QR / code), disconnect policy, server logout, session wipe, startup order (`InitializeConnectionStateAsync`, `IsRegisteredAsync`, `EnsureConnectedAsync`, `LoadPersistedUiStateAsync`, `StartDeferredStartupMaintenance`, `IsConnected`) |
| `IMessageService` | `MessageFacade` (WhatsAppClient) | Send, on-demand media, message pin, reactions, `GetChatMessage`, new chat |
| `IChatService` | `ChatFacade` (WhatsAppClient) | Account pin/unpin (app-state) + mark-read, active chat, unread total, list-row persist + SQLite preview reconcile |
| `IGroupService` | `GroupFacade` (WhatsAppClient) | Group listing, send-permission refresh, the on-demand roster (`NoteMember` / `ApplyRosterEvent` / `EnsureMembersAsync` / `EnsureFullRosterAsync`, backed by `GroupRosterDemand`), the full-size group picture and member pictures |
| `IContactService` | `ContactFacade` (WhatsAppClient) | Address-book overlay, name refresh, avatar policy, phone search, People add-contact card, optional Unison `UserDataAccount` in People |
| `IProfileService` | `ProfileFacade` (WhatsAppClient) | “Me” hydrate + profile picture IQ |
| `IHistoryService` | `HistoryFacade` (WhatsAppClient) | Sync status, chunks, on-demand full resync, initial-sync counters + frugal budget |
| `IStatusService` | `StatusFacade` (WhatsAppClient) | Active Status authors/items, live status@broadcast ingest, on-demand media |
| `IDebugSendService` | `DebugSendService` (UWP) | File-watch test send (`#if DEBUG`) |
| *(concrete)* | `ConnectionHost` (WhatsAppClient; ex-`WhatsAppService`) | Compatibility client + host ports (socket, persist); not registered as an aggregating façade contract |

`IPairingService` stays in `Contracts/` (not under `WhatsApp/`). Login talks to `IConnectionService`, which owns pairing.

Raw connection events live on `IConnectionEventSource` / other host ports and are **for façades only**. Each façade re-publishes the subject it owns. A ViewModel that subscribes to the client directly is coupling itself to the class that happens to produce the event today.

### Platform contracts (implemented in UWP)

`INavigator`, `IDispatcher`, `IDialogService`, `IFilePicker`, `IAudioRecordingService` / `IAudioRecordingSession`, `IShareService`, `IUriLauncher`, `IVoicePlaybackRoutingService`, `ILocalSettings`, `IStringResources`, `IAppLanguageService`, `IShellThemeService`, `INotificationService`, `ILiveTilesService`, `IShortcutService`, `IAppActivationRouter`, `IStatusBarService`, `ILocationKeepAliveService`, `IStartupLaunchService` ("Start with Windows": package `uap5:StartupTask` `UnisonStartup`, Desktop only — Settings shows the row only when `IsSupported`; `DisabledByUser` / policy states lock the toggle with a hint), `ILocalContactsService`, `ISocketBrokerService`, `IChatStore`, `IPersonStore`, `IMessageStore`, `IHistoryMessageStore`, `IHistoryStatusStore`.

### Chat kinds (three enums)

| Type | Meaning |
|---|---|
| `ChatKind` | Conversation: Direct / Group / Personal (self-chat) |
| `ChatMessageKind` | Message: Text / Image / Video / Sticker / Voice / Audio / Document |
| `ChatPreviewKind` | Chip + text on the **chat list** |

`Kind` comes from protocol flags via `ChatMessageContentSnapshot` → `IMessageService.GetChatMessage`. The list preview must not infer media from a literal `[Image]` string.

## Facades

Registered in `App.ConfigureServices`. Do not recreate leftover `MessageService` / `ContactService` / `ConnectionService` / `ProfileService` next to the façades.

```
Unison.WhatsAppClient/          (netstandard — portable façades)
  Profiles/ProfileFacade.cs
  Status/StatusFacade.cs
  Chats/ChatFacade.cs
  Chats/ChatPreviewReconciler.cs
  Groups/GroupFacade.cs
  Groups/GroupMetadataReader.cs
  Connection/ConnectionFacade.cs
  History/HistoryFacade.cs
  Messages/MessageFacade.cs
  Contacts/ContactFacade.cs
    ContactDirectory.cs / AddressBookOverlay / ContactNameResolver /
    ContactUsyncResolver / ChatAvatarPolicy / GroupRosterPolicy
  Abstractions/IChatAccountActions.cs
  Abstractions/IGroupWireActions.cs
  Abstractions/IGroupAvatarActions.cs
  Abstractions/IMessageWireActions.cs
  Abstractions/IAvatarFetchActions.cs
  Abstractions/IChatAvatarFetch.cs
  Abstractions/IWireSocket.cs      readiness + message id shared by every slice
  Abstractions/IWireConnection.cs  socket slot type: state, health, diagnostics, lifecycle
  Abstractions/I*WireSocket.cs / IChatAccountSocket.cs   one slice per role (Bridge* adapters take a Func of theirs)
  Abstractions/IAvatarSocket.cs    picture / metadata reads; group + channel slices extend it
  Abstractions/SocketEventArgs.cs  shapes of SocketBridge's legacy events
  Messages/BridgeMessageWireActions.cs / Status/BridgeStatusWireActions.cs
  Chats/BridgeChatAccountActions.cs / Groups/BridgeGroupWireActions.cs
  Channels/BridgeChannelWireActions.cs / History/BridgeHistoryOnDemandSocket.cs
  Contacts/BridgeContactBlockActions.cs / BridgeSocketAliasRegistrar.cs
  Messages/MediaAvailability.cs
  Helpers/Contacts/AvatarFetcher.cs / ChatAvatarFetch.cs / JidResolver.cs
  Helpers/Messages/MediaDownloadGate.cs / BaileysMediaDownload.cs
  Helpers/History/HistoryThumbnailMaterializer.cs   over IMediaCacheFiles (Core)
  Helpers/…                   domain policy helpers (closed batches from Core)

Unison.Uwp/Services/WhatsApp/
  Diagnostics/DebugSendService.cs
  BackgroundReconnectRequiredToast.cs / SessionLoggerPairingTrace.cs   host ports

Unison.WhatsAppClient/Connection/
  ConnectionHost.cs          compatibility client (partial; ex-WhatsAppService)
  ConnectionHost.*.cs        Connection / CtorWiring / Identity
```

`IWhatsAppSessionProvider` / `BridgeSessionProvider` hand the **live** `WhatsAppSession` to facades. They do not cache it: reconnect replaces the session.

### HistoryFacade

On-demand resync wipes local messages (`IMessageStore` + conversation caches) and asks the session for history, **waiting for chunks** rather than a timer. Fallback: `IWhatsAppService.ResyncConversationsAsync`. Initial handshake history sync is handled on the socket path (buffered events).

### ContactFacade

Owns **when** names and avatars refresh (cooldown, batches, per-session dedup). Protocol primitives (`ResolveContactsAsync`, `FetchAndApplyAvatarAsync`, defer during history-on-demand) stay on the client or on Socket use cases.

### StatusFacade

Lives in `Unison.WhatsAppClient`. Reads `history_status` (written by `HistoryFacade` from history chunks). Groups unexpired items by author for the Status list; serves oldest→newest items to the viewer; downloads media via `IMessageService.EnsureImage/VideoAvailableAsync`. Live `status@broadcast` messages are ingested here and **must not** become `ChatItem`s. Poster/thumb bytes go through `IStatusThumbnailMaterializer` (UWP adapter).

`IStatusService.StatusUpdated` fires when the store changes. ViewModels talk to `IStatusService` (names/avatars are resolved on the façade via `IPersonStore`), not to `IWhatsAppService` for Status.

## DI bootstrap

Single composition root: `App.ConfigureServices` in `Unison.Uwp/App.xaml.cs` (`Microsoft.Extensions.DependencyInjection`, `validateScopes: true`).

Order that matters:

1. Dispatcher, `ChatStateStore`, navigator, dialogs, settings
2. `IAuthPersistence` → `AuthStore`; `IKeyStore` → `FileKeyStore`
3. `ConnectionHost` (concrete; `new ConnectionHost(...)`)
4. `IWhatsAppSessionProvider` from `ConnectionHost.Socket` (the `SocketBridge`)
5. Facades (`Profile`, `History`, `Status`, `Message`, `Contact`, `Chat`, `Connection`)
6. Stores + `LidMappingStore`
7. ViewModel factories and platform adapters
8. ViewModels: `ShellViewModel` **singleton**; others transient

After `BuildServiceProvider`, Message/Chat/Contact façades resolve lazily via `Func<>` in the `ConnectionHost` ctor (no `Attach*`). `IConnectionService` is resolved once so `ConnectionFacade` can subscribe to `IConnectionEventSource` in its ctor. Profile, History, and Status are resolved immediately because they subscribe to client events in their constructors and would otherwise miss the early ones.

`App.GetWhatsAppService()` is the only remaining central resolve for the concrete client.

## ViewModels and what they consume

| ViewModel | WhatsApp contracts |
|---|---|
| `LoginViewModel` | **Only** `IConnectionService` |
| `StartViewModel` | Language + `ShellViewModel` (no WhatsApp) |
| `ShellViewModel` | `IConnectionService` (startup order), `IChatService` (unread badge), `IProfileService`, `IChatStateStore` |
| `ChatListViewModel` | Message, Contact, Connection, History, Chat facades; `IChatStateStore` for the list |
| `StatusListViewModel` / `StatusDetailViewModel` | **Only** `IStatusService` (+ `IDispatcher`) |
| `ChatDetailViewModel` | `IMessageService`, required (load / SQLite load-more / on-demand / send / presence); `IChatService`, `IPersonStore`; `IContactService` for the 1:1 **Add contact** overflow; `IGroupService` for the composer lock; `IConnectionService` for the presence gate; `IJidResolver` for canonical JIDs. Timeline UI window: `InitialUiMessageWindow` / `MaxUiMessageWindow`; `CanLoadMore` + `LoadMoreMessagesAsync` for top-scroll prepend; bubbles via `IChatMessageVmFactory` |
| `ChatDetailInfoViewModel` | `IMessageService` (media/files index on Media/Files pivot + `ChatMessagesChanged`); `IChatService` (pin); `IPersonStore` (groups in common); `IContactService` (Add contact when not in the agenda); `IGroupService` for group permissions / roster / HQ avatar; `IChatStateStore` for shared-group names |
| `ChatMessageViewModel` | `IMessageService` (media ensure, message pin); `IDialogService` for the reactions viewer |
| `MessageReactionsViewModel` | `IPersonStore` (who reacted); `IJidResolver` for canonical JIDs |
| `NewChatDialogViewModel` | `IContactService.SearchContactAsync` |
| `SettingsViewModel` | `IConnectionService.LogoutAsync`; `IContactService.SetPublishContactsToWindowsAsync` |
| `DebugViewModel` | `IDiagnosticsConsole` (log, snapshot, verbose toggle); `IConnectionService.ClearLocalSessionAsync` for the wipe |
| `ImageViewerViewModel` / `VideoViewerViewModel` | Share + picker (constructed from the view) |

Chat bubbles are **entities with a ViewModel** (`ChatMessageViewModel` + `.Actions.cs`): images, videos, reactions, quotes, and interaction commands. Many former code-behind handlers moved to ViewModels via **Microsoft.Xaml.Behaviors**.

Opening a chat is driven by `ChatDetailView` in two steps: `PrepareActiveChatAsync` shows the header via `BindActiveChatForOpen` (the host then switches VisualState), `CompleteActiveChatLoadAsync` arms the ProgressBar, yields for NarrowDetail paint, runs `EnrichActiveChatAfterPaint` (roster lookup / strip / avatar / subject), then loads the UI window. The view owns cancellation, scroll and run layout; every write to `Messages` is a ViewModel method: `ReplaceTimelineWindow` for the opening window, `MergeTimelineFromService` for a reload (strip preview bubbles → refresh rows already on screen → ordered insert → trim to `MaxUiMessageWindow`), `ApplyPreviewFallback` for an empty timeline that has a list preview, `StampGroupRemoteJid` for older rows missing the group JID. The view has no second copy of that logic.

Group author photos are **not** resolved by the bubble. `ChatDetailViewModel.ApplyMessageRunLayout` walks the visible timeline once, resolves avatar URI (group roster → canonical 1:1 chat → `IPersonStore` cache), and sets `ChatMessage.ContactUri` / `ShowContact`. The template only binds those fields. LID vs PN matching goes through `IJidResolver.GetCanonicalJid`. Member picture GETs are `GroupRosterPolicy` on `IContactService` (batches of 16; `AvatarFetchedAtUtc` remembers misses). Roster apply also persists `PersonGroup` memberships (Jid + Lid/phone aliases) for the “groups in common” member pane. UI shells: user/group in `ChatDetailInfoControl`; member in `ChatDetailGroupMemberInfoPane` — keep them separate.

## ChatDetail composer

`ChatDetailViewModel` owns compose; the view does not call the recorder or the socket.

| Command | Behavior |
|---|---|
| `SendMessageCommand` | Text |
| `AttachMediaCommand` | Image picker → preview dialog → `SendImageAsync` |
| `AttachAudioCommand` | Audio file → `SendAudioMessageAsync` |
| `AttachCameraCommand` | Opens `CameraPickView` overlay → JPEG bytes → same image-send preview |
| `AttachFileCommand` | Document picker (PDF / office / archive / text) → `SendDocumentAsync` |
| `StartRecordingCommand` / `Cancel` / `Send` | Mic session → voice note (`IsVoiceNote`) |
| Contact / Location | Commands exist, `CanExecute = false` (no send path yet) |

`IAudioRecordingService` is a **singleton** (one capture at a time). `StartAsync()` returns `IAudioRecordingSession`. Elapsed is `UtcNow - StartedAtUtc` while active; the VM ticks ~250 ms for `RecordingElapsedText`.

Lifecycle: `Loaded` → `InitializeAsync` / `Attach`; `Unloaded` → `UninitializeAsync` (cancel mic, stop presence). Switching chats stops and restarts presence watch.

On-demand media: incoming/history stores keys and paths on `ChatMessage`; tap downloads through `EnsureImage/Audio/Video/DocumentAvailableAsync`. Video opens fullscreen and updates the message statement; audio played on speaker stays on speaker, played “close to you” routes to the earpiece and can turn the screen off (`IVoicePlaybackRoutingService`).

## WhatsAppService vs facades

```
UI / ViewModels
    ├── platform adapters (picker, dialogs, mic, theme, i18n)
    └── façades (connection, message, chat, contact, profile, history)
            ├── IWhatsAppSessionProvider → SocketBridge → WhatsAppSession
            └── IWhatsAppService (chats in RAM, send/history body, persist)
                    └── IWireConnection + role slices (SocketBridge)
```

The client is still large on purpose. How it shrinks (phase 0 done, phases 1–4): [WhatsAppService extraction](WhatsAppService-Extraction). SQLite history / broker / `SocketClient` leftovers: [Migration](Migration).
