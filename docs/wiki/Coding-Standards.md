# Coding standards

How to write Unison code. Architecture (what exists) is in [Architecture](Architecture). This page is the **spec**: required patterns, folder layout, and known exceptions.

Agents: read this before adding a view, service, façade, or socket use case.

---

## 1. Layer boundaries (must not break)

| Project | May reference | Must not |
|---|---|---|
| `Unison.Domain` | No project references | XAML, WinRT, ViewModels, every other Unison project |
| `Unison.Core` | `Unison.Domain` | XAML, WinRT, `Unison.Proto`, `Unison.Baileys`, `Unison.Socket`, `Unison.Uwp`, `Unison.WhatsAppClient` |
| `Unison.WhatsAppClient` | `Unison.Domain`, `Unison.Socket` | `Unison.Core` (ViewModels), XAML, WinRT, `Unison.Uwp` |
| `Unison.Persistence` | `Unison.Domain` | `Unison.Core`, XAML, WinRT |
| `Unison.Socket` | `Unison.Baileys` | WinRT, SQLite, Core ViewModels |
| `Unison.Baileys` | `Unison.Proto` | Other Unison projects |
| `Unison.Proto` | `Google.Protobuf` only (generated `WAProto.cs`) | Every Unison project |
| `Unison.Background` | `Unison.Baileys`, `Unison.Proto`; **exception (Spike C2):** `Unison.Socket` for TimeTrigger silent MD login only | Core, Application, XAML; do not grow Socket use beyond `PeriodicSilentConnect` |
| `Unison.Uwp` | All of the above | Protocol logic that belongs in Socket |

- ViewModels live in **Core** (presentation helpers only under `Helpers/`). Contracts, models, state and rules that the client or a store reads live in **Domain** under the same folders and the same `Unison.Core.*` namespaces, so moving a file between the two never changes a `using`. Rule of thumb: if `Unison.WhatsAppClient` or `Unison.Persistence` needs it, it goes in Domain.
- WhatsApp façades and **domain** helpers live in **Application** (scaffold today; move is [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) phase C).
- WinRT implementations live in **UWP** (`Services/`, `Data/`, `Transport/`, `UI/`).
- WhatsApp wire logic lives in **Socket** (`UseCases/`, `Session/`, modules).
- `ConnectionHandler` never calls a use case and never holds chats/messages.
- Reconnect policy stays in the UWP host (`ConnectionUpdate`).
- Core must not reference Application (ViewModels use façade **contracts**, not Application types).

---

## 2. MVVM

### Every view has a ViewModel

| View / surface | ViewModel (Core) |
|---|---|
| `BootView` | `ShellViewModel` (boot navigation) |
| `StartView` | `StartViewModel` |
| `LoginView` | `LoginViewModel` |
| `MainView` (AppShell) | `ShellViewModel` |
| `ChatsView` / `ChatListView` | `ChatListViewModel` |
| `ChatDetailView` | `ChatDetailViewModel` |
| `StatusView` / `StatusListView` | `StatusListViewModel` |
| `StatusDetailView` | `StatusDetailViewModel` |
| Chat info pane | `ChatDetailInfoViewModel` |
| `SettingsView` | `SettingsViewModel` |
| `DebugView` | `DebugViewModel` |
| `ImageViewerView` | `ImageViewerViewModel` |
| `VideoViewerView` | `VideoViewerViewModel` |
| `NewChatDialog` | `NewChatDialogViewModel` |
| `NewConversationView` (overlay) | `NewConversationViewModel` |

- ViewModels inherit `Observable` (`Set` / `OnPropertyChanged` / `RaiseProperties`) unless a dedicated INPC type already exists (`ChatMessageViewModel`).
- Commands are `RelayCommand` / `RelayCommand<T>` (`ICommand`). Bind `Command` in XAML.
- ViewModels take **interfaces** in the constructor, never UWP types.

### Collection items with actions are ViewModels

A row/bubble that can be tapped, downloaded, pinned, or played is **not** bound straight to the domain model.

| Item | ViewModel | Created by |
|---|---|---|
| Timeline bubble | `ChatMessageViewModel` | `IChatMessageVmFactory` |
| Chat info (user/group) | `ChatDetailInfoViewModel` | `IChatDetailInfoViewModelFactory` |

Chat list rows are the exception: they bind `ChatItem` directly and read local state through `IChatStore.ApplyTo`, so there is no row ViewModel.

Do not `new ChatMessageViewModel(...)` from a view. Use the factory from DI.
Before dropping a bubble from a collection, call `Detach()` (via `ChatDetailViewModel.ClearTimeline` / `RemoveTimelineAt`) so `Model.PropertyChanged` does not keep the VM alive.
Open only a small UI window (`InitialUiMessageWindow` / `MaxUiMessageWindow` from `SyncWorkloadStrategy`: 30/80 on Unsupported+Low, 50/150 on High); SQLite open page is 100 (`MessageFacade.SqlOpenPageSize`). Grow via top-scroll when `CanLoadMore` (code-behind checks scroll offset ≈ 0, ViewModel owns load-more / paging).

Whoever mutates `ChatDetailViewModel.Messages` is the ViewModel — merge, dedupe, ordered insert, group-JID stamp, preview fallback and trim are its methods (`MergeTimelineFromService`, `InsertTimelineMessage`, `ApplyPreviewFallback`, `StampGroupRemoteJid`). Code-behind may read the collection and drive scroll, run layout and the pinned banner, but must not insert or remove rows itself.

### Bindings always; code-behind only what XAML cannot do

**Put in the ViewModel:** state, commands, formatting, when to send, when to download, presence subscribe, dialog/picker/mic calls through contracts.

**Allowed in code-behind:**

- `InitializeComponent`, `OnNavigatedTo` / `From`, system Back
- Resolve VM from `App.Services` and set `DataContext`
- `Loaded` → `InitializeAsync`; `Unloaded` → `UninitializeAsync`
- Subscribe ViewModel events in `Loaded` and unsubscribe the same handlers in `Unloaded` — never in the constructor, and use named methods so the `-=` can find them. A ViewModel that outlives the view (any VM reachable from `ChatItem`) otherwise keeps the whole visual tree alive
- Storyboards, `MediaElement` / `MediaPlayer`, `ScrollViewer` snap
- Control-to-control focus, visual states, pointer capture
- `Microsoft.Xaml.Interactivity` `EventTriggerBehavior` → `InvokeCommandAction`

**Forbidden in code-behind:** calling Socket/Baileys, building send payloads, parsing protocol nodes, `WhatsAppService.Instance`, business policy (when to refresh names, when to mark read).

**Shell coordination (allowed):** child pages may resolve `ShellViewModel` from `App.Services` for pane/back/share routing (not as a substitute for their own `DataContext` VM). Share handoff into an open chat goes through `ShellViewModel.ApplyShareToChatDetailAsync`, not `ChatDetailPart.ViewModel` from the host page.

Prefer Behaviors over `Click=` handlers.

**x:Load:** heavy collapsed trees (detail hosts, viewers, docks, overlays) use `x:Load` + an `Ensure*` accessor (`DeferredXaml` / `FindName`). Do not touch the generated `x:Name` field until realized.

### Page vs control

A screen is one **page** (`*View` : `Page`) with its layout and code-behind in that file. Do not wrap a page in a same-surface `*Control` UserControl (Login/Settings/Debug used to do this — they are pages now).

Host a **control** (`*Control` : `UserControl`) only when it is reused or is a real child surface — e.g. `ChatsView` hosts `ChatListView` + `ChatDetailView`, `StatusView` hosts `StatusListView` + `StatusDetailView`, and `UI/Controls/` pieces (avatar, setting box, QR). The page owns navigation; reusable controls own their bound layout.

---

## 3. UI folders

```
src/Unison.Uwp/
  Shell/
    Unison/Views/     shell-specific pages (SettingsView today)
    WhatsApp/Views/   shell-specific pages (SettingsView; may become dialog later)
  UI/
    Views/            shared pages (`*View`) and nested surfaces (chat list/detail)
    Controls/         reusable pieces (avatar, setting box, bubbles chrome, chat-info panes:
                      ChatDetailInfoControl, ChatDetailUserInfoControl, ChatDetailGroupInfoControl,
                      ChatDetailGroupMemberInfoPane, ChatDetailGroupMemberInfoControl, ChatInfoMedia*)
    Dialogs/            ContentDialog XAML only
    Converters/         IValueConverter
    Templates/          DataTemplates (messages, chat items, preview kinds)
    TemplateSelectors/  DataTemplateSelector
    Helpers/            view-only helpers (rich text, presentation)
```

- **Shell-specific** page → `Shell/{Unison|WhatsApp}/`. Opened via the active `ShellThemeStrategy` map / `OpenSettings`.
- **Reusable** visual → `Controls/`. Do not paste a second copy into a page.
- **Dialog** → `Dialogs/` + a method on `IDialogService`. Views do not `new ContentDialog` for product flows.
- **Converter** → `Converters/`. Do not put convert logic in the code-behind.
- Themes → `Themes/Unison/` and `Themes/WhatsApp/` (`Theme.xaml`, `Styles.xaml`, `Controls.xaml`). Use `ThemeResource`, not hardcoded brushes that already exist.
- Do not put ViewModels in UWP. They stay in `Unison.Core/ViewModels/`.
- Large ViewModels may use **partials in a named subfolder** (e.g. `ViewModels/ChatListViewModel/*.cs`). Keep the namespace `Unison.Core.ViewModels` — folders are for finding files (same rule as `Helpers/<Domain>/`), not new module boundaries.

---

## 4. Dialogs

`IDialogService` is the only entry. Methods that need form state take the **target ViewModel** (Imgur pattern):

```csharp
Task ShowPairingCodeAsync(LoginViewModel loginVm, string code);
Task<string> ShowNewChatDialogAsync(NewChatDialogViewModel newChatVm);
```

`DialogService` (UWP) constructs `UI/Dialogs/*` and sets `DataContext`. Catch the “single ContentDialog” COM error; do not crash.

Simple confirm/message/input may be inline `ContentDialog` **inside** `DialogService`, not inside a view.

---

## 5. Dependency injection

Composition root: `App.ConfigureServices` in `Unison.Uwp/App.xaml.cs`.

| Kind | Lifetime |
|---|---|
| Stores, façades, platform adapters, `ShellViewModel` | Singleton |
| Page ViewModels (`Login`, `ChatList`, `ChatDetail`, …) | Transient |
| Collection item VMs | Factory (singleton factory, transient instances) |

**Required:**

- New service → interface in `Contracts/` (WhatsApp façade a ViewModel consumes → `Contracts/WhatsApp/`): in `Unison.Domain` when the client or a store implements or calls it, otherwise in `Unison.Core`. Host ports, `*Host` / `*Socket` interfaces and dispatch helpers only the client and UWP use go in `Unison.WhatsAppClient/Abstractions` — `Core/Contracts/WhatsApp` keeps only what Core itself references.
- Implementation in UWP `Services/` (WhatsApp → `Services/WhatsApp/<Area>/` as a **Facade**).
- Register in `ConfigureServices`. Constructor-inject everywhere else.
- After adding a façade that listens to client events, resolve it once at startup (see Profile/History) so it does not miss the first events.

**Forbidden:**

- New `Foo.Instance` / service locator except `App.Services` and `App.GetWhatsAppService()` at the existing composition edges.
- Registering leftover `MessageService` / `ContactService` / `ConnectionService` / `ProfileService` under `Services/WhatsApp/` (not façades). Those files were deleted; do not recreate them.
- A static `WhatsAppService.Instance` (removed). Resolve the façade that owns the subject (`IConnectionService`, `IMessageService`, …).

Existing singletons (`SocketBrokerCoordinator.Instance`, `RuntimeDiagnosticsService.Instance`, `LiveTilesService.Instance`) are **legacy**. New code takes the interface (`ISocketBrokerService`, `IRuntimeDiagnostics`, `ILiveTilesService`). Do not add more `.Instance` services.

---

## 6. WhatsApp façades vs client

Screens and ViewModels use:

`IConnectionService`, `IMessageService`, `IChatService`, `IContactService`, `IProfileService`, `IHistoryService`, `IStatusService`.

They do **not** subscribe to raw client / host-port events. Those events are for façades only.

The Windows People “add contact” card is WinRT: `ILocalContactsService.ShowSystemContactCardAsync` (full card on desktop; mini-card on Mobile after UI idle). The optional **Unison People export** is `PublishAppContactsAsync` / `ClearPublishedAppContactsAsync`: a `UserDataAccount` plus a contact list and annotations on that account (Unigram Mobile shape) — not a bare app `ContactList`, not the user agenda. ViewModels go through `IContactService` — do not add a second contact service. Do not refresh the address-book overlay in the same turn as showing the card.

Need a live `WhatsAppSession`? `IWhatsAppSessionProvider` — do not cache the session across reconnects.

`LoginViewModel` talks **only** to `IConnectionService`.

Do not grow the compatibility client for UI features. Add the member on the façade that owns the subject. The step-by-step move off the client is [WhatsAppService extraction](WhatsAppService-Extraction).

`SocketBridge` implements the client's socket slices (`IWireConnection` + one per role). New protocol features go on Socket use cases / modules, then a façade. Only add to a slice when a wire adapter still must reach the bridge, and put it on the slice of that role — never one interface for everything.

Core rules lifted out of the client live in `Helpers/<Domain>/` (in `Unison.Domain` when the client calls them, in `Unison.Core` when only ViewModels do), with the same folder names as `Services/WhatsApp/` (`Chats`, `Contacts`, `Groups`, `Messages`, `History`, `Connection`, `Status`, plus `Diagnostics`). The namespace stays `Unison.Core.Helpers`: the folders are for finding a rule, not module boundaries, because the rules call across domains. Generic helpers (`RelayCommand`, `Observable`, `JidHelper`, `UnixTime`, …) stay at the root.

Background work that touches the UI waits through `IUiWorkHolds.BeginRun(...).WaitAsync(kind)`. Do not add a new `while (gate) await Task.Delay(...)` loop; per-key update storms go through `KeyedLatestCoalescer`. Spec: [UI work scheduling](Ui-Work-Scheduling).

Text normalization: `ChatPreviewNormalizer.Normalize` is the **chat-list preview** (one line, 50-char cap). Message bodies and media captions — anything persisted or shown in a bubble — use `NormalizeBody`, which keeps the text whole and keeps line breaks.

---

## 7. Navigation, settings, i18n

- Destination **enum** in Core: `NavigationDestination`. Pane string keys: `NavigationRoutes` (Tags / `ActiveSection`).
- Page **types** only in `ShellThemeStrategy` / `NavigatorService`. Core never names a view type.
- **Settings:** `INavigator.OpenSettings()` (explicit). Unison: `Shell/Unison/Views/SettingsView`. WhatsApp: `Shell/WhatsApp/Dialogs/SettingsDialog` (section UI in code-behind).
- Other shell sections: `NavigateInShell(NavigationDestination.Chats|Archived|Status|Debug)`.
- **Full-screen pages** (cover sidebar / pivot / detail): `INavigator.NavigateFullScreen(destination)` / `CloseFullScreen()`. Each shell attaches its frame with `AttachFullScreenFrame` (MainView: `FullScreenFrame` over the SplitView; Legacy: `ContentFrame`). `ShellThemeStrategy.ResolveFullScreenPage` decides which destinations are full-screen: every shell maps `StatusComposer`; Legacy also maps `Settings` and `Debug`, so `OpenSettings` / `NavigateInShell(Debug)` land there too. Pages implement `IFullScreenShellPage` to get system Back first.
- **Virtual / overlay back** (not a Frame page): register with `INavigator.PushLocalBack(Func<bool>)` (LIFO; dispose to unregister). Shell (`MainView` / Legacy `ShellView`) calls `TryHandleLocalBack` **before** full-screen / master-detail / shell Frame back so hardware and title-bar Back cannot skip New Conversation, share/favorites pickers, or nested create chrome. Do **not** subscribe overlays to `SystemNavigationManager.BackRequested` — that races the shell. Stack helper: `LocalBackStack` in Core.
- Auth boundaries: `NavigateAndClear` (Boot / Start / Login / AppShell). No back stack into login.
- Master-detail stays on `ChatsView` / `StatusView` (not a Frame push list → detail). Route pages such as `ArchivedChatsView` are separate shell pages with matching XAML (`x:Class`), not derived `Page` types loading a base `.xaml`.
- Settings keys and defaults: `LocalSettingsConstants`. Do not invent a parallel key string; Background toasts that share a key must keep the **same literal**.
- UI strings: `Strings/{tag}/Resources.resw` + `x:Uid` and/or `IStringResources`. English fallback for missing keys.
- Shipped languages: `en-US`, `pt-BR`, `es-ES`, `it-IT`, `nl-NL`, `id-ID`, `pl-PL`, `uk-UA`, `ru-RU`. Add the key to **all** packs, or English-only with fallback — never a hardcoded sentence in a ViewModel.
- Language packs stay in the **main** package (`AppxDefaultResourceQualifiers`). Do not split resource packs.
- Apply language **before** `InitializeComponent` (already in `App` ctor).
- New locale: follow [Adding languages](Adding-Languages) (folder + PRI + manifest + enum). Do not add a `.resw` without registering it.

---

## 8. Socket / protocol code

- One operation per `UseCase` class. No domain collections inside a use case.
- File header: why it exists, what it does **not** do, `Ports: rc14 <ts path>`.
- Features register on `NodeDispatcher`. Do not add a giant switch on `ConnectionHandler`.
- Host seams go in `Unison.Socket/Abstractions/` (`IWaTransport`, `ISocketLog`, stores). UWP implements them.
- Do not bring back the legacy `SocketClient.cs` / `PairingHandler.cs` (deleted; git history only). Live path is `SocketBridge` → `WhatsAppSession`.
- `TransferSocketToBrokerAsync` returns `true` only when the transport actually moved ownership; every failure answers `false` and the caller keeps the socket. Never report a handoff that did not happen.

---

## 9. C# / XAML style (match the tree)

- Allman braces (opening brace on its own line).
- `sealed` on UWP `Page` / `UserControl` / façade classes.
- Namespaces follow folders (`Unison.Uwp.UI.Views`, `Unison.Core.ViewModels`, `Unison.Socket.UseCases.Messages`).
- New comments and public remarks in **English**.
- Target Core/Socket at **netstandard2.0**. Do not use APIs that break that or .NET Native on ARM.
- UWP min version **10.0.16299** (Windows 10 Mobile). Prefer WinUI 2.7 controls already referenced (`Microsoft.UI.Xaml` 2.7.3).
- Do not add NuGet packages unless the existing stack cannot do the job.

```csharp
// BAD — protocol in a view
private async void Send_Click(...) { await WhatsApp.Socket.SendAsync(...); }

// GOOD — command on the VM, façade in the constructor
SendMessageCommand = new RelayCommand(async () => await _messages.SendTextMessageAsync(...), () => CanCompose);
```

```xml
<!-- BAD -->
<Button Click="Send_Click" Content="Send"/>

<!-- GOOD -->
<Button Command="{Binding SendMessageCommand}" x:Uid="ChatDetail_Send"/>
```

---

## 10. Known exceptions (do not “fix” in passing)

These are hybrid **on purpose** until [Migration](Migration) says otherwise:

- `WhatsAppService` still owns in-memory chats, history body, send transport, persist.
- `ChatDetailView` code-behind still owns the message list host, scroll, and `MediaElement` chrome. Group run layout / date chips / author-avatar **resolve** lives on `ChatDetailViewModel.ApplyMessageRunLayout` (bubble only binds `ContactUri`). Midnight date-chip refresh is a view `DispatcherTimer`.
- `ChatListView` may still mirror `VisibleChats` during initial-sync safe mode.
- `SocketBridge` does not cold-restore a broker socket left by a terminated process; the next connect closes it and starts fresh.
- `ChatsModule` in Socket is not instantiated by the bridge yet.
- A few platform helpers still use `.Instance`; new code uses the interface.

When touching these files, move a slice **toward** the spec (VM + façade), do not expand the hybrid.

---

## Related pages

- [Architecture](Architecture) — layers and SocketBridge
- [Application layer](Application-Layer) — façades, DI order, ViewModels
- [UI and shell](UI-and-Shell) — navigation, themes, chat surface
- [Socket stack](Socket-Stack) — use cases and handler split
- [UI work scheduling](Ui-Work-Scheduling) — UI waits and storm coalescing
- [Migration](Migration) — remaining work
