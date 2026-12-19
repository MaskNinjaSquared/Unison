# Changelog

Newest first.

## Legacy chrome — profile box, filter button, 1:1 calls, info CommandBar

- Name/About edit in Legacy now uses a square 2px white/black form box (`LegacyFormTextBoxStyle`), same family as the other Metro fields, without the search glyph.
- Settings → Filter notifications **Choose** uses `LegacySettingsButtonStyle`, matching **Clear data**.
- 1:1 chat info CALLS pivot lists this peer's call history with the same latest / HISTORY / rest layout as the Calls details pane (`ICallLogService.GetHistory`).
- Legacy 1:1 (and group) chat-info bottom bar is a real `CommandBar` in `#04564A`, so commands that do not fit go to More instead of the simulated ellipsis that only revealed captions.

## Session cancel — stop the remaining history reads on leave

- Chat-open cancel already interrupted the first timeline page. Load-more, in-chat search, jump-to-day, sync-reload, chat-info media/links and the list's `list-full` / `list-chunk` preview walk still ran the same `history_message` reader after go-back, chat switch or list `Detach`.
- Those reads now take the session token (`_chatLoadCts` / info `Detach` / list `_messagePreviewReconcileCts`) and call `sqlite3_interrupt` only while that query is in flight. Links no longer open through `LoadMessagesForChatAsync` (no seed, no on-demand). List `Detach` also stops batch release and preview hydrate (`!_attached`).
- Background work stays: persist, socket, send, on-demand history, and tip reconcile (`post-replay`, `history-chunk-tip`, `history-quiet`, chat-open heal). A cancellable list walk does not join the background full-reconcile gate.
- Check on Mobile: open a chat, start load-more or search, go back before it finishes, open another. The second `load-sql` should not wait on the abandoned page. Leaving the list mid `list-full` should stop further chat reads.

## Chat open — cancel the timeline read when leaving

- Dump `4ffe5ffc`: `*2975` started at 19:36:14, then `aborted` `stage=after-load` `reason=cancelled` at 19:36:35. `_chatLoadCts` already cancelled the paint, but `LoadMessagesForChatAsync` had no token, so the SQLite page ran the full 21 s and the next open waited behind it. Going back and forth stacked those abandoned reads.
- Open now passes the load token into the façade. Cancel calls `sqlite3_interrupt` on the timeline reader, skips seed / on-demand, and journals `aborted` `stage=during-load`. Same idea as dropping the in-flight job when the conversation model opens another chat.
- Check on Mobile: open a chat, go back before bubbles paint, open another. The journal should show `during-load` quickly, and the second `load-sql` should not inherit the first wait.

## Chat open during catalogue persist — WAL reader

- Mobile dump `4ffe5ffc` (package 2.6.41.0, ARM Low): chat-open SQL sat at 5.7–21 s while `catalog full-persist` (448 rows, 24 s) and OnDemand `sync-apply` ran. `preferFast=True` on every open, so this was not the 2 s materialize delay. A quiet reopen of the same chat in the previous run was 25 ms.
- `unison.db` now opens in WAL with a 2 s busy timeout. Timeline and preview reads (`HistoryMessageStore`, `HistoryChatPreviewStore`) use a second sqlite-net pool slot so they are not stuck behind the writer. Same split as a phone companion that never lets a history write stall opening a chat.
- Check on Mobile: cold start, wait until the list paints, open three chats while the history banner is still up. `chat-open` `load-sql` should stay near the quiet-run tens of milliseconds, not seconds.

## Legacy list tap — skip the duplicate open

- Legacy `ChatListView` raises `ChatSelected` from both `SelectionChanged` and `ItemClick`. `ShellView.OpenDetailAsync` now ignores the second event while the same JID is in flight, matching Unison `TryBeginListChatOpen`. The overlapping `CompleteActiveChatLoadAsync` was clearing `PreferFastTimelineLoad`, so Mobile waited the 2 s materialize delay on every tap.
- `CompleteActiveChatLoadAsync` only clears `PreferFastTimelineLoad` if this load still owns `_chatLoadCts`.

## Chat open on Creators Update (15063)

- `ChatComposerInput` no longer sets `RichEditBox.DisabledFormattingAccelerators` on Creators Update. That property arrived in Fall Creators (`10.0.16299`); the package still installs on `10.0.15063`, and `TargetPlatformMinVersion` 16299 hid the mismatch from the compiler. Instantiating `ChatDetailView` threw, Unison showed an empty pane, and Legacy left the row selected. PC (16299+) was unaffected. Ctrl+B/I/U still go through the composer `KeyDown` path on 15063.
- Realize `ChatDetailView` only **after** the detail host is Visible. On Mobile Minimal the host starts Collapsed; Creators Update can leave `x:Load` unrealized. `DeferredXaml.Realize` toggles the gate off and on if the instance is still missing, and `DeferredXaml.Ensure` retries `Bindings.Update` + `FindName`.

## Mobile Minimal — list tap opens the conversation pane

- List tap now calls `SelectChat` + `ApplyChatPaneState` **before** binding the detail. On Minimal, `ChatDetailHost` stays Collapsed until NarrowDetail; gating the pane switch on `HasActiveChat` left the user on the list.
- `ChatDetailView.HasActiveChat` is `_activeChat != null`, not `ActiveChatGrid.Visibility`. A Collapsed ancestor must not make Prepare look like a failed open.
- `ChatListView` handles `ItemClick` as well as `SelectionChanged`. Re-tapping the already selected row does not raise `SelectionChanged`; after a failed open the row stayed highlighted and later taps never invoked the open. `ItemClick` also runs when `SelectionChanged` was skipped because the list was refreshing.

## Toast open while the chat list is still spinning

- `ChatListDeepLinkWait` (now Core) waits on the chat catalogue (`IChatStateStore.Chats`), not `VisibleChats`. While the list is held (first sync / cold toast) `VisibleChats` does not move, so a toast chat that reached the catalogue was never seen and the open gave up after 5 s.
- `ChatDeepLinkResolve` (UWP, shared by every `ChatsView` copy and the Legacy shell): after 5 s it releases the list hold so the spinner cannot stick, then keeps waiting up to 60 s for a chat a first sync has not written yet. A `PendingOpenChatJid` re-signal that lands mid-wait reruns the open instead of being dropped.
- A list tap clears a pending toast JID, so a late toast chat no longer opens over what the user picked.
- Root cause on warm toast: with Chats already on screen, `QueueOpenChatFromActivation` and `MainView.EnsureOpenPendingChatFromActivation` each called `NavigateToSection(Chats)`, and `NavigateInShellAndClear` on the same page type remounts it. Two new `ChatsView` instances (fresh transient list VM → empty list + spinner); the open ran on a page that had already left the screen, so on Mobile Minimal the chat (or community hub) opened off-screen while the visible page stayed on the list. `ShellViewModel.IsChatsPageShowing()` (`INavigator.CurrentShellRoute`) now skips that navigation, and `TryOpenPendingDeepLinkAsync` only consumes the JID on a hooked, loaded page.
- `chat-open` journal: `deep-link-chat-pending`, `deep-link-chat-missing`, `deep-link-not-activated`, `deep-link-failed`, `list-tap-not-activated`, `list-tap-failed`.

## Periodic silent MD connect (spike C2)

- Architecture exception: `Unison.Background` references `Unison.Socket` for `PeriodicSilentConnect` only (TimeTrigger when process dead / not keep-alive).
- `BackgroundMessageWebSocketTransport` + `BackgroundAuthLoader` open a short `WhatsAppSession`, journal raw frames, then set `PeriodicCatchUpPending` so open → FULL history fills SQLite (no SQLite in the winmd).

## Periodic catch-up C2 gates (keep-alive early return)

- `ForegroundAliveUtc` heartbeat while the UWP process holds the in-process path (launch/resume/visibility, LocationKeepAlive ticks, entered-background hold). Cleared on broker transfer / full suspend.
- `PeriodicCatchUpDecision`: `SkipKeepAliveAlive` early-returns when keep-alive + fresh heartbeat; `DrainBrokerSocket` / `StartSilentConnect` set pending for open → silent journal reclaim + FULL history into SQLite (no SQLite writes in the Background task). Silent MD login inside the winmd still deferred (arch exception).

## Periodic catch-up TimeTrigger (spike C1)

- `WhatsAppPeriodicCatchUpTask` runs on a 15-minute `TimeTrigger`: when a linked session exists and the broker does **not** own the socket, it sets `PeriodicCatchUpPending` (and stamps `PeriodicCatchUpLastTickUtc`). No WhatsApp login in the Background winmd.
- `SocketBrokerCoordinator` registers the timer alongside `SocketActivity` (`v673c1-r1`). Foreground `PeriodicCatchUpOnWakeService` drains the flag on resume/visibility and when the socket reports connected → `EnsureConnected` + `RequestFullHistoryOnDemand("periodic-catch-up-timer")`. See [Background toast + cache spike](Background-Toast-Cache-Spike) § Spike C.

## Background toast coalesce + summary cache (spike A/B)

- Broker toasts for the same chat share a stable 16-char tag (`BackgroundToastCoalesce`); the 2nd+ message replaces the toast with “Has new messages” (localized) and silent audio so Action Center is not flooded. Journal writes are unchanged.
- `BrokerToastSummaryStore` (`broker-toast-summary.json`) keeps per-chat counts for coalesce across BG activations; cleared on reclaim and on fresh-connect journal wipe. No SQLite in the background task. See [Background toast + cache spike](Background-Toast-Cache-Spike).

## Phase E flip: Unison.Domain

- New `src/Unison.Domain` (netstandard2.0, no project references) holds everything WhatsAppClient and Persistence read from Core: models, contracts, state, mappers, product policy and pure helpers (343 files). `Unison.Core` keeps ViewModels, factories, navigation and UI-only helpers (226 files) and references Domain.
- WhatsAppClient and Persistence now reference Domain instead of Core, so neither can reach a ViewModel. The move changed no code and no namespace (`Unison.Core.*` stays). Pacing, broker and timeline behaviour are untouched.
- E3–E6 of the Phase E plan are met by this split. E1/E2 (UI-owned bubble and chat row fed by deltas) remain a behaviour redesign and are not scheduled. See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) § Phase E — flip done as an assembly split.

## ConnectionHost end state

- `ConnectionHost` lost its dead compatibility surface: `Chats` / `ContactNames` / `PhoneContactNamesByJid` aliases, `INotifyPropertyChanged` (no subscriber; the phone change already notifies through `SelfProfileState`), and the public `ResumeAsync` / `TransferActiveSocketToBrokerAsync` / `PrepareForSuspendAsync` / `ShutdownAsync` / `Disconnect` / `IsTransportReady` that `ConnectionFacade` already reaches through their own hosts. `ConnectionHostDependencies` no longer carries the resume, broker and lifecycle hosts.
- Wire owners were already DI singletons; the host builds only `ConnectionOpenHost` and `ClearSessionOwner`. What remains is the connection owner, so it stays. FULL pacing, broker cold restore and the Phase E flip are behaviour or redesign work, not refactor, and stay out (see [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) § Agent execution boundaries).

## Chat search, jump to day, location, photo/video Status, stickers

- **Search in chat:** `IHistoryMessageStore.SearchMessagesInChatKeysAsync` (`Body LIKE`, escaped, revoked rows skipped, no FTS) behind `IMessageService.SearchMessagesInChatAsync`. `ChatDetailViewModel.Search` debounces 300 ms, steps hits newest-first and reaches them through `NavigateToQuotedMessageAsync`; the Search menu item is live in all four shells.
- **Jump to day:** `ListMessageDayMarkersForChatKeysAsync` groups the newest 400 rows by local day; `ChatDayPickerDialog` (UWP) lists them and jumps to the first message of the day.
- **Send location:** `ILocationPicker` (Core) / `LocationPickerService` (UWP, `Geolocator`, current position only) → `IMessageService.SendLocationAsync` → `LocationContent`. New `ChatMessageKind.Location` / `ChatPreviewKind.Location`; inbound, live and history `LocationMessage` map to it (content = name, else address, else `[Location]`). Lat/lng are not stored (no schema change); the bubble is a text bubble, no map card.
- **Photo and video Status:** `IStatusService.PublishImageStatusAsync` / `PublishVideoStatusAsync` share the text publish flow (ack wait, refusal rollback, local persist with the media in `IMediaCache`). Audience is every contact; no caption screen. Video is not trimmed or transcoded: over 30 s or 16 MB is refused (`StatusVideoLimits`).
- **Stickers:** `IStickerPicker` / `StickerPickerService` take a `.webp` or turn JPG/PNG into a 512 px WebP through `WebPEncodeRGBA` in the packaged `libwebp.dll` (JPG/PNG refused when the DLL has no encoder). `IMessageService.SendStickerAsync` → `MediaContent(Sticker)`. Entry is "Create sticker" on the Stickers tab.
- Tests: the three long-standing failures were stale expectations (soft-delete tombstone keeps text, group JIDs normalise lower-case, history apply is queued) and now match the code; the suite is fully green.

## IWhatsAppSocket is gone
 legacy god interface is split into slices. `IWireConnection` (state, health, diagnostics, lifecycle) is what the socket slot holds; `IMessageWireSocket`, `IGroupWireSocket`, `IChatAccountSocket`, `IChannelWireSocket`, `IHistoryWireSocket` and `IContactWireSocket` each cover one role, on top of `IWireSocket` (readiness + message id). `IAvatarSocket` now extends `IWireSocket`, and the group and channel slices extend it. The `Bridge*` adapters and the slot readers that only send take a `Func` of their slice; event wiring and the key-store capture use `SocketBridge` on the UWP side. `IWhatsAppSocketProvider` and the two events that were never raised are removed. No behaviour change.

## Connection host leaves UWP

`WhatsAppService` is now `ConnectionHost` in `Unison.WhatsAppClient/Connection`, together with `ConnectionHostDependencies` and `CurrentSocketHealthHost`. The UWP pieces it used are ports: `IDispatcher` instead of `AttachedUiDispatcher`, a required `IAppMemoryInfo`, `IReconnectRequiredToast` and `IPairingTraceSink` (UWP adapters over the background toast presenter and `SessionLogger`). The verbose log switch and the protocol sink stay on UWP in `VerboseLog`. Move-only: timers, the incoming pump and broker transfer behave as before, and log tags are unchanged.

## Intake journal for the incoming pump

The socket acks before the app stores a message, and the pump backlog lived only in memory. `IncomingMessagePump.Enqueue` now appends every decrypted message to `IIncomingIntakeJournal` (`IncomingIntakeJournal` in Persistence, epoch folder, 150 ms batched) under the same lock as the queue enqueue. After 2 s idle it flushes the pending-incoming journal and trims its own records up to the last sequence. Records carry a per-process session, so trimming never touches what an earlier process left. Boot recovery replays those as offline (no toast), skipping ids already in SQLite or the pending journal, and drops them only after the new copies are written. Suspend flushes both journals. The ack order and the merger rule are unchanged.

## Measure cold-restore candidates

First connect per process journals `cold-restore-probe` with the previous owner, whether its socket is still registered, the Noise snapshot age and a `candidate` verdict, read before the clear overwrites them. This is the measurement the cold-restore design asks for before any code; behaviour is unchanged.

## Feed the incoming journal again

The SQLite timeline move dropped the only `QueuePendingIncoming` call, so the incoming journal stayed empty: boot recovery and post-flush compaction ran against nothing, and a message acked by the socket lived only in the pump and the 750 ms pending queue until the flush. `MessageFacade.QueueIncomingPersist` journals the message again (150 ms batched append) before it joins the pending queue; the flush compacts it out once SQLite has it.

## Park frugal list Continues during enrichment

On PreferFrugal Active, budgeted `ScheduleRefreshVisibleChatsContinue` slices are parked while Groups/Names/Avatars enrichment owns the dispatcher (unless cold first-viewport populate). Dirty flag stays set so one coalesced rebuild runs when enrichment clears — cuts the W10M Continue storm after chat open during sync.

## Lock Signal sender-key encrypt/decrypt RMW; default async persist

Group sender-key load→crypto→store now holds `_sessionLock` (parity with 1:1 session RMW). Local sender-key init and distribution writes share that lock; disk persist defaults to the per-key async queue instead of `.Wait()`.

## Defer force-reconnect while offline stanza drain progresses

Offline handlers run off the serial dispatch chain, so a quiet inbound path during replay used to look like `socket-no-inbound-response`. Health now defers while `IsDrainingOffline` unless offline progress itself stalled (same 75 s budget as node-queue stall). SocketBridge exposes drain depth / stall; journal records offlinePending/offlineStalled on force-reconnect.

## Soft reconnect network-up, dispatch duration metrics, Signal RMW lock

Reconnect backoff is cancellable while the soft-reconnect slot is held: WinRT `NetworkStatusChanged` → `INetworkAccess.InternetBecameAvailable` → `SoftReconnectCoordinator.NotifyNetworkAvailable` cuts the delay so connect runs without waiting the ladder. ConnectionHandler records last dispatch duration/tag into the health journal and runtime snapshot. Signal `DecryptWithExistingSession` keeps `_sessionLock` for the full load→crypto→store cycle so encrypt∥decrypt cannot race the same JID session (disk persist stays async).

## Wire real node-dispatch stall metrics; unblock Signal decrypt persist

ConnectionHandler exposes QueuedNodeProcessingCount, PendingQueryCount and HasStalledNodeProcessing from the serial dispatch chain; SocketBridge stops stubbing them so health can see stuck handlers. Signal decrypt session disk writes enqueue per-JID instead of .Wait() on the dispatch path.

## Park offline text sends and drain them on reconnect

Text that exhausts the in-send retry on socket/transport miss stays pending (journal text-parked) instead of failed. On offline-replay release with a ready transport, OutgoingPendingResend drains pending from-me texts from SQLite (same message id). StaleOutgoingSweep no longer fails leftover pending on boot.

## ReconnectLifecycleOwner owns the auto-reconnect port

IReconnectLifecyclePort moves from WhatsAppService to Unison.WhatsAppClient ReconnectLifecycleOwner (DI). ReconnectHost resolves it lazily. Initialize, connect, pairing stage 2 and the pairing traces stay host entry points behind delegates.

## ConnectionResumeHost owns resume and the broker reclaim

IConnectionResumeHost (broker reclaim, broker reconnect consume, force-fresh latch, pump restart, soft reconnect, journal) moves from WhatsAppService to Unison.WhatsAppClient ConnectionResumeHost (DI). Registration, ensure-connected and the shared key store check stay on the host as lazy delegates. The service no longer holds IncomingMessagePump.

## ConnectionLifecycleHost owns suspend and shutdown

IConnectionLifecycleHost (journal flush, pump drain/reset, health stop, background cancel, socket teardown, persist tail budget) moves from WhatsAppService to Unison.WhatsAppClient ConnectionLifecycleHost (DI). The force-fresh-on-resume latch moves into ConnectionSessionFlags so lifecycle and resume share it.

## ConnectionBrokerTransferHost owns the broker transfer port

IConnectionBrokerTransferHost (ready check, broker-owned check, health stop/restart, display-name persist, socket transfer, journal) moves from WhatsAppService to Unison.WhatsAppClient ConnectionBrokerTransferHost (DI). Suspend and status publish stay lazy delegates to the host. Still answers true only when the socket reports ownership moved.

## BrokerReconnectConsumeHost owns the broker reconnect consume

Interprocess lease, broker ownership snapshot and broker socket + Noise teardown move from WhatsAppService to a DI class in Unison.Uwp (SocketActivityInformation is WinRT). Resume calls it through the service field.

## ConnectionHealthHost owns the health monitor

Health monitor start/stop, silent-chain arm/disarm, loop bodies and the health owner port move from WhatsAppService to Unison.WhatsAppClient ConnectionHealthHost (DI). ConnectionHealthSocketHost and IConnectionHealthOwnerPort leave Unison.Uwp. The service no longer holds SyncProductPolicy or IUsyncGate.

## WhatsAppService-Extraction: safe leftovers done

Partials table: Persistence, SessionFlagsHost and HistoryHosts removed; the type is four files (~1.8k lines). What is left is the connection core (pump, health timers, broker, auto-reconnect, FULL chain).

## IConnectionSoftReconnectHost leaves WhatsAppService

`Unison.WhatsAppClient/Helpers/Connection/SoftReconnectHostOwner` forwards the two scheduling entry points to `SoftReconnectCoordinator` and the catch-up reconnect fallback (reconnect loop untouched). The two resume-flag members moved next to the other `IConnectionResumeHost` members in `Connection.cs`; `WhatsAppService.HistoryHosts.cs` and `WhatsAppService.SessionFlagsHost.cs` deleted.

## IHistoryCatchUpHostPort leaves WhatsAppService

`Unison.WhatsAppClient/Helpers/History/HistoryCatchUpHostPortOwner`: quiet waits, enrichment and catalogue persist go to their owners; health-monitor stop and status publish stay on the host as delegates (monitor body untouched). The dead `WhatsAppService.Persistence.cs` partial (no callers) and the service's `IHistoryChatPreviewStore` dependency are gone.

## IStartupUiHost is StartupMaintenanceHost

`StartupMaintenanceHost` implements `IStartupUiHost` (it already owned both bodies); DI resolves it instead of `WhatsAppService`. The service drops its public `LoadPersistedUiStateAsync` / `StartDeferredStartupMaintenance` forwards.

## WhatsAppService-Extraction: host diet batch

Partials table brought up to date (StartupPhases, IncomingPump, HostAdapters, OutgoingHost removed; Identity is two forwards) and a "host diet" slice listing the new owners, the client-free socket factory, the ctor diet and which owners are build-verified only.

## WhatsAppService dead-member sweep

Removed the unread `SyncStatusChannel` dependency, `CurrentUserAvatar`, the service's own `IsCurrentSocket` (socket wiring has its own) and `UsesSingleMediaDownloadSlot` (the media download gate asks `ISystemInfoProvider.IsMobile()` directly).

## IOfflineReplayHost leaves WhatsAppService

`Unison.WhatsAppClient/Helpers/Connection/OfflineReplayHostOwner` (active chat, app visibility, catch-up host, catalogue persistence, diagnostics; the "synced" publish is a delegate to the host). `WhatsAppService.IncomingPump.cs` deleted; the service drops `ActiveChat` and `SchedulePersist`.

## Placeholder resend socket and bound-mutation gate leave WhatsAppService

`IPlaceholderResendSocket` -> `Unison.WhatsAppClient/Helpers/Messages/PlaceholderResendSocketOwner` (socket slot). `IBoundMutationGate` -> `Unison.Uwp/Services/UiBoundMutationGate` (needs `AttachedUiDispatcher.Current`, WinRT). DI no longer resolves either from the service.

## Self-identity aliases and label log leave WhatsAppService

`SelfIdentityAliases` (auth slot + socket slot + alias table) files our PN <-> LID pair in the table and/or on the socket; `ContactLabelDecisionLog` writes the contact-label rejection lines. Both in `Unison.WhatsAppClient/Helpers/Contacts`, DI singletons. `WhatsAppService.Identity.cs` is down to `ResolveDisplayName` / `GetCanonicalJid`; dead `SanitizeContactLabel` and its sanitizer field removed.

## Socket event wiring no longer goes through WhatsAppService

`SocketEventHandlerWiring` is a DI singleton over the wire owners (QR, socket façade, inbound node, decrypted message, `ConnectionSessionHost`, `OfflineReplayWireHost`) and the socket slot; the factory calls it directly. `ConnectionSocketSessionRequest.WireOwner` is gone. `WhatsAppService.HostAdapters.cs` (wire accessors) and `RegisterSocketAliases` deleted; four wire owners and `FirstSyncHold` left `ConnectionHostDependencies`.

## Socket factory resolves remote façades from DI

`UwpConnectionSocketSessionFactory` takes a `SocketRemoteFacades` bag of lazy `Func`s (chats, contacts, messages, groups) instead of reading them off the `WhatsAppService` wire owner. The service drops `GroupFacade` / `ChatsFacade` and the group-façade resolver; `Messages` / `Contacts` are private.

## Sent-message retry lookup comes from DI

`PersistedMessageLookup` is a DI singleton (history store + `IJidResolver`). `UwpConnectionSocketSessionFactory` passes its `ResolveSentForRetryAsync` to the remote hooks; the service drops the lookup, `ResolveSentMessageForRetryAsync` and its `IHistoryMessageStore` dependency.

## WhatsAppService drops dead SaveMessageAsync

`SaveMessageAsync` had no callers (live writes go through `LiveMessagePersist` from the façades / outgoing owner). Removed with the service's `LiveMessagePersist` dependency.

## Store warm-up leaves WhatsAppService

Person / group-roster / chat store warm moved to `Unison.Persistence/CatalogStoreWarmup` (Core contracts only), started by the App right after the client is built. The service drops the three store dependencies.

## WhatsAppService ctor diet

Dropped eight unused ctor/`Create` parameters (avatar fetcher, media cache, catch-up continuation, initial-sync state, startup and post-replay coordinators, pending queue, list-paint gate), their dead fields and the unread `IsHistoryCatchUpBannerActive`. Those singletons are still built by their other consumers.

## WhatsAppService window flag comes from DI

`IsAppWindowVisible` reads the injected `IAppVisibility` (via `ConnectionHostDependencies`) instead of the `App.Services` locator with an `App.IsWindowVisible` fallback.

## SelfAccountReader leaves WhatsAppService

Account snapshot, phone digits and own-number echo check moved to `Unison.WhatsAppClient/Helpers/Contacts/SelfAccountReader` (DI singleton over the auth slot + `ISelfMarkerNaming`). The service no longer builds its own `SelfMarkerNaming`; `CurrentUserPhone` forwards.

## Post-sync maintenance hosts leave WhatsAppService

The three post-sync ports that schedule each other (`IPostSyncMaintenanceIoHost`, `IPostReplayMaintenanceHost`, `IPostMessageEnrichmentHost`) are one owner, `PostSyncMaintenanceIo`, in `Unison.WhatsAppClient/Helpers/Connection`. It also owns the "waiting for list paint" latch and its `ChatListInitialPaintGate.Released` handler. The post-replay quiet wait and delayed-bulk decision come from `PostReplayMaintenanceCoordinator` as delegates, so WhatsAppClient takes no product type; façades are resolved lazily. `StartupMaintenanceHost` gets it as its post-sync I/O instead of the client. Same journal events and the same order (messages first, then names / groups / avatars). `WhatsAppService.HostAdapters.cs` keeps only the wire-owner accessors. Check on the device: cold start with offline messages; names, groups and avatars still fill in after the list paints.

## Conversation resync host leaves WhatsAppService

`IConversationResyncHost` is now `ConversationResyncOwner` in `Unison.WhatsAppClient/Helpers/Connection`, over `StartupMaintenanceHost` (wipe + resync, cache wipe) and a host-supplied app-state re-report (`SocketBridge.ResyncAppStateReportingAllAsync` on the live socket). Failures of the re-report are still logged and swallowed. `WhatsAppService` loses `ResyncConversationsAsync` / `ClearConversationCachesAsync` and the port. Check: Settings, resync conversations.

## Runtime snapshot leaves WhatsAppService

`WhatsAppService.DiagnosticsHost.cs` is gone. `IRuntimeSnapshotSource` is `RuntimeSnapshotOwner` in `Unison.WhatsAppClient/Helpers/Diagnostics`, a DI singleton that reads the shared connection, sync, pump, persistence and send counters. The client only supplies `IsConnecting` and the last connection-event time (`RuntimeSnapshotHostFacts`); the WebP codec probes stay in UWP (`WebPSnapshotFields`). `App` attaches the registered source instead of the client. Same snapshot fields. Check: export a diagnostics report and confirm the health samples still fill in.

## Outgoing message host leaves WhatsAppService

`WhatsAppService.OutgoingHost.cs` is gone. `IOutgoingMessageHost` is `OutgoingMessageOwner` in `Unison.WhatsAppClient/Helpers/Messages`, a DI singleton over the socket slot, `LiveMessagePersist`, `ChatCatalogPersistenceHost` (outbox queue + debounced save), `ConnectionSessionHost.InvalidateSocket`, `ConnectionEventHub`, `SendDiagnosticsCounters` and diagnostics. Ensure-connected still goes through the client (`IConnectionEnsureHost`, resolved lazily); reconnect is unchanged. Same send journal lines (`text-attempt`, `text-accepted`, `text-failed`, `text-transport-attempt-failed`). Check on the device: 1:1 and group text, an image, an audio and a document; send while offline then reconnect.

## Send diagnostics counters leave WhatsAppService

The six send counters (attempt / success / failure and their last UTC stamps) are `SendDiagnosticsCounters` in `Unison.WhatsAppClient/Helpers/Diagnostics`, a DI singleton. The send host records through it and the runtime snapshot reads it; same snapshot fields. `SendDiagnosticsCountersTests` cover the never state and per-slot stamps.

## Background resolution gate leaves WhatsAppService

`IBackgroundResolutionGate` is now `BackgroundResolutionGateOwner` in `Unison.WhatsAppClient/Helpers/Connection`, a DI singleton over `StartupQuietWaits`, the socket slot, `SyncWorkGate`, `HistoryCatchUpHost`, `SyncStatusChannel` and diagnostics. Same answers and the same `background-resolution-deferred` line; `WhatsAppService` no longer implements the port.

## Startup quiet waits leave WhatsAppService

`WhatsAppService.StartupPhases.cs` is gone. The quiet wait, the memory-headroom retry and the startup phase trace are `StartupQuietWaits` in `Unison.WhatsAppClient/Helpers/Connection`, a DI singleton over the sync state, `ISyncPhaseTuning` (newly registered), `ISyncLoadMode`, memory and diagnostics. The phase trace now gets `IAppVisibility` from the constructor instead of `App.Services`. Same journal events (`quiet-wait`, `memory-retry`, `memory-abandoned`, phase brackets). `StartupQuietWaitsTests` cover idle, cancel, low memory and the trace.

## Self-name host leaves WhatsAppService

`IResolvedNameApplyHost` is now `ResolvedNameApplyOwner` in `Unison.WhatsAppClient/Helpers/Contacts`, a DI singleton over `ConnectionSlot<AuthState>`, `SelfProfileState`, `ISelfMarkerNaming` and `ConnectionSessionHost.PersistAuthState` (resolved lazily). Same reads (normalized self id / LID, auth and sidebar names, own-phone echo) and the same write (`Me.Name` + sidebar, save reason `self-push-name`). `WhatsAppService` no longer implements the interface. `ResolvedNameApplyOwnerTests` cover reads, no auth, echo and the write. Check: the sidebar still shows your own name after a cold start and after a push-name update.

## Usync identity heal leaves WhatsAppService

`ISelfIdentityHealHost` is now `SelfIdentityHealOwner` in `Unison.WhatsAppClient/Helpers/Connection`, a DI singleton over `ConnectionSlot<AuthState>`, `JidAliasTable` and `ConnectionSessionHost.PersistAuthState` (resolved lazily). Same decision (`SelfIdentityHealingDecision`), same log lines and save reasons (`usync-identity-heal` / `usync-identity-purge`). `WhatsAppService` no longer implements the interface. `SelfIdentityHealOwnerTests` cover heal, purge, matching pair and no LID.

## Chat-open metadata probe leaves UWP

`ChatOpenMetadataProbe` moved to `Unison.WhatsAppClient/Helpers/Diagnostics` as a DI singleton (`IRuntimeDiagnostics` + `IHistoryChatPreviewStore`). It no longer reaches `App.Services` itself; the four `ChatDetailView` code-behinds resolve it once when opening a chat. Same `meta-ram` / `meta-sql` events; still no group-metadata IQ. Check: open a 1:1 and a group; health log still shows both events.

## FileKeyStore leaves UWP

`FileKeyStore` moved to `Unison.WhatsAppClient/Helpers/Connection`. Same folder (`LocalFolder/SignalKeys` and its six subfolders), same file names and JSON, now through `IAppDataPaths` and `System.IO`; it takes `IRuntimeDiagnostics` instead of `RuntimeDiagnosticsService.Instance`. WinRT wrote key files transactionally; the port keeps that: write `name.tmp`, then `File.Replace` (copy + delete if the platform refuses), and loads only read `*.json`, so a killed write leaves the previous key. A write whose text is `{}` throws. The nine file DTOs are top-level `internal` in `Helpers.KeyStoreFiles`, and `Default.rd.xml` keeps that namespace for Newtonsoft. Logout's disk wipe gets a factory instead of calling `new FileKeyStore()`. `FileKeyStoreTests` cover sessions, pre-key batch + delta compaction, account, sender key, tc token, app-state collection, clear-all and a leftover temp file. Check on the device: cold start stays logged in and decrypts (Release build too), 1:1 and group send, log out and pair again.

## AuthStore leaves UWP

`AuthStore` moved to `Unison.WhatsAppClient/Helpers/Connection`. The credentials stay exactly where they were (LocalSettings container `WhatsAppAuth`, key `auth_state`, which the background task also peeks); UWP reaches them through the new `IAuthCredentialSlot` (`LocalSettingsAuthCredentialSlot`). The sender-key memory file is still `LocalFolder/sender-key-memory.json`, now through `IAppDataPaths` and `System.IO`. Still one DI instance, and the "present but unreadable" guard is unchanged. New: a save whose JSON lacks the keys throws instead of writing (what a .NET Native metadata loss would produce), and `Default.rd.xml` names `AuthStateDto` (now top-level `internal`) and the `MessageStore` outbox envelope. `AuthStoreTests` cover round trip, the background-peek fields, the unreadable guard, sender-key memory migration and clear. Check on the device: cold start stays logged in (Release build too), send in a group, log out.

## MessageStore leaves UWP (S4 steps 2–3)

`MessageStore` now reads and writes with `System.IO` under `IAppDataPaths.LocalFolderPath/MessageStore/{syncId}` (the same folders as before) and lives in `Unison.Persistence`. The write rules are unchanged: temp file, refuse a 0-byte temp, keep `.bak`, copy over the main file, delete temp; the incoming journal appends; files stay UTF-8 without BOM. Contact names and aliases are now serialized before the file is opened, so a serializer failure no longer leaves an empty file. The localized "You" label comes in as a `Func<string>`, and `ParticipantStripIdentity` moved to `Core.Helpers`. `[MessageStore.IO]` traces cover init paths, epoch rotation steps, large or slow writes and failed reads or writes (`io-*` diagnostics events). `Default.rd.xml` gives Persistence `Serialize="Required Public"`. Check on the device: open a chat with history, send while offline (outbox), conversation resync (epoch rotation), cold start.

## MessageStore ports (S4 step 1)

`MessageStore` still uses WinRT `StorageFolder` / `FileIO`, but no longer reaches `LocalSettingsAccess.Current`, `RuntimeDiagnosticsService.Instance` or `WhatsAppService.Log`. It takes `IAppDataPaths`, `ILocalSettings`, `IRuntimeDiagnostics` and an optional `Action<string>` log (DEBUG + VerboseLog, same gate as before). Behaviour unchanged.

## Media cache leaves UWP

`MediaCacheService` moved to `Unison.WhatsAppClient/Helpers/Messages`. It finds `LocalFolder/MediaCache/{Images,Audio,Documents,Video,VideoPosters}` through `IAppDataPaths` and reads/writes with `System.IO`. Same file names and `ms-appdata` URIs; empty files are still skipped on lookup. The UWP audio transcoder opens the audio folder via `StorageFolder.GetFolderFromPathAsync` on `LocalFolderPath`. Check on Mobile/PC: open an already-downloaded image/audio/video; download a new attachment.

## Debug send leaves UWP

The DEBUG-only `DebugSendService` moved to `Unison.WhatsAppClient/Helpers/Diagnostics`. It reads `debug-send.json` / `debug-send-allowlist.json` and writes `debug-send-result.json` in the local folder through `IAppDataPaths` and `System.IO`, and asks the portable session provider whether the transport is ready. Same files, same allowlist rules; not registered in Release.

## Legacy socket files deleted

`Client/SocketClient.cs`, `Client/PairingHandler.cs`, `Client/MediaUploader.cs`, `Client/OggOpusToWavConverter.cs` and `Services/AppStateSyncService.cs` (about 3000 lines) were on disk but out of the UWP csproj, so the compiler never saw them. They are deleted; git history keeps them. The rules now say "do not bring back" instead of "do not compile". No behaviour change.

## Avatar cache leaves UWP

`AvatarCacheService` moved to `Unison.WhatsAppClient/Helpers/Contacts`. It finds `LocalFolder/MediaCache/Avatars` through `IAppDataPaths` and writes with `System.IO` (`FileMode.Create`, same overwrite as `ReplaceExisting`) instead of `StorageFolder` / `FileIO`. File names, the `ms-appdata` URI and the stamp index are unchanged. An optional download delegate lets tests save without the network. Check on Mobile: chat list pictures after a cold start, a contact who just changed picture.

## Call signaling leaves UWP

`SocketCallSignalingChannel` moved to `Unison.WhatsAppClient/Calls`, next to `CallFacade`; it only needs the portable session provider, Socket and Voip. Audio and UDP stay in UWP (`UwpCallIoFactory`). The empty `LegacyInfoText` class is gone. Check on Mobile: incoming call rings, reject, outgoing call connects.

## Socket slot hosts leave UWP

`OutgoingReceiptHost` (`Helpers/Messages`) and `SlotConnectionSocketControl` (`Helpers/Connection`) moved to `Unison.WhatsAppClient` unchanged; both only need `ConnectionSlot<IWhatsAppSocket>` and `JidAliasTable`. Tests cover the slot control (connected vs transport open, detach, disconnect then dispose) with a recording `IWhatsAppSocket` proxy. Check on Mobile: logout, clear session, group send receipts (double tick in a group).

## Socket adapters leave UWP

`AuthStatePreKeyProvider`, `SignalRepositoryAdapter`, `DelegateSocketLog`, `KeyStoreAppStateStore` / `KeyStoreAppStateKeyStore`, `WaWebClientVersionService` and `QuotedMessageStub` moved to `Unison.WhatsAppClient/Helpers` unchanged (internal types became public to cross the assembly). `ProtocolLoggerAdapter` and `LocalizedChatStripLabels` were compiled but unused and are gone. Check on Mobile: connect and receive after a cold start, reply to a message (quote), sync app state (pin/archive from the phone).

## LID mapping storage and socket helpers leave UWP

`SqliteLidMappingStorage` and `LidMappingRow` moved to `Unison.Persistence`; the store now implements the new Core `ILidMappingRows`, and `LidMappingStorageAdapter` in `Unison.WhatsAppClient/Helpers/Connection` exposes it as the Socket `ILidMappingStorage`. Same `unison.db`, same `LidMapping` table; ILC keeps the row metadata. `ProfilePictureQueryCache`, `UsyncGate`, `SyncWorkloadLidMappingPersistPolicy` and `LidMappingPersistHost` moved to `Unison.WhatsAppClient/Helpers` unchanged. `Unison.Uwp/Data` now holds only `MessageStore`. Check on Mobile: a group with LID-only members shows names after a cold start; chat pictures still load.

## Socket port and wire adapters leave UWP

`IWhatsAppSocket` and its event args (`DecryptedMessageEventArgs`, `MissingMessageEventArgs`, `OutgoingMessageStatusEventArgs`, `DirtyNotificationEventArgs`) moved to `Unison.WhatsAppClient/Abstractions`. `PersistentKeyStore` (a WinRT `FileKeyStore`) left the interface; the one reader casts to `SocketBridge`. The eight `Bridge*` adapters (message, status, chat account, group, channel, contact block, history on-demand, alias registrar) moved next to their façades and take the new `IWhatsAppSocketProvider`, which `BridgeSessionProvider` implements. Move-only, except one netstandard fix: the alias registrar copies a read-only map with `Add`, since netstandard2.0 has no `Dictionary(IEnumerable<KeyValuePair>, comparer)` constructor. Check on Mobile: send, react, pin, delete, a group setting, block a contact, publish a text Status.

## Portable persistence — chat, status and history stores

`ChatStore`, `HistoryStatusStore` and `HistoryMessageStore` (with `ChatRow`, `HistoryStatusRow`, `HistoryStatusViewerRow`, `HistoryMessageRow`, `HistoryMessageReactionRow`, `HistoryPendingEditRow`, `MessageSecretRow`) moved to `Unison.Persistence`, and so did the helpers only they use: `ChatLocalStateApply`, `HistoryStatusMediaMerge` and `HistorySqlCursor`. `HistoryLiveMessageMapper` lives in `Unison.Core/Mappers`, and the thumb-cache URI rule is `Core.Helpers.MediaThumbCacheUri`, so Persistence still references Core only. Schemas, migrations and init order are unchanged; ILC keeps metadata for all 13 Persistence entities. Only `SqliteLidMappingStorage` (implements a Socket interface) is still in `Unison.Uwp/Data`. Check on Mobile: open a chat with history, scroll up to older messages, reactions and edits, a status with media, the chat list after a cold start.

## Portable persistence — four more stores

`HistoryMigrationStore`, `GroupRosterStore`, `PersonStore` and `HistoryChatPreviewStore` (with their rows) and `StaleOutgoingSweep` moved from `Unison.Uwp/Data` to `Unison.Persistence`, opening `unison.db` through `IAppDataPaths`. Schemas, table names and init order are unchanged; Release ARM builds and ILC keeps the entity metadata (`Default.rd.xml`). Check on Mobile: contact names, group members, chat list after a cold start.

## Portable persistence — first store

New project `src/Unison.Persistence` (netstandard2.0, references Core only). `CallLogStore` and `CallLogRow` moved there from `Unison.Uwp/Data`; the store takes the new Core `IAppDataPaths` (UWP: `WinRtAppDataPaths`) instead of reading `ApplicationData`. Same `unison.db`, same `call_log` schema, same sqlite package versions as UWP. Tests now open the store over a temp directory. See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) § Portable persistence for the S3 order. Check on Mobile: Recents still lists calls from before the update.

## History thumbnails leave UWP

`HistoryThumbnailMaterializer` moved to `Unison.WhatsAppClient/Helpers/History` as an instance class implementing both `IHistoryMessageThumbnailMaterializer` and `IStatusThumbnailMaterializer`. The folder path and row URI come through the new Core `IMediaCacheFiles`, which `MediaCacheService` implements; files are still written with `System.IO` on a worker thread. The `WinRtHistoryMessageThumbnailMaterializer` / `WinRtStatusThumbnailMaterializer` forwarders and an unused copy of `IsThumbCacheUri` are gone. Move-only; check on Mobile: thumbnails in a group after first sync, status thumbnails.

## Avatar fetch leaves UWP

`AvatarFetcher` and `ChatAvatarFetch` moved to `Unison.WhatsAppClient/Helpers/Contacts`. They reach the wire through `IAvatarSocketProvider` / `IAvatarSocket` (picture URL, group metadata, newsletter metadata, handshake flag). `IWhatsAppSocket` now extends `IAvatarSocket`, so `SocketBridge` answers the same calls unchanged, and `BridgeSessionProvider` hands out the same per-use socket. `ProfilePictureResult` is a WhatsAppClient type. `AvatarFetcher` implements `IGroupAvatarActions` directly; the `BridgeGroupAvatarActions` forwarder is gone. Move-only; check on Mobile: chat list pictures, a group with a parent community picture, a channel picture.

## Media download and JID helpers leave UWP

`MediaAvailability`, `MediaDownloadGate`, `BaileysMediaDownload`, `JidResolver` and `LidMappingMemoryAdapter` moved from `Unison.Uwp` to `Unison.WhatsAppClient` (public, `Helpers` / `Messages` namespaces). What tied `MediaAvailability` to UWP now comes through ports: renditions through `IMediaDerivation` (Core; UWP `MediaDerivationService` implements it, including `CanDecodeWebP`), the on-device journal through the injected `ISessionLogger`, WebP sniffing through `WebPSignature`. `PlayableAudioFile` is a Core model. The five failure traces that went through `WhatsAppService.Log` are plain `Debug.WriteLine` now, as elsewhere in the client (Debug builds print them without the verbose switch; Release is unchanged). Move-only otherwise; check on Mobile: open an audio, a sticker and a video.

## Offline tip flush no longer waits for itself

The tip heal at the end of each offline tip flush reconciled through `UiWorkKind.TipSlice`, whose offline-tip gate is the flush's own `IsBusy`. Every flush therefore sat at the 8 s ceiling, new tips piled up for the next one, and list chunks / chat open waited behind it (baseline: 42 `TipSlice/offline-tip` timeouts, gate busy minutes after replay). The heal now uses `UiWorkKind.TipHeal` (same gates minus offline-tip). Regression from the 2.5 hold rework; check on Mobile that tips still land in order during a long offline replay.

## Lifecycle baseline — list line

`LifecycleBaseline` adds `list: containers=… visible=… gcMbMax=…` from `chat-list-ui` / `chat-list-lifecycle` lines. The list churn investigation found no defect (see [Lifecycle baseline](Lifecycle-Baseline) findings). Diagnostics only.

## Lifecycle baseline — during-call counts

`LifecycleBaseline` now has a `during-call:` line (hold timeouts, `ui-stall`, `ui-slow-work` counted only while a call is live). Call-active is synced from the attached `CallRuntimeDiagnostics` Phase before each journal line is rolled up. Diagnostics only; no behaviour change.

## Lifecycle baseline in the health report

`LifecycleBaseline` (`Unison.Core/Helpers/Diagnostics`) rolls journal events up into a **Lifecycle baseline (ms)** section of the runtime health dump: startup phase times, quiet waits, chat-open SQL / seed / rendered, mark-read receipts, `refresh-visible` build / total / incomplete, watchdog stalls, and UI hold timeouts per kind and gate. New page [Lifecycle baseline](Lifecycle-Baseline) has the capture run, the first desktop baseline, findings (SQL is not the bottleneck; the offline-tip gate is) and the ordered next tasks. Diagnostics only; no behaviour change.

## Background picture batch yields to chat open

`ChatAvatarPolicy`'s background batch now waits on the new `UiWorkKind.AvatarBatch` (timeline gate, 12 s ceiling, sticky per batch) before each fetch, so CDN traffic stops competing with a chat's first paint. It pauses in place instead of deferring, because the deferred-avatar retry is capped and disabled on the lowest tier. Visible requests, including the opening chat's own picture, are unchanged. Behaviour change; check on Mobile: open chats while the "Carregando fotos" batch runs.

## Phase D stage 4 — storage wipe port, one `AuthStore`, more host state to DI

- `ISessionStorageWipe` (`Unison.WhatsAppClient/Abstractions`) carries the disk / OS steps of logout: credentials, Signal keys (captured from the live socket before it is disposed), Noise session, message and roster stores, reconnect toast, notifications. UWP implements it as `UwpSessionStorageWipe` (DI). `ClearSessionOwner` takes the port plus the connection / UI lambdas; step order is unchanged. Notifications are cleared through `INotificationService` instead of `NotificationService.Instance`.
- `WhatsAppService` built its own `AuthStore` while DI registered another for `IAuthPersistence`. `AuthStore` keeps per-instance state (the unreadable-credentials guard, sender-key memory lock and last write), so there is now one DI singleton serving both.
- `BackgroundDisplayNamesPersistence` and `ActiveChatCacheSideEffects` are DI singletons; the latter is resolved at startup right after the host, since it subscribes to `ActiveChat.Changed` in its constructor.
- `IOutgoingReceiptHost` is `OutgoingReceiptHost` (UWP, DI) with the group recipient count cache; `WhatsAppService.Receipts.cs` is gone.
- Dead host fields `_receipts` / `_jids` removed.

No threshold or order change. Worth an on-device logout → QR → re-pair pass.

## Phase D stage 4 — `OfflineReplayWireHost` and `ReconnectHost` (netstandard)

`OfflineReplayWireHost` (`Unison.WhatsAppClient/Helpers/Connection`) owns the history-sync wire owner, offline-replay release, its first-release latch and the offline-synced watchdog. `ReconnectHostAdapter` moved to WhatsAppClient as `ReconnectHost`, with `IReconnectLifecyclePort`. `IConnectionSocketControl` gained `IsTransportOpen` / `IsHandshakeComplete`. Move-only; the move-only path for the host ends here (health socket hosts are typed on the UWP socket, `ClearSessionOwner` is UWP wipe I/O). Needs an on-device pass: offline replay / FULL after offline, "Updating…" banner clear, network-drop reconnect, QR / 515.

## Phase D stage 4 — `StartupMaintenanceHost` (netstandard)

`StartupMaintenanceHost` (`Unison.WhatsAppClient/Helpers/Connection`) owns persisted UI load, deferred startup maintenance, post-sync enrichment, conversation resync, inactive-cache release and self-profile auth sync (owners already in WhatsAppClient; construction left the host). `IStartupMaintenanceHostPort` keeps connection-state init, window visibility, quiet/memory waits and the phone INPC on `WhatsAppService`. Move-only; cold-start / deferred / resync behaviour unchanged.

## Phase E closed at mutations; audio playback prep fix

Outgoing audio playback prep ran on a DTO copy since the send envelopes, so the timeline bubble never got its playable URI. It now runs inside `OutgoingMediaSend` on the accepted bubble. Phase E stops at the mutation envelopes: timeline, `Ensure*Available`, inbound and receipts keep the live Core `ChatMessage`, and the Core → WhatsAppClient flip is not scheduled. Details in [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) § Phase E — closed at mutations.

## Phase E — Auto I/O envelopes (send, react, pin, delete, chat flags, mark-read)

Client-owned ports under `Unison.WhatsAppClient/Io`: text/media send, react, message pin, delete-for-me/everyone, chat pin/favourite/mark-read. Core façades adapt for ViewModels. No csproj flip; timeline still Core-shaped.

## Phase D stage 4 — `ChatCatalogPersistenceHost` (netstandard)

`ChatCatalogPersistenceHost` (`Unison.WhatsAppClient/Helpers/Chats`) owns the persist scheduler, both debounce timers (`ChatCatalogDebounceTimer` moved with it), the row buffer, `ChatCatalogDiskPersistence` and `OfflineReplayFlush`, and implements `IChatCatalogPersistence`, `IChatCatalogPersistHost` and `IOfflineReplayFlushIoHost`. DI resolves `IChatCatalogPersistence` and `OfflineReplayFlush` from it, so neither builds `WhatsAppService` any more. Debug prefix is `[ChatCatalogPersistenceHost]`. Move-only.

## Message store — one instance

`WhatsAppService` used to build its own `MessageStore` beside the DI singleton the facades use. Epoch rotation (logout wipe, conversation resync) ran only on the host's copy, so the singleton kept its own write lock, cache and the previous epoch folder until restart. The host now takes `IMessageStore` from DI.

## Phase D stage 4 — `ConnectionSessionHost` (netstandard)

`ConnectionSessionHost` (`Unison.WhatsAppClient/Helpers/Connection`) owns auth persistence, pairing restart, socket invalidate, logout notice, session-cleared event and the auth / session-initialized / socket-error / connection-update wire owners, plus `LatchFatalSession`, `ReportStreamError` and the pre-session close threshold. `WhatsAppService` answers `IConnectionSessionHostPort` (health stop, status publish, pairing trace, self alias filing, self phone persist, post-replay, `AuthStore` save). `ClearSessionOwner` stays wired in the host: its steps are UWP storage and UI wipes. The unused `WaitForSessionEstablishedOwner` is deleted. Debug prefix for these lines is now `[ConnectionSessionHost]`. Event order (QR, 515, fatal, logout) unchanged.

## Phase D stage 4 — `HistoryCatchUpHost` moves to netstandard

`HistoryCatchUpHost` now lives in `Unison.WhatsAppClient` (`Helpers/History`). The live socket reaches it through `IConnectionSocketControl` (UWP: `SlotConnectionSocketControl` over the socket slot), on-demand stanzas through the DI `IHistoryOnDemandSocket` (the bridge, same socket), and soft reconnect through `SoftReconnectCoordinator`. `SocketOwnedHistoryOnDemand` is gone. Verbose log goes through `ProtocolRuntimeLog`, which the host already routes to `WhatsAppService.Log`.

## Phase D stage 4 — history catch-up cluster leaves the host

`HistoryCatchUpHost` (UWP, DI) owns the FULL / catch-up / silent chain / hydration / first-sync release owners and implements the history host ports; `WhatsAppService` loses about 900 lines and five interfaces. Move-only: no threshold or order change.

## Chat list — visible reconcile converges in one pass

`ChatListVisibleReconcile` drops stale rows first and moves only rows off the longest already-ordered run. A dozen stale rows near the top no longer turn into one Move per row below them (dozens of budgeted passes, each a visible flicker).

## Phase D stage 3 — fixed history pacing leaves the host

FULL / ON_DEMAND / hydration timing constants moved from `WhatsAppService` to `HistoryOnDemandPacing`, pinned by tests. Move-only: no value changed.

## Phase D stage 2 — reconnect adapter from DI

`ReconnectHostAdapter` (soft reconnect + auto-reconnect loop I/O) and `CurrentSocketHealthHost` are built in `App.ConfigureServices`; the connect lifecycle port is resolved lazily. Reconnect loop errors raise on `ConnectionEventHub`. No delay or threshold change.

## Phase D stage 1 — connection events and first wire owners in DI

`IConnectionEventSource` is now `ConnectionEventHub` (DI) instead of `WhatsAppService`. Session-established gate, first-sync list-hold latches and decrypted counters moved out of host fields into DI singletons. QR / socket-facade / inbound-node / decrypted-message wire owners are built in `App.ConfigureServices`. No reconnect / FULL / pump / broker behaviour change.

## Build 33 — call screen + Phase D host hygiene

Startup failure screen (green + save-to-disk) and package `2.5.33.0`. Call screen from live offers (see entry below). Phase D Auto batch 2: remaining one-liner host forwards inlined onto owners; catch-up / offline / diagnostics hosts and the constructor wiring moved to `WhatsAppService` partials (main ~820 lines). No FULL / pump / broker / silent-chain change. Wire owners stay constructed in the host ctor until on-device + Opus.

## Call screen (Legacy) — ringing from live offers

`CallFacade` now tracks the one active call from the socket's live call statuses (`ActiveCallEventPolicy`: fresh offer from someone else rings, terminal status for the same id ends it, stale replays never ring). `CallScreenViewModel` + `LegacyCallView` show it in a full-window popup over any theme: square photo/placeholder with WHATSAPP CALL brand, status (dialing / receiving / running time), name, number, and a square-key dock (speaker, mute, bluetooth, end call ×2, message). Media is still not ported: the screen can reject or hang up, not answer. See [VoIP](Voip).

## Build 32 — catch-up FULL request gets an ack deadline

b31/b32 after pairing: `full-history-requested` + banner, then no ack journal of either kind and the snapshot showed no FULL pending while the banner and the enrichment hold stayed up. The watchdog only arms on an accepted ack, so an unanswered or silently dropped request left nothing to finish the catch-up. `FullHistoryAckDeadlineDispatch` is armed at send for catch-up requests (deadline = catch-up idle abort): an unacked request is cleared and the catch-up finished (`full-history-ack-missing`); a banner with no FULL request behind it is finished (`full-history-catch-up-orphaned`). Accepted requests are left to the watchdog. No FULL / catch-up / silent-chain number changed.

## Build 31 fixes — rejected FULL ack ends catch-up; chat-list release budget

A rejected FULL_HISTORY ack clears the registry, so no watchdog or quiet lot could ever finish the catch-up it opened: banner, deferred enrichment (avatars) and toast suppression stayed up for the session (b31 fb8e90ad, after pairing). `FullHistoryAckRejectedDispatch` now finishes the catch-up (`full-history-ack-rejected`, releases enrichment) when it is active; both ack outcomes are journaled (`full-history-ack-accepted` / `-rejected`). Chat-list release ticks timed the per-turn budget from before skipping rows already on screen, so every tick released only the first batch (437 rows in 51 ticks on Low); `ChatListReleaseBudgetPolicy` starts the clock at the first add. No FULL / catch-up / silent-chain number changed.

## VoIP skeleton — Unison.Voip + reject/terminate (Opus review next)

New Unison.Voip package (ports ICallAudioSource/Sink, ICallUdpTransport, ICallSignalingChannel, CallSession). Socket UseCases RejectCall / TerminateCall match meowcaller stanza shape. CallFacade / ICallService + UWP stub IO factory and SocketCallSignalingChannel in DI. Engine modules (stun/relay/srtp/mlow) are scaffolds only — no audio yet. Primary SOT: [purpshell/meowcaller](https://github.com/purpshell/meowcaller); Baileys.cpp discarded. See [VoIP](Voip).

## Phase D — socket/auth slots and reconnect adapter leave WhatsAppService

`_socket` / `_authState` are now `ConnectionSlot<T>` DI singletons (WhatsAppClient). Health hosts read the slot (`ConnectionHealthSocketHost`, new `CurrentSocketHealthHost`). Soft / auto reconnect and pairing stage-2 host I/O moved to `ReconnectHostAdapter` (owns `SoftReconnectCoordinator`) behind `IReconnectLifecyclePort`. Wire-owner assembly stays in the constructor. No policy, threshold or ordering change; needs an on-device pass (QR / 515 stage 2, network-drop reconnect, live + offline replay, suspend/resume, pump stall, phone logout).

## Auto batch after Phase D — host forwards + partials (Opus quick review)

About 45 low/medium mechanical edits: WhatsAppService one-liner private forwards inlined onto owners/dispatches; `SessionFlagsHost`, `HistoryHosts` partials; Identity + HostAdapters absorbed more host surfaces; IncomingPump stays ports-only. No policy/threshold change. Opus quick review done (orphaned doc comments re-attached); details in [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) § Auto batch after Phase D.

## Phase D — pump, connection latches and health adapter leave WhatsAppService

The host now drains through the injected `IncomingMessagePump` (no private forwards, no fallback pump); `DecryptedMessageWireOwner` maps the wire envelope onto the pump request. Reconnect / pairing / logout latches moved to `ConnectionSessionFlags` (WhatsAppClient, DI singleton). The nested health-monitor adapter is now `ConnectionHealthSocketHost` behind `IConnectionHealthOwnerPort`. No policy, threshold or ordering change; needs an on-device pass (pairing, reconnect, offline replay, suspend/resume, pump stall).
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).
## Core keeps only façade contracts; WhatsAppService dead code out

`PlaceholderResendDispatch`, `HistoryOnDemandDispatch` (+ `HistoryFullRequestResult`) and `OfflineReplayTips` moved from Core State to WhatsAppClient with their host ports. Another 29 connection / persistence / alias / thumbnail ports left `Core/Contracts/WhatsApp` for `WhatsAppClient.Abstractions`; Core now holds only the façades ViewModels consume plus `IConnectionEventSource`, `IConnectionSoftReconnect`, `ILidMappingMemory`, `IGroupNaming`, `IGroupParticipantLookup`, `IDebugSendService`. `WhatsAppService`: always-null owner parameters gone, `IRuntimeDiagnostics` / `InitGateOwner` required, the snapshot's UI-hold count is filled by `RuntimeDiagnosticsService`; dead code removed (static `Instance`, replay-diagnostics suppression + `ReplayDiagnosticNoise`, `AutoReconnectAsync`, 16 unused private members). No behaviour change; pump / reconnect untouched.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## Auto-safe refactor batch — knobs + host ports off Core

Fifty mechanical steps: product tuning interfaces (`ISocketBootstrapTuning`, `IProfilePictureCacheTuning`, `IGroupRosterStoreTuning`, `ILidMappingPersistTuning`, `IChatListUiTuning`, `IChatWindowTuning`) on `SyncProductPolicy` so UWP adapters and list/detail VMs stop taking `SyncWorkloadStrategy`; ~21 host ports moved from `Core/Contracts/WhatsApp` to `WhatsAppClient.Abstractions` (`IBaileysMediaDownload` → `IMediaSocketDownload`); `InitGateOwner` + `IRuntimeDiagnostics` wired into `WhatsAppService`; `HostAdapters` partial.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## Slice B — Core no longer references Unison.Proto

Proto-shaped members left the Core contracts: wire ingress moved to `IMessageWireIngress` / `IHistoryWireIngress` / `IStatusWireIngress` in `Unison.WhatsAppClient.Abstractions` (each extends its Core contract), internal pipeline steps left `IMessageService`, `HistorySyncReceived` raises the domain `HistorySyncNotice`, host ports / `Incoming*Request` / `SentMessageRetryRebuild` moved to WhatsAppClient, and `IPlaceholderResendSocket` takes `MissingMessageCandidate`. `Unison.Core.csproj` has no project reference left.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## Slice A — proto→domain mappers live in WhatsAppClient

`ProtoMessageUnwrap`, `ChatMessageMapper` (incl. `TryMapReaction`) and `ReactionPayloadMapper` moved to `Unison.WhatsAppClient`. Core `IChatMessageMapper` / `IReactionMapper` are domain-only (`MapIndividual`, Apply).
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## P4 done — Core no longer references Baileys

Generated `WAProto.cs` moved unchanged to a new `src/Unison.Proto` project (netstandard2.0, `Google.Protobuf` only). `Unison.Core.csproj` references `Unison.Proto` instead of `Unison.Baileys`; Baileys, UWP and Background reference `Unison.Proto` too (old-style csproj files need it explicitly so the DLL is packaged). Layer table, `AGENTS.md` and layout docs updated.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## P4 steps 1–4 — no Baileys protocol types on Core contracts

Superseded by Slice B — Core has no protocol project reference.

`IGroupService` no longer takes a group IQ node (`MessageFacade` parses with `GroupMetadataReader`). Receipts reach Core as `ReceiptFacts` (moved to `Core.Models`), read in `SocketFacadeWireOwner`. The link-code relay (`ISocketFacadeWireHost.RaiseLinkCodeCompanionReg`, `WhatsAppService.OnLinkCodeCompanionReg`) was removed: `SocketBridge` never raised it and `PairingFlow` owns link-code pairing. `ConnectionSocketSessionRequest.AuthState` is an opaque `object`. The Core → Baileys reference stays: Core still uses the generated `Proto` types.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## P4 inventory — Core still references Baileys (plan only)

Superseded by Slice B — Core has no protocol project reference.

Four Core contracts still name Baileys types: group metadata apply and receipts take
`BinaryNode`, link-code raises `BinaryNode`, connect-open carries `AuthState`. Wiki records
the callers and the per-contract migration (reuse `GroupMetadataSnapshot`, move `ReceiptFacts`
into Core, a three-blob link-code DTO, opaque `object` for `AuthState`). The project
reference stays until that plan is executed.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## WhatsAppService reads product tuning, not the device tier

The host no longer computes pacing from `SyncWorkloadStrategy` / `SyncBudget`. It receives
the single DI `SyncProductPolicy` and both maintenance coordinators. New `ISyncPhaseTuning`
(startup quiet floor and deferred quiet, shortened while the first-sync list is held;
catch-up idle abort); `IHistorySyncTuning` gains finalize quiet / FULL finalize delay;
`IEnrichmentTuning` gains post-sync serialize + quiet wait. Same values per tier / frugal.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## Startup / post-replay product coordinators

`StartupMaintenanceCoordinator` and `PostReplayMaintenanceCoordinator` in Core own the
deferred-startup gate and post-replay abort/quiet/delayed-bulk decisions. WhatsAppClient
dispatch no longer has `DeferredStartupGate` / `PostReplayMaintenanceGates`. Same behaviour;
façade-driving orchestration still on the host until Phase D.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## Product coordinators + agent boundaries (docs)

Wiki now describes Core **coordinators** (not `UseCase`) over façade contracts for
Unison-only rules, and an Opus vs cheaper-model execution table: what is safe to
implement without Opus (tuning/coordinators/TDD) vs what stays Opus / on-device /
explicit ask (incoming pump, reconnect timers, silent FULL behaviour change, Phase E,
P4). See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## Product policy out of the WhatsApp client (Phase P)

Device tier and frugal mode no longer reach `Unison.WhatsAppClient` as
`SyncWorkloadStrategy` / `SyncBudget` / `DeviceCategory`. Core owns the decisions in
`SyncProductPolicy`, exposed through tier-free tuning contracts (`ISyncLoadMode`,
`IHistorySyncTuning`, `IEnrichmentTuning`, `IStartupMaintenanceTuning`); façades and
owners take those or plain values. Deferred startup and post-replay maintenance gates
are neutral (`DeferredStartupGate`). Same values as before per tier / frugal.
See [Netstandard WhatsApp client](Netstandard-WhatsApp-Client).

## WhatsAppService extraction — 30 history/connection host interfaces to owners

Manual resync, SQLite lot progress, FULL watchdogs, catch-up finish and reconnect
fallbacks, the silent / periodic / tracked FULL_HISTORY chain, force-repair and
session-open latches, post-offline freshness, hydration fallback and three
connection seams (auth persist, session gate wait, pairing-restart mark) moved from
`WhatsAppService` into `…Owner` classes in `Unison.WhatsAppClient`. State that only
those paths touched (resync waiter, silent-chain state, reconnect-fallback stamps,
first-sync unlock latch) now lives in the owner. No behaviour change intended.
See [WhatsAppService extraction](WhatsAppService-Extraction).

## ChatDetail docks — x:Load Ensure on open

`AttachMenuBar` / `ReactionEmojiDock` were gated with `x:Load`, but Unison and
Legacy `SetAttachMenuOpen` (and reaction open on all three shells) returned early
when the named field was still null, so the gate never flipped true. Open now
sets the VM flag + `Bindings.Update` / `FindName` first; unload waits until the
close slide completes.

## Read receipts on chat open + Iconito Mode

Opening a chat already cleared the local unread badge via
`ChatFacade.MarkReadAsync`, but receipts often never left because Prepare ran
before the timeline seeded `ChatState` (`receipts=no-tail`). The network half
(read receipts + app-state mark-read) now retries once after
`CompleteActiveChatLoad` when that pending case applied. Advanced settings add
**Iconito Mode** (off by default): same local clear, no receipts / no
app-state mark — stealth companion.

## Views — 512 MB paint / x:Load pass

Deferred heavy XAML on Lumia-class devices: `ChatDetailView` hosts use
`x:Load` until first open or WideBoth (`IsChatDetailMaterialized` +
`DeferredXaml.Ensure`); inner overlays (image/video viewers, sticker box,
attach/reaction docks, info pane) gate on `ChatDetailViewModel` flags;
`NewConversationOverlay` / `CreateFlowPart`, community hub, status contact
picker, and New Status picker follow the same pattern. `SurfacePaintPolicy`
(per `DeviceCategory`) drives `SurfacePaintSchedule` / `ChatOpenPaintSchedule`
and Legacy pivot yields. Deep-link open uses `ChatListDeepLinkWait` instead of
a Delay poll. Archive/mute list commands and share apply go through the VM /
`ShellViewModel.ApplyShareToChatDetailAsync`.

## Status list — text avatars (color + Viewbox)

Text Status rows use a colored circle with the body scaled via `Viewbox`
(`StatusTextListAvatarControl`). `StatusListAvatarControl` hosts a
`StatusListAvatarKindTemplateSelector` (photo → `ChatAvatarControl`, text →
the color face). `StatusAuthorItem` / `OwnStatusItem` carry
`LatestKind`/`Kind`, ARGB, and preview body from `StatusFacade`.

## Own Status PN/LID — My status list after local publish

Local publish and live own echoes now stamp `AuthorLid`/`AuthorPn`.
`GetOwnStatusesAsync` collects all `IsFromMe` / self-linked rows (not a single
author key), and Legacy `SelfStatus` merges PN+LID author groups so the new
item appears in “My status” immediately after publish.

## Legacy New Status dock on Shell + pivot loaders

Legacy New Status picker (scrim + tiles) is hosted on `ShellView` root
(`NewStatusPickerOverlay`, ColumnSpan 2) and opens from Status list events —
no longer clipped inside the Status pivot. First materialize of any Legacy
pivot tab shows the global `SectionLoadingOverlay` (with a paint delay) so the
ring is visible during the pivot switch.

## Own text Status — local persist after publish

Companions do not get a status@broadcast echo of their own posts. After a
successful `PublishTextStatusAsync`, `StatusFacade` upserts the item into
`IHistoryStatusStore` (`SyncType=local-publish`) so store `Changed` raises
`StatusUpdated` and the Status list reloads. Refused publishes still roll back
via `DeleteOwnItemAsync` without keeping a local row.

## Legacy Status fullscreen + pivot loaders + Unison Light accents

Legacy `ShellStatusDetail` is a shell `ColumnSpan=2` overlay (empty Status pane stays in
`DetailHost`). Pivot first-load spinner is global only for Chats; other tabs use in-section
rings. Unison Light no longer forces ChatDetailInfo white `ToggleSwitch*` /
`AccentTextFill*` globally (scoped on `ChatDetailInfoControl`); `ModernProgressRing`
uses `SystemControlHighlightAccentBrush`.

## Status text viewer + group create permissions + profile edit overlays

Status viewer selects Text vs media via `StatusKindTemplateSelector`; text posts
keep ExtendedTextMessage ARGB/font on `HistoryStatus` and show a center eye/views
chip (0 until counts are wired into the viewer). Create-group permissions overlay
uses SettingBox toggles; non-default flags run post-create through
`UpdateGroupSettingsUseCase` (invite-link toggle is UI-only). Own-profile Name/About
open a local edit overlay (FAB / Legacy CommandBar) with emoji — save does not hit
the websocket yet.

## Mobile — journal keepalive StartAsync early fails

`LocationKeepAliveService.StartAsync` now writes `keepalive|*` on every
failure path that returns false (not only ExtendedExecution deny/revoke):
`start-rejected` (shutting down), `geolocator-setup-failed`,
`location-access-request-failed`, `location-access-denied` (`access=…;coarse=False`),
plus existing `denied` / `request-failed` / `allowed`. No behavior change —
Settings still reverts the Background mode toggle when Start fails.

**Next Lumia export check:** enable “Modo em segundo plano”, export diagnostics
within ~1 min, search `keepalive|`. Expect `location-access-denied` or
`denied` / `request-failed` on fail; `keepalive|allowed` on success. Absence
of any `keepalive|` still means the toggle path did not run in that window.

## Unsupported (512 MB) — mild pacing retune

`UnsupportedSyncWorkload` quiet floors match Low (4s/7s) with the longer
catch-up abort (50s/3); avatar/roster/name delays and enrich quiet step toward
Low without raising batch sizes, caches, or `MaxFullHistoryCatchUpRounds`.
Always-frugal for `DeviceCategory.Unsupported` stays. Dump `01c59887` (~79/185).

## Offline tip — PreferFrugal gate only during replay drain

Defer + post-flush quiet apply only while `SyncWorkGate.IsReplayDrainActive`.
After settle, late Append paints progressively; backstop keeps its first
deadline under flood; send echo (`Append` + from-me) uses the live tip path.
Health shows `UI hold timeouts / offline-tip busy`. Wiki: [UI work scheduling](Ui-Work-Scheduling).

## Logout — QR without cold-loading SignalKeys

`ClearSession` called `FileKeyStore.InitializeAsync` before wipe, scanning ~1k
sessions + sender-keys (~1 min) only to delete them. Wipe now deletes the folder
and rebuilds an empty tree (`key-store-cleared`); pairing starts immediately.
Package **2.4.53**.

## Shell — preserve Frame back stack for secondary sections

Status/Channels/Archived/Calls/Favorites use `NavigateInShell` (not AndClear) so
Chats → Archived → Settings → back returns to Archived. Header back calls
`TryHandleShellBack` (stack first, Chats only when empty). Package **2.4.52**.

## Shell — header back on Calls and Favorites

Unison/WhatsApp Calls and Favorites get the same header back arrow to Chats
(system back was already wired). Package **2.4.51**.

## Shell — back on Status/Channels/Archived + scoped badges + lean Attach

Unison/WhatsApp (not Legacy): Status, Channels and Archived show a header back
arrow (and system back) that returns to Chats — `NavigateInShellAndClear` left
no Frame stack. Chat-list badges count unread in the current scope only.
`ChatPinStoreKeys` peeks canonical JIDs (no promote) so Archived Attach no longer
stalls ~14s under alias-follow-up. Out-of-scope `PropertyChanged` is ignored on
Channels/Archived VMs. Package **2.4.50**.

## Chat list — incremental group listing without UI monopoly

Journal `089b69a2`: `GroupMetadataApply.ApplyListingAsync` held `sync:` ~40s while
hub Adds triggered refresh cascades and alias-follow-up (`more=True`) stacked on
Low. Listing now caches subjects / ensures hubs / paints flags in Low chunks with
yields; catalogue Adds run under `BeginBulkCatalogueMutation` so the list rebuilds
once; alias follow-up defers during bulk and spaces frugal remainder to 5s.
Package **2.4.48**.

## Sync UI — open stuck on Updating… without offline release

`status=open` could never reach `synced` when `ib,,offline` never arrived and the
20s buffer safety timed out before TLS finished (claim discarded, no retry). Safety
now defers the claim until connected; a 30s per-open host watchdog forces
`offline-replay-release` if still missing; first-release latch resets on each open.
Journal: `offline-buffer-safety`, `offline-synced-watchdog`. Package **2.4.47**.

## Communities — persist hub titles + post-sync reconcile

Cold open showed `Comunidade` because synthetic hubs never entered the catalogue
(`GroupSubjects` is RAM-only). Listing/metadata now materialize community parents
into `Chats` so `Name` reaches SQLite like groups. PreferFrugal enrichment adds
`post-message-enrich-titles` after group listing. `Group Owner` is no longer a
meaningful group label so unresolved metadata can replace it. Package **2.4.46**.

## Groups — cache listing subjects even when window hidden

Journal `82908f3f`: `background-groups` aborted after the participating-groups
IQ when CoreWindow was hidden, so `ApplyListing` never ran and community hubs
stayed on `Comunidade`. Subjects now cache whenever the IQ answers; unresolved
metadata still defers. Resume / already-applied passes restamp hubs via
`NotifyCommunitySubjectsUpdated`. Package **2.4.45**.

## Sync UI — PreferFrugal tip paint only on settle

Offline open freeze: progressive tip flush painted the list every ~1s while the
pump still drained. PreferFrugal now keeps tips in the book only (no progressive
timer) and paints once on settle after persist (`offline-complete`). Name batches
wait tip-busy and prefer Low; frugal Visible reorder drains on Low; live badge
`RefreshUnreadState` moves off the Urgent strip path into the toast Task.Run.
Package **2.4.43**.

## Incoming pump — leave route:control without UI hop

Journal `82908f3f`: ordinary envelopes sat at `route:control` because
`TryApplyIncomingEnvelopeControlAsync` always awaited `BoundMutationGate` via
reaction classify, while Urgent tip paint held the dispatcher for 20–50s —
`health-stall` → requeue with `applied` frozen. Chat-control classify now
detects reactions after proto unwrap; non-controls return immediately.
`ApplyIncomingReactionAsync` maps off-thread and hops only to apply. Package
**2.4.42**.

## Tip-first — pause post-replay heal + Low name refresh

Journal `82908f3f`: `ChatNameRefresh` on Normal (~44s for 3 names) starved
`post-replay` Low slices (`ui-slice-slow` 18–86s, `swapped=0`) until the stream
died (`428`). PreferFrugal name slices now run on Low, yield while offline tip
flush is busy, and raise `Applied` outside the UI hop. Full post-replay wait
for tip idle; tip-reconcile pause includes `IsOfflineReplayTipBusy`. Package
**2.4.41**.

## Offline softOrder — do not nest Visible repair in ApplyOffline hop

PreferFrugal `ApplyOfflineReplayChatSummariesAsync` raised
`VisibleOrderInvalidated` inside the same Normal UI hop as the badge/journal
write. `AttachedUiDispatcher` runs inline on `HasThreadAccess`, so
`RequestVisibleOrderRepair` (and ListView Moves) were billed as
`sync:ChatFacade.ApplyOfflineReplayChatSummariesAsync` for 20–30s per tip
(journal `82908f3f`). Soft-order notify now runs after that hop; the list VM
`Task.Yield`s before repair; in-place reorder holds `IsRefreshing` across
`ApplyLocalChatFields` so pin PropertyChanged cannot re-enter. Package
**2.4.40**.

## Groups — persist subject on chat.Name when it changes

`ApplyRemoteGroupSubjects` / resolved-name batches and `ChatNameRefresh.Applied`
now `_catalog.Schedule()` only when a row title actually moved. Subjects stay
memory-only (`GroupSubjects`); durable titles ride on catalogue `Name` via
`GroupSubjectRowWrite.TryWrite` (!= current + blacklist).

## Mobile — chat-list cold build mid-enrichment freeze

Attach no longer calls `RefreshVisibleChats` synchronously on the UI
thread. On frugal devices, mid-names/avatars/groups attach only marks the
list dirty and defers until enrichment ends; an empty deferred list then
full-refreshes (reorder alone is a no-op). List projection uses
`PeekCanonicalJid` and a one-shot catalog map so community resolve stays
O(1) without LidMapping promote / `Alias.Changed` storms. Journal
`fb466dc2`: `buildMs≈411s`, `ui-stall active=none` while groups 5/12
starved.

## Favourites — app-state regular_low resilience

Undecryptable syncd snapshot/patch records are skipped with a warning
instead of aborting the whole `regular_low` collection. Snapshot MAC softens
when records were skipped. Before refusing a favourite write on a fabricated
v0, `SendAppPatchUseCase` forces one snapshot resync. Favourite JID collect
stays off the UI thread / store-only.

## Status — save current media

Status viewer top-right download saves the current photo/video via the file
picker (`StatusDetailViewModel.DownloadCurrentAsync`). Localized tooltip /
automation name on all locales.

## Message bubbles — Unigram MaxWidth wrap

Sent/received bubble roots and body panels cap at 432 (`MessageMaxWidth`).
Text uses `WrapWholeWords`. Fixes single-line overflow when Auto columns
measured the RichTextBlock with infinite width. Debug tap probe optional.

## Legacy shell — search header + Calls empty glyph

Legacy search title matches Settings (FontSize 22, tighter margins). Calls
empty pane uses the larger EB18 new-call glyph.

## Incoming toasts quiet during history waves

Live/offline envelopes no longer toast while initial sync, history catch-up /
silent FULL lots, or offline buffers are in flight. Messages older than five
minutes are also quiet (history bleed labeled as live). Unread still updates.

## New conversation overlay

The chat-list New Chat action opens a full-bleed overlay (not a Frame
page): back title, search, tiles for New group / contact / community /
phone number (existing dialog), a message-yourself row with your photo,
then A–Z contacts like the share picker. Dedicated
`NewConversationViewModel` + `NewConversationView`.

## Reaction action flyout — WP/W10M chrome

Action rows under the quick bar use solid `#232323`, 1px border, 2px radius,
44px rows, and a hairline before pin items (not the translucent input-bar card).
Quick bar background matches the same solid chrome.

## Reaction + opens bottom emoji dock

The full emoji picker from reaction `+` is no longer a Flyout. It slides up
from the bottom like the attachment dock (scrim + composer swap on Unison /
Legacy; same slide on WhatsApp). Quick-bar 12 stay in the bubble Flyout.

## Reaction chrome — one Flyout (Unison / WhatsApp)

Unison and WhatsApp no longer open MenuFlyout on top of the reaction Flyout
(UWP dismisses the first). Copy/Reply/Forward/Pin live in the same surface
under the quick bar. Legacy keeps its CommandBar dock + reaction-only Flyout.
Quick bar: 12 glyphs scroll, `+` fixed outside; MaxWidth capped to the window.

## Group system tip strip — no author chip

Join / leave / rename list tips already include the actor in the body
(`X removed Y`). The author projection no longer re-applies `X: ` on
`ChatPreviewKind.GroupJoin`, and cold-start clears leftover chips.

## Media thumbs — Baileys retry + history placeholders + scrim

On-demand image download goes through `DownloadMediaUseCase` when the socket
media module is up (CDN, then one phone media-retry for DM/group; channels skip
retry). Low/Unsupported sync now materializes `jpegThumbnail` to disk so group
and 1:1 placeholders survive. Download grids add a theme scrim over the thumb
(light: white; dark: dark) so the download icon stays readable.

## Reaction toggle — tap own emoji to remove

Quick bar / full picker: tapping the from-me emoji already on the bubble
removes it immediately (optimistic), calls `TryReactAsync` with empty text,
and restores the chip if the command fails. The matching glyph is marked in
the quick strip. One from-me reaction per bubble: picking another emoji
replaces the previous; failed send restores the old one.

## Toast filter — choice dialog like Start tile

Settings → Filter notifications opens a ContentDialog (All / Groups /
Contacts / Favorites), same single-select model as the Start tile picker
and lock-screen scope. Checkboxes removed; stored allow-list still uses
`groups;direct;favorites`.

## Notification filter — lock screen + toasts

Settings → Notifications: ComboBox for Live Tile / lock-screen audience
(All / Groups / Contacts / Favorites). Toast allow-list uses the same
scopes via dialog (see above). Contacts = 1:1 (`direct`); channels only
via Favorites or All. Badge follows the toast filter.

## Channel avatars via newsletterMetadata

`@newsletter` rows no longer use `w:profile:picture`. Avatar batch calls WMex
`newsletterMetadata` (`FetchNewsletterMetadataUseCase`), resolves
`picture`/`preview` `direct_path` on `pps.whatsapp.net`, applies name + picture
hint through `ChannelIdentityApply`, then caches like other avatars.

## Silent FULL — empty-lot cap + residual banner

Silent chain stops soliciting after 4 consecutive quiet lots with zero applied
messages (`empty-cap`). A productive lot resets the streak. Catch-up banner still
rises when silent history applies after the chain is disarmed (progress + quiet).

## Reaction quick bar + reusable emoji picker

Bubble hold/right-tap opens a horizontal strip of 12 common reactions plus a
fixed `+` above the existing context menu. `+` opens `EmojiPickerPanel` (no
pivot) for a full pick. Glyph click applies optimistically; `TryReactAsync` is
a 3s fake that always returns false so the chip rolls back (wire send later).
Composer sticker box emoji tab hosts the same panel with `InsertEmojiCommand`.
Unigram GIF search is TDLib-bot only — not portable to WhatsApp; GIF tab stays
placeholder.

## Emoji jump icons — UnisonIcons refresh

Category jump tiles for Recents / Nature / Food / Activities / Symbols use new
PNG-traced glyphs in `UnisonIcons.ttf` (EA05–EA09). Recents switched from Segoe
clock to Unison `EA09`.

## Chat list — green @ for unread citations

`ChatItem.HasCitation` lights when an unread message @mentions this account or
`@all` (live + offline replay), or when history sync reports
`Conversation.UnreadMentionCount`. Cleared with unread on mark-read. The list
shows a green `@` beside the unread badge.

## Group system lines — leave, remove, rename, added-by

`w:gp2` remove and `groups.update` subject now insert the same GroupJoin-chrome
timeline lines as joins. Distinct `author` → “{0} added {1}” / “{0} removed {1}”;
same or blank actor → “joined” / “left”. Rename captures the previous catalog
subject before applying the new one. Upsert still updates names only (no fake
rename line).

## Silent FULL history chain + open-chat ON_DEMAND + reply sling

After init, sequential `FULL_HISTORY_SYNC_ON_DEMAND` probes wait for each lot’s
socket+SQLite quiet before the next (Unsupported 5 min / Low 3 / High 2). Banner
only when a silent lot applied data; empty lots journal `history|silent-sync` only.
Opening a chat requests one per-session `HISTORY_SYNC_ON_DEMAND` page off the UI
thread after the thin timeline paints. Reply swipe shows a circular reply icon
beside the bubble while dragging; reply dock Photo/Video/Gif use
`ReplyDockPreviewText` (caption or localized label).

## Chat list strip — WhatsApp emoji font

`ChatListPreviewStrip` painted preview/author with plain `TextBlock.Text` on
`MainFont`, so emoji fell to Segoe. It now builds the same mixed runs as bubbles
(`EmojiRichRuns.SetTextBlock`) for preview text, author, and author detail.

## Composer — emoji picker font + no keyboard on Mobile

Tapping an emoji from the tray called `FocusProgrammatic` on the RichEditBox, which
opened the soft keyboard on Mobile; the tray now only places the caret.

The composer never showed the WhatsApp face: `ITextCharacterFormat.Name` resolves
installed fonts only, so stamping "WhatsApp Color Emoji" per range fell back to the
system Segoe UI Emoji. Following Unigram, the packaged `WhatsAppColorEmoji.ttf` family
is renamed to "Segoe UI Emoji" (`EmojiFont` now `...#Segoe UI Emoji`), and the composer
sets `FontFamily` = `ComposerEmojiFont` (emoji face first, MainFont after; the face maps
no ASCII). The per-range stamping and deferred pass are gone.

## Offline replay — wider tip window after the first flush

A long offline replay trickles messages in one by one, so the 180 ms tip throttle
flushed one chat per pass. Each pass paid a list Move, a preview reconcile and the
badge on the UI thread (300 ms–1.3 s on Mobile Low, stalls of 3 s while a chat
was open). `OfflineReplayTips` keeps 180 ms for the first progressive flush, then
uses 1 s until a settle flush (`offline-complete`, journal recovery) ends the replay.

## Sticker box — open fast, ring, then virtualized emoji

Each emoji section was an `ItemsControl` + `WrapGrid` inside a ListView item, so
the first section realized every glyph at once and froze the UI on Mobile. The
emoji list is now a grouped `GridView` (`CollectionViewSource`, `ItemsPath=Glyphs`)
on `ItemsWrapGrid`, which realizes only on-screen glyphs. The tray paints with the
ProgressRing first (150 ms, every device) and sections stream 40 ms apart.

## Composer — typing lag on the RichEditBox

`ChatComposerInput` re-stamped emoji fonts over the whole document on every
keystroke and again on the dispatcher. RichEdit raises `TextChanged` for
format-only edits, so the deferred pass echoed into another pass, and each
segment `SetRange` fired `SelectionChanged` (mention scan). Format-only echoes
are now ignored, the deferred pass runs under `_syncing`, and plain text without
emoji is not re-formatted.

## Chat list — release when no history ever arrives

A fresh pairing holds the list for the first history sync. When the phone sends
no chunk, nothing completed that sync: the list kept its loading ring while
enrichment waited on the list paint. Catch-up finish now completes the first
sync when the list is still awaiting it (`ReleaseListThenEnrichment`), so live
chats paint and names/avatars run.

## Runtime Health — socket history and decrypt lines

`SocketBridge` copies socket `[History]` lines (notification seen, skipped, not from
us, download failed) to the journal as `history|socket-chunk`, and
`[Decrypt] Failed` as `messages|decrypt-failed`. A pairing with no initial sync now
shows whether the phone never sent the notification or the client dropped it.

## Desktop — stop FULL_HISTORY idle-continue ghost loop

Catch-up treated live tip advances (`signals=0`) as lot progress, so Desktop High
kept `idle-continue` for dozens of rounds after WA `ack-accepted` with no history
payload. Lot progress is chunk signals only; empty-ack quiet lots finish on every
tier (was frugal/Mobile only). Empty-ack finish also skips High's
`hydration-then-full` repair cascade (was reopening the same banner immediately).

## Desktop tray — close-to-tray (X hides window)

`confirmAppClose` was cancelling close with no hide, so X did nothing. Stub now receives
`WindowId` (CoreWindow hwnd) and hides/restores the `ApplicationFrameWindow` via Win32; tray
Open brings the window back. Process stays for the socket.

## Desktop package — fix WinRT 0x80073B0C (PRI without default)

Launch threw `ResourceMap … não tem um recurso padrão ou nêutro`: `Assets/LegacyLogo` was packed
as `*.png`, so names like `Square150x150Logo.scale-100_altform-…` created a NamedResource with no
default. Only plain-named LegacyLogo files are Content now; theme icon is
`WhatsAppLegacyIcon.png`. Desktop manifest uses `Assets\…` (no second `Images\` PRI map).

## Desktop tray — Unigram-shaped bridge

Aligned with Unigram Preview (`Telegram.Stub` / `BridgeApplicationContext`):

- `FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync("SystemTrayGroup")` with
  matching `desktop:ParameterGroup` (`/SystemTray`) plus `LoopbackExemptGroup`
- AppService `org.unison.bridge`; handshake `ProcessId` / `OpenText` / `ExitText`; unread via
  `UnreadCount`; Exit via ValueSet `Exit`
- Stub opens the app with `Package.GetAppListEntriesAsync().LaunchAsync()`; reconnects on
  `CloseRequested`
- Desktop package gains `rescap:confirmAppClose` — window close is cancelled so the process (and
  tray) stay alive. Mobile package untouched

## Start with Windows — toggle no longer snaps Off

Enabling the setting raised `StartupLaunchEnabled` while the Windows state was still
`Disabled`, so the TwoWay ToggleSwitch snapped Off and then On again. `RequestEnableAsync` also
ran off the UI thread (`ConfigureAwait(false)`), so the system consent dialog could fail. The
ViewModel now keeps the optimistic state while waiting, and the service stays on the UI context.

## Desktop package + tray icon (spike)

- New `src/Unison.Desktop.Tray` (net48 WinForms `NotifyIcon`, AppService client only, no Unison
  references) and `src/Unison.Desktop.Package` (wapproj, x64 / ARM64, `Windows.Desktop` 16299+,
  same Identity, `runFullTrust`, `windows.fullTrustProcess`, in-process app service `Unison.Tray`)
- `IDesktopTrayHost` / `DesktopTrayHost`: launched after launch / startup task; unread from
  `NotificationService.UpdateBadge`; tray "Sair" → `Application.Exit()`. Store/Mobile package: the
  launch is skipped (no declaration)
- `Unison.Uwp.csproj` gains `ARM64` configurations and the `WindowsDesktop` extension SDK
  reference (guarded at runtime). Mobile `arm` bundle unchanged
- Open questions (keep-alive while minimized, close-to-tray, Store) in [Desktop tray](Desktop-Tray)

## Desktop — Start with Windows

- Package declares `uap5:StartupTask` (`TaskId="UnisonStartup"`, off by default, `Executable="Unison.Uwp.exe"`
  — `$targetnametoken$` is not expanded inside extensions). Builds before 1709 ignore it
- `IStartupLaunchService` (Core) / `StartupLaunchService` (UWP): `StartupTask.GetAsync` +
  `RequestEnableAsync` / `Disable`; supported only on `Windows.Desktop` with the type present, so
  Mobile never shows the row
- Settings (Unison, WhatsApp dialog, WhatsAppLegacy): "Iniciar com o Windows" next to background
  mode. The toggle mirrors the Windows state, re-read on every `Initialize`; `DisabledByUser`
  (Task Manager) and policy states lock it with a hint (`StartupLaunchPresentation`)
- `ActivationKind.StartupTask` boots like a tile launch; breadcrumb `lifecycle|startup-task`,
  `startup-task|set`
- The store bundle is still `arm` only: on x64 PCs the option appears in x64 deploys until a
  desktop package exists

## Group roster — no more blinking, warm for @

Every roster flush raised `GroupMembers` + `HasGroupMembers` + `MentionLookup`, and each one ran
`RebuildParticipantLookup` + `RecomputeMessageRuns`; on Desktop it also restarted the header
presence watch, replaying the subtitle animation. Flushes arrive in bursts (messages, quotes,
viewport, `w:gp2`), so the open group blinked without pause.

- `StartPresenceWatch` is idempotent per chat (`PresenceWatchGate`); only open / chat switch
  restarts it
- All `ChatDetailView` shells react only to `GroupMembers` / `MentionLookup` through
  `RosterUiRefreshCoalescer`: one Low-priority refresh per 300 ms quiet window, deferred while
  `IsTimelineBusy`, dropped on chat switch. Breadcrumb `roster|ui-refresh` (masked chat,
  coalesced count, ms)
- Composer focus warms the roster from the store (`OnComposerFocused` →
  `EnsureGroupRosterLoadedFromStoreAsync`, once per group per session, no network) so the first
  @ has names; the full fetch still waits for the @. Breadcrumb `roster|warm-store`
- Mention bubbles stopped re-rendering on every flush: `ChatItem` keeps the same `MentionLookup`
  instance while names are unchanged (`MentionLookupBuilder.SameEntries`; avatar / role flushes
  no longer raise it), and `CommentRichService` skips `Blocks.Clear` when the resolved text and
  link brush match what the block already shows. `GroupParticipantLookup.EnsureFresh` also keys
  on the `GroupMembers` list reference so a same-names flush still refreshes member instances

## Emoji tray flags + attach tray light + composer emoji font

- Flags category is back on every device (streamed last; ProgressRing kept, accent foreground)
- Attach menu bar paints `ChatDetailInputBarBackgroundBrush` so the dark scrim no longer shows
  through the tray on Light; Unison Light input bar matches WhatsApp `#F0F2F5` (top rule cleared)
- Composer RichEdit: document-native ranges + deferred re-apply of WhatsApp Color Emoji; bubbles
  already use `EmojiRichRuns` (TextBlock). RichEdit may still fall back to Segoe for some
  typed color-emoji codepoints — that is a platform path, not the tray font

## Chat open — navigate + ProgressBar before roster/avatar enrich

List→detail on Mobile was still paying `SyncActiveChat` roster rebuild, group strip, avatar
revalidate and subject IQ on the Prepare turn — before `SelectChat` / NarrowDetail painted.
Open bind is now split: `BindActiveChatForOpen` (chrome/composer flags only) in Prepare;
`EnrichActiveChatAfterPaint` (lookup rebuild, strip, avatar, `w:g2` subject) runs in Complete
after the surface-paint yield. `BeginLoadingMessages` only arms the ProgressBar; subject IQ
moved into enrich. Same-chat rebind still uses full `SyncActiveChat`.

## Group roster on demand — one rule for every device

The roster is filled by the people the app actually sees, the same way on Desktop and Mobile.
`GroupRosterIndex` (Core) keeps one entry per participant under every address (JID, LID, phone),
with tombstones for leaves and a timestamp per role so an older sighting never undoes a newer one.
Sources: incoming group messages and quoted authors (`MessageFacade`), every `w:gp2`
add / remove / promote / demote / modify (`SocketBridge.GroupRosterEventReceived` →
`IGroupService.ApplyRosterEvent`), metadata replies (`MergeAll`; a reply shorter than the member
count — the 512 cap — stays `Partial`), the store, and the visible timeline
(`EnsureMembersAsync`).

`GroupRosterDemand` puts index changes on `ChatItem.GroupMembers` in one debounced flush per group
(~250 ms, waits for the timeline-open gate, batches of 16 at low dispatcher priority), persists only
what changed (`UpsertMembersAsync` / `RemoveMembersAsync`, `PersonGroup` mirror) and raises
`GroupRosterChanged(groupJid, changedJids)`. Field updates stay in place; adds and removes hand
the row a new list reference holding the same member instances, because the Members pivot binds
the list itself. The @ menu and the Members pivot call `EnsureFullRosterAsync(reason)`: known
members first, then the store, then one metadata request per group (single-flight, reused for 2
minutes). `ChatItem.RosterCompleteness` (None / Partial / Full) replaces `HasFullGroupRoster`
as the source of truth; Full is never persisted.

Removed: `GroupMember.IsMinimal`, `EnsureMinimalMembers`, `GroupRosterRestore`,
`ApplyRestored` / `HydrateFromStore`, `ChatAuthorProjection` `onDemand` and its 64-member tip
cap (`ChatItem.FindGroupMember` is an O(1) address index), the 48-member avatar hook cap in
`GroupParticipantLookup` (a member is hooked when a bubble resolves to it), and the Mobile
"never relabel members" name refresh (frugal now relabels only members still showing a number).
The author-strip broad pass (Start / DisplayNamesChanged) visits only rows without a usable name.

Breadcrumbs: `roster|note`, `roster|flush` (n, added, removed, ms, completeness),
`roster|ensure-full` (reason, outcome, ms, count).

## Mobile — minimal group roster for bubble photos; @ loads full from store

Open still skips the 500+ member apply. Visible bubble (and quote) JIDs get
`GroupMember.IsMinimal` stubs so `HydrateVisible` can fetch photos; full restore
merges over stubs (`HasFullGroupRoster`) and keeps avatar/name. First `@`
ensures roster from SQLite (wire only if still empty) and refreshes the mention
menu — not on every chat open.

## Mobile — live strip tip vs reorder; alias dedupe skip

Live incoming list apply writes the tip/unread on the urgent UI hop and
schedules `ChatDisplayOrder.Reposition` on a Normal hop that toast does not
await — so a slow `VisibleChats.Move` no longer holds the announce ~80s.
`ChatListDeduper` skips `BuildPlan` when `JidAliasTable.ChangeGeneration` is
unchanged since the last pass, plans with `PeekCanonicalJid` (no LidMapping
promote storms), and only walks message-cache keys when aliases exist.
Breadcrumbs: `strip-tip` / `strip-reorder` / `chat-list-dedupe|skip-unchanged`.

## Notifications — community subgroup titles use GroupNaming

Live toast chat title for `@g.us` no longer prefers `ContactDisplayNames`
(agenda/push). It uses `ChatItem.GetNameResolved` then
`IGroupNaming.ResolveChatDisplayName` (GroupSubjects first) — same policy as
the community hub list — so linked subgroups stop toasting the wrong/parent
name. Avisos still forced via `PreferChatTitle`.

## ChatDetailInfo — name / phone / groups-in-common white on Unison

Pane body text (group title, contact name, phone, groups-in-common titles)
uses a dedicated `ChatDetailInfoPaneBodyBrush` (always white on the brand-green
info pane). Stops WinUI HyperlinkButton / `SystemControlHyperlinkTextBrush`
accent green and Legacy `ChatDetailInfoValueBrush` green from painting those
fields. Local overrides in `ChatDetailInfoPivotStyles` also pin hyperlink
accent fills to white inside the pane.

## Notifications — community Avisos toast uses localized label

Live toast title for `IsCommunityAnnounce` chats always uses
`Chat_CommunityAnnouncements` (Avisos / Announcements) via
`NotificationDisplayLabel.PreferChatTitle` — never the wire subject.

## Resume — skip Theme.xaml remount; community subject cache; group toast ids

`OnResuming` calls `ApplyFromSettingsIfShellChanged` — remounts shell Theme.xaml
only when `SelectedShell` differs from the last applied shell or a pending
“shell applied” toast is owed (stops Legacy white flash after FileOpenPicker).
`GroupMetadataApply` files wire subjects even when the chat row is missing
(synthetic community hubs). Toast `NotificationDisplayLabel` rejects group id
placeholders so Mobile notifications no longer prefer bare numeric JIDs over
real subjects.

## Notifications — resolve toast title/author past bare JID/@lid

Live toast announce (`FinishLiveStripAnnounceAsync`) runs chat + group-author
labels through `IContactService.ResolveDisplayName` +
`NotificationDisplayLabel` (strips `~`, prefers phone over `@lid`). Incoming
envelope sender/chat names use the same contact stack before the bubble and
strip are built.

## GroupJoin — resolve member names before “joined” line

On `w:gp2` add, `IContactService.ResolveGroupJoinParticipantsAsync` files LID↔PN
from wire `phone_number` and usyncs those few PNs only (not a full roster).
`NotifyGroupJoinsAsync` labels via `ResolveDisplayName` +
`GroupJoinDisplayLabel` (phone over bare `@lid`). A fire-and-forget relabel
rewrites Content/SenderName if a better name arrives after insert. Mobile-safe:
one join event, gated usync.

## Legacy Mobile — accent StatusBar; delete chat always confirms

WhatsApp Legacy Mobile StatusBar uses the shell accent (`#04564A`) in portrait
(no ProgressIndicator brand text — Unison still shows “Unison”). Landscape hides
the bar like Unison. `ChatDeletionPrompt` never deletes when `IDialogService` is
missing; confirmation is mandatory for list / detail / info delete.

## Keyboard — ESC closes media viewer; Ctrl+V pastes attach media

Escape on the image/video overlays runs `CloseCommand` (same as chrome close /
system Back). Ctrl+V on an open chat: when the clipboard has Bitmap or
StorageItems, `ICopyService.ReadPasteAsync` materializes Image / Audio /
Document and `ChatDetailViewModel.PasteClipboardCommand` sends via the existing
`SendPicked*` paths (no file picker; video ignored). Plain-text Ctrl+V stays on
the composer TextBox.

## Message Forward — text/caption send end-to-end

Picker choice now calls `IMessageService.ForwardMessageAsync` (source chat +
message id + target). MVP sends the text body or media caption with
`ContextInfo.isForwarded` / `forwardingScore` via the existing text path
(`OutgoingTextMentions.MarkAsForwarded` → Socket `MessageFactory`). Full media
re-upload (Baileys `generateForwardMessageContent`) still later.
`IForwardMessagePicker.OpenForwardPicker(sourceChatJid, messageId)`;
`ShellViewModel` injects `IMessageService` for the send. After a successful
forward the destination chat opens (same activation path as Share Target).

## Contacts picker — row loading ring before every click command

`ContactsVisualizerControl` (Favourites / Share / Forward): on item click,
paint `RowClickBusyRing` on the compact row (+ scrim) **this** turn, then run
`ItemClickCommand` on the next dispatcher turn. Order is mandatory so Share /
Favourite / Forward never look dead after a tap.

## Mobile — group subject once during timeline load + Unison ring

Open deferred strip still after Yield, but the w:g2 subject/flags IQ now starts
from `BeginLoadingMessages` (once per open, only when the row still looks like a
JID placeholder). New groups that arrived without a subject get a name while
messages load instead of relying on Prepare-time handshake. Unison chat detail
shows a centre `ModernProgressRing` while `IsTimelineBusy` (keeps the 2px header
bar).

## Message Forward — people picker (menu + Legacy bar)

Bubble context menu (`MessageBubbleContextActions`) and the Legacy
`MessageActionsBar` gain **Forward**. The command opens the shell
`ContactsVisualizer` overlay with title `ChatDetail_ForwardMessage`
(Forward / Encaminhar) and holds source chat + message id on
`ShellViewModel`.

## Legacy chat list — mouse context menu + Hold CommandBar dismiss

Right-click on PC did nothing for two reasons: (1) `PointerPressed` with
`Handled=true` killed `RightTapped`; removing that handler left (2) ListView
selecting on right-button `PointerPressed` so `SelectionChanged` opened the chat
before `RightTapped`/`ContextRequested` could `ShowAt`. Fix: arm
`_ignoreNextSelectionFromContext` on right-button `PointerPressed` **without**
marking Handled; mouse still opens the row `MenuFlyout`; touch Hold still opens
the bottom CommandBar (mouse Holding is ignored). Scrim dismisses the bar on
press/tap outside (opening finger-up still swallowed; the 500ms grace no longer
blocks the next click).

`ResolveRowContextMenu null` after that: Legacy Detach cleared
`Grid.ContextFlyout` and stashed the `MenuFlyout` on the template Grid; recycle
could drop that Grid-keyed entry so right-click found nothing. Stash is now on
the stable `ListViewItem`, with deferred Detach after template realize and a
`ChatItemTemplate` rehydrate if the flyout was already lost.

## Contacts picker — click busy ring + SemanticZoom jump scroll

`ContactsVisualizerControl` (Favourites add + Share): centre `ModernProgressRing`
on row click before the command runs so the tap is never silent. SemanticZoom
letter jump no longer calls `ScrollIntoView(AlphabetChatGroup)` mid-transition
(docs require `MakeVisible` on a real list item inside SemanticZoom). Now:
`ViewChangeStarted` maps the tile → first `ChatItem`, then `MakeVisible` /
`ScrollIntoView` after `ViewChangeCompleted` + Loaded. Same jump fix on
`FavoritesView`.

## Contacts — `~` only on the chat-list author strip

The unsaved-contact marker was applied globally on push-name winners
(`DisplayNameResolution` / `chat` context), so 1:1 titles and Favourites
landed under a `~` SemanticZoom bucket. Default resolve is now unmarked;
`WithContactIndicator` is true only for context `strip` (list tip / live
group author). `ChatItem.Name` strips a leading `~` on set;
`AlphabetChatGroups.LetterKey` and `GetNameResolved` also strip for safety.
`ContactsVisualizerControl` (Favourites picker + Share overlay) always uses
A–Z SemanticZoom like Favourites — no category headers.

## Mobile — first group open: defer on-demand cold work

First open of a large group froze ARM; 2nd open was fine (unread already 0,
DirectChatIndex / strip warm). Open path was stacking ClearUnread tile+slice
persist, ChatAuthorProjection BeginSweep, and group-meta apply on the same
turns as Prepare/Hold.

- `ClearUnreadForChatAsync`: badge stays sync; `SecondaryTile` + `PersistRows`
  run on the thread pool (`chat-open|clear-unread` /
  `clear-unread-side-effects` / `persist-rows` / `mark-read`).
- `ChatAuthorProjection` waits `ChatTimelineLoadPriorityGate` before BeginSweep;
  strip PersistRows is off the UI hop. DI passes the gate.
- Group open: `RefreshChat` + send-permissions after `Task.Yield` (not inside
  `SyncActiveChat`); participant maps use `EnsureFresh`.
- Background unresolved groups: `ApplyMetadata` flags-only (`includeRoster:false`).
- Resume: hiding the window no longer forces `_visibleOrderDirty` (resume used
  to rebuild ~24s for mutations=1). `refresh-visible-exit` logs buildMs /
  reconcileMs / totalMs.

## Mobile — ChatListDeduper plans off the UI thread

Every alias follow-up ran the whole dedupe (canonical lookup per row and per
message-cache key, fold, re-key) in one UI hop; ARM froze 6–24s
(`sync:ChatListDeduper.RunAsync`, runs `06f9cb95` / `d1289eeb`, 259 chats).
Now: one snapshot hop → plan on the thread pool → apply only the found
groups/keys in UI batches of 8. A clean list costs a single cheap hop.
Concurrent requests coalesce into one follow-up pass, and rows re-addressed
mid-pass are left for the next one. New journal line
`chat-list-dedupe|pass` (reason, requests, rows, dupGroups, aliasKeys,
merged, normalized, snapshotMs/planMs/applyMs, applyHops) when a pass
changes something or takes ≥300ms.

## Mobile — defer background-groups on resume settle

Returning from keepalive armed `background-groups:begin` on the same turn as
`visible=True`, competing with list refresh / fast-resume (hitch in run
`06f9cb95`). Visibility restore now waits
`SyncWorkloadStrategy.GroupListingResumeSettleMs` (3s / 2.5s / 1.2s by tier)
and only fires if the window stayed visible (`GroupListingVisibilityGate.ShouldFireResumeRetry`).

## Mobile — Windows People publish: heavy collect off the UI thread

`PublishWindowsContactsCoreAsync` stalled ARM ~13s because
`CollectWindowsContactExports` (name/avatar/phone per DM) ran inside
`_ui.RunAsync`. The dispatcher hop now only snapshots `ChatItem` refs;
`WindowsContactExportBuilder.Build` + `PublishAppContactsAsync` run after
`ConfigureAwait(false)`.

## Mobile — ChatAuthorProjection strip is on-demand (per chat / tip)

Mass `ScheduleSweep` on every `DisplayNamesChanged` / Start / open-chat still froze
ARM after the index fix. Mobile now sets `onDemand: true`:

- Start / `Refresh` / broad `DisplayNamesChanged` do **not** walk the catalogue.
- `PersonChanged` → only groups whose tip matches that JID (and aliases).
- `GroupRosterChanged` / `RefreshChat` → only that group.
- Opening a group calls `RefreshChat(jid)`, not full `Refresh`.

Desktop keeps the full pass for Start / display-name bursts.

## Mobile — ChatAuthorProjection strip sweep uses bubble-style indexes

`ui-watchdog` on ARM showed `vm:ChatAuthorProjection.ScheduleSweep` holding the
UI for 18–112s after group-metadata bursts: each group tip re-walked the whole
chat list (and roster) inside one dispatcher hop. The open-chat path already
builds `_directChatNames` / `_rosterByCanonical` once for bubbles.

- `ChatAuthorStripMaps`: one-shot 1:1 name map + roster tip / direct-name helpers
  for the list strip (same contract `GroupParticipantResolver` already accepts).
- `ChatAuthorProjection` builds the 1:1 map once per coalesced pass, prefers
  roster tip / DM name as `nameHint` (skips the contacts hop when possible), and
  chunks 8 groups per hop. `IDispatcher.RunAsync` runs **inline** on the UI
  thread, so the next chunk is queued with `Task.Yield` — without that, 2.2.35
  still logged `ScheduleSweep` for ~38s with nested `ContinueSweep`. In-flight
  passes set `_sweepAgain` instead of stacking.

## Mobile — diagnostics: UI stall watchdog + route steps

The frozen-list logs showed the pump as the victim, not the cause: the list froze
with `decrypted` flat (no message), the retry of a timed-out live message goes
through `ApplyIncomingDuplicateAsync` (awaits a UI hop), and the toast only
fires after the strip ran on the UI — so "a notification unblocks the list" is
the UI freeing up and releasing the toast. Nothing logged what the UI was doing.

- `UiStallWatchdog` (UWP, DI): a worker timer posts a Normal probe every 1s;
  `ui-watchdog|ui-stall` after 2s with the active dispatcher hop, then
  `ui-stall-ongoing` every 10s and `ui-stall-end` with the total. Hops ≥300ms
  log `ui-slow-work`. Hidden windows drop the probe (no false stalls on resume).
- `IDispatcher.RunAsync` / `IUrgentDispatcher.RunUrgentAsync` take
  `[CallerMemberName]` + `[CallerFilePath]` so hops are named
  (`urgent:ChatFacade.RunLiveStripAsync`). .NET Native strips lambda metadata, so
  no reflection. `AttachedUiDispatcher`, `DispatcherService`,
  `UiThreadDispatcherService` track the hop; `active=none` means XAML layout,
  input, or an `await` continuation outside these dispatchers.
- `IncomingRouteTrace`: fresh per handle attempt; `MessageFacade` marks steps
  (`alias-hints`, `timeline`, `duplicate-preview`, `inserted`, …). Timeout and
  health log `stage=route:<step>`. The queue stage is untouched, so a zombie
  route cannot overwrite the retry.

## Extraction 4 — four startup/sync/socket owners leave WhatsAppService

`DeferredStartupMaintenanceOwner`, `PublishInitialSyncProgressOwner`,
`HistoryCatchUpBannerOwner` (begin+end), `ResetFirstSyncListHoldFlagsOwner`, and
`InvalidateCurrentSocketOwner` own their dispatches. Quiet/memory/name/façade
ports, first-sync flags/channel, banner latch/journal, and socket
stop/clear/dispose stay as ctor ports on the client.

## Extraction 4 — ReleaseMemoryOwner leaves WhatsAppService

`IReleaseMemoryHost` left the client. `ReleaseMemoryOwner` (WhatsAppClient) owns
the dispatch; message-store clear / UI hop / inactive-cache remove stay as ctor
ports. `ReleaseMemoryAsync` forwards to the owner.

## Mobile — incoming pump: ignore stale drain timeouts

After `Reset` (health-stall / timeout), the old drain's 12s `Delay` could still
fire and `Reset` again with `_current==null` → `message-timeout-retry` /
`qLive=0` and no `incoming-pump-start` (pump stuck until the next enqueue;
toast arrived ~85s later from the orphan handle). Timeout now no-ops when the
drain generation is retired (`stale-drain:…`); null current never retries.

## Mobile — live route: strip+toast detached from pump

`ApplyIncomingInsertedAsync` no longer awaits `ApplyLiveIncomingChatListAsync`
on `stage=route`. A busy UI dispatcher (scroll/reshuffle) used to hold the pump
past 12s (`health-stall` → `message-timeout-skip`) and freeze list scroll until
the next notification. Strip still runs urgent; toast follows when it finishes
(`live-strip-slow` / `live-strip-ui-slow` when ≥1s).

## Extraction 4 — LoadPersistedUiStateOwner leaves WhatsAppService

`ILoadPersistedUiStateHost` left the client. `LoadPersistedUiStateOwner`
(WhatsAppClient) owns the dispatch; init / catalogue load / avatar hydrate /
preview reconcile stay as ctor ports. `LoadPersistedUiStateAsync` forwards to
the owner.

## Mobile — live list Move: community gate + alias tip probe

`MoveToMatchSource` no longer aborts when *any* community exists in the
catalogue (that forced every tip into full refresh / `order-clean`). Only the
moved row's community shape falls back. PN/LID: order by the fresher catalogue
tip while moving the on-screen instance. Failed incremental still sets
`_visibleOrderDirty` and logs `incremental-move-miss`.

## Mobile — live list Move: Visible NextIndexOf (fix tip not rising)

Mirroring raw `Chats` index broke when Visible was deduped/sorted differently
(or PN/LID instance ≠ visible row): Move no-oped and fallback refresh skipped
(`order-clean`). `MoveToMatchSource` now finds the on-screen row (ref/canonical)
and uses `ChatListRowOrder.TargetIndex` over VisibleChats only. Failed
incremental apply sets `_visibleOrderDirty` before ScheduleRefresh.

## Mobile — live inbound: toast off pump + urgent strip hop

`NotifyLiveIncoming` snapshots mute/avatar/unread into `IncomingLiveAnnouncePayload`
and runs toast / Live Tile / Start-tile on `Task.Run`, so WinRT notify no longer
holds incoming-pump `stage=route`. Live list strip apply uses
`IUrgentDispatcher` (`AttachedUiDispatcher.RunUrgentAsync` = High) so Normal
list reshuffles cannot starve the 12s route timeout.

## Extraction 4 — remaining socket wire owners leave WhatsAppService

`ISocketFacadeWireHost` / `IInboundWireNodeHost` / `IDecryptedMessageWireHost` /
`IHistorySyncWireHost` / `IOfflineReplayReleaseHost` left `WhatsAppService`.
`SocketFacadeWireOwner`, `InboundWireNodeOwner`, `DecryptedMessageWireOwner`,
`HistorySyncWireOwner`, and `OfflineReplayReleaseOwner` own the dispatches;
façade notify / pump enqueue / history apply / flush stay as ctor ports.
`SocketEventHandlerWiring` calls the owners, not the client as host.

## Mobile — chat-list avatars: batch + open, not scroll

Mobile no longer calls `RequestAvatarRefresh` from `OnRowRealized` (ListView
realize storms). First pictures still come from the post-history avatar batch +
disk hydrate. Opening a chat on Mobile force-revalidates; `ChatAvatarFetch`
skips the CDN download when picture id (else remote URL) matches what was
cached (`AvatarPictureId` / `AvatarRemoteUrl`). Desktop keeps row-realize refresh.

## Extraction 4 — SessionInitialized / SocketError / ConnectionUpdate wire owners

`ISessionInitializedHost` / `ISocketErrorHost` / `IConnectionUpdateHost` left
`WhatsAppService`. `SessionInitializedOwner`, `SocketErrorOwner`, and
`ConnectionUpdateOwner` (WhatsAppClient) own the dispatches; pairing flags /
persist / reconnect / diagnostics stay as ctor ports. `SocketEventHandlerWiring`
calls the owners, not the client as host.
## Extraction 4 — ClearSession + Qr/Auth wire owners

`IClearSessionHost` / `IRaiseSessionClearedHost` left `WhatsAppService`.
`ClearSessionOwner` + `RaiseSessionClearedOwner` (WhatsAppClient) own the wipe /
UI-cleared sequence; store / socket / toast I/O stay as ctor ports.
`IQrCodeWireHost` / `IAuthStateWireHost` left too — `QrCodeWireOwner` /
`AuthStateWireOwner`; `SocketEventHandlerWiring` calls the owners, not the
client as host.
## Extraction 4 — NotifyServerLogoutOwner

`INotifyServerLogoutHost` left `WhatsAppService`. New `NotifyServerLogoutOwner`
(WhatsAppClient) runs the dispatch; socket logout / reconnect flags stay as
ctor ports.
## Mobile — group listing cancels IQ waiters on hide

`GroupListingCancellation` CTS cancels in-flight participating-groups /
unresolved-metadata waits. `IGroupWireActions` + `ConnectionHandler.Query*`
take `CancellationToken` and drop the IQ waiter (stanza may still arrive,
ignored). Replaces the abort flag that only stopped *after* the IQ returned.
## Mobile — large-group open: no UI steal before timeline gate + no false list rebuild

`RefreshGroupSendPermissions` queued a Chats walk on the dispatcher before
`WaitWhileHeld`, racing `LoadMessages` (journal gap ~95s on FullStack 568).
Subject cache now runs inside `ApplyMetadataAsync` after the gate, via
`ChatRowIndex`. Timeline Hold no longer marks `visibleOrderDirty` by itself, so
Release after settle does not force `refresh-visible` on every back-to-list.
`chat-open` gains `load-begin` / `load-live` / `load-sql` / `load-seed` timings.
## Extraction 4 — BackgroundDisplayNamesPersistence owns broker name snapshot

`IPersistBackgroundDisplayNamesHost` left `WhatsAppService`. New
`BackgroundDisplayNamesPersistence` (WhatsAppClient) builds the table and
journals; `BackgroundDisplayNameStore.SaveAsync` stays a UWP ctor port
(InternalsVisibleTo Background). Same ownership shape as catalog disk.
## Extraction 4 — enrichment / self-profile / catalog disk owners

`ReleaseEnrichmentAfterHeavyHistoryCoordinator` owns the awaiting-heavy-history
flag + release dispatch. `SelfProfileAuthSync` owns sync-from-auth / self-phone /
avatar persist hosts. `ChatCatalogDiskPersistence` owns full / slice / suspend-tail
persist and startup catalogue hydrate (`IChatCatalogFullPersistHost` /
`ILoadPersistedChatCatalogHost`). Debounce timer stays on the client
(`IChatCatalogPersistHost`). Background display-names host deferred.
## Extraction 4 — four message/freshness owners leave WhatsAppService

`HistoryFreshnessRepairPersistence` (repair/reconnect UTC stamps),
`LiveMessagePersist`, `PersistedMessageLookup` (find + retry rebuild),
and `ActiveChatCacheSideEffects` (cache unload + sync clear) now own the
matching dispatch hosts. Eight `I*Host` interfaces left the client implements
list.
## Extraction 4 — ForgetChatStorageHost owns durable chat-delete I/O

`IForgetChatStorageHost` and `IAppStateLocalHost` left `WhatsAppService`.
New `ForgetChatStorageHost` + `AppStateLocalHost` (WhatsAppClient) run
`ForgetChatStorageDispatch`; catalogue upsert via `ChatCatalogPreviewPersist`.
## Mobile — journal ExtendedExecution keepalive revoke

`LocationKeepAliveService` writes `keepalive|allowed|denied|revoked|retry-*`
to `IRuntimeDiagnostics` and flushes on revoke so the next lockscreen death
can show OS `SystemPolicy` reclaim vs unlock UI storm. No behavior change.
## Extraction 4 — ChatIdentityPersistence owns immediate identity flush

`IChatIdentityPersistence` plus `IPersistChatIdentityStateHost` left
`WhatsAppService`. New `ChatIdentityPersistence` (WhatsAppClient) runs
`PersistChatIdentityStateDispatch`; catalogue preview upsert shared via
`ChatCatalogPreviewPersist`. Same ownership shape as `JidAliasPersistence`.
## Extraction 4 — JidAliasPersistence owns alias table I/O

`IJidAliasPersistence` plus `ITryRecordAliasMappingHost` /
`IRegisterAliasMappingsHost` / `IPersistJidAliasesHost` /
`IFlushPendingSocketAliasesHost` left `WhatsAppService`. New
`JidAliasPersistence` (WhatsAppClient) runs the existing dispatches;
`ISocketAliasRegistrar` gained `RegisterPairs` for bulk flush. Same ownership
shape as `UsyncAliasHost`.
## Extraction 4 — retire IWhatsAppService

Last DI alias and `implements` removed. No ViewModel/façade resolved it;
`ConnectionFacade` already uses connection host ports. Concrete
`WhatsAppService` stays for wire hosts. Doc target surface no longer names
`IWhatsAppConnection` as a rename of that aggregating contract.
## Mobile — abort group listing when window hides (keepalive)

1.8 aborted enrichment phases when CoreWindow hid; `QueryAllGroups` already in
flight still burned IQs for minutes under `location-keepalive` (journal
`background-groups` 182–256s) and the process died on unlock (black screen).
`GroupListingVisibilityGate` defers `NotifyGroupListingDue` / listing start
while hidden, aborts unresolved-metadata mid-pass, arms retry, and flushes on
`IAppVisibility.Changed` when visible again. Package 2.2.23.
## Extraction 4 — DeferredStartupOnce owns deferred-startup CAS

`_deferredStartupMaintenanceStarted` moved out of `WhatsAppService` into
`DeferredStartupOnce`. `StartDeferredStartupMaintenance` claims via
`TryStart`; a second call is a no-op.
## Extraction 4 — PersistedUiLoadGate owns persisted-UI load lock

`LoadPersistedUiState` `SemaphoreSlim` moved out of `WhatsAppService` into
`PersistedUiLoadGate`. Host enter/exit forwards to the gate.
## Extraction 4 — InitGateOwner owns connection-state init lock

`InitializeConnectionStateAsync` `SemaphoreSlim` moved out of `WhatsAppService`
into `InitGateOwner` (WhatsAppClient). Same gate shape as `ConnectionGateLocks`.
## Extraction 4 — ConnectionGateLocks + HydrationDayRetryOwner

Connect and resume/ensure `SemaphoreSlim` gates moved to `ConnectionGateLocks`
(`ConnectAsync` enter/exit; `ConnectionEnsure` uses `ResumeGate`). Hydration
day-retry CTS, day attempts and day-anchor moved to `HydrationDayRetryOwner`
over `IHydrationDayRetryIoHost` (freshness / pipeline / stamp only). Same
ownership shape as the other Phase 4 owners.

## Extraction 4 — PostSyncMaintenanceOwner owns post-replay / enrichment CTS

Post-replay maintenance and post-message enrichment CTS fields, the once-per-
session enrichment CAS, and `Task.Run` arms moved out of `WhatsAppService` into
`PostSyncMaintenanceOwner`. Schedule dispatches run against the owner; the client
only implements `IPostSyncMaintenanceIoHost` (quiet/memory/façade bodies).
Shutdown cancels both CTS via `CancelAll`. Same ownership shape as
`SoftReconnectCoordinator` / `ConnectionHealthMonitorOwner`.

## Extraction 4 — ConnectionHealthMonitorOwner owns health / safety CTS

Connection-health monitor and periodic FULL_HISTORY safety CTS / `Task.Run`
moved out of `WhatsAppService` into `ConnectionHealthMonitorOwner`. Start/Stop
dispatches run against the owner; the client only implements
`IConnectionHealthMonitorIoHost` loop bodies. Same ownership shape as
`SoftReconnectCoordinator`.

## Extraction 4 — SoftReconnectCoordinator owns reconnect slot

Soft auto-reconnect lock and `isReconnecting` moved out of `WhatsAppService` into
`SoftReconnectCoordinator` (WhatsAppClient). Schedule / claim / complete / pairing
slot entry points live on the owner; the client only implements `ISoftReconnectIoHost`
(auth flags, loop body, diagnostics). Same ownership shape as `OfflineReplayFlush` /
`HistoryHydrationBackfill`.
## Mobile — finish FULL_HISTORY on first empty-ack quiet lot (frugal)

Freshness catch-up on Low could burn ~3×50s rounds after WA `ack-accepted`
with `signals=0` (no history payload). Frugal idle decide now finishes
`FinishStagnantProgress` on that empty-ack lot instead of Continues. Generous
path unchanged. Journal: `emptyAckFinish=True`.
## Mobile — pause tip-swapped during list cold fill + skip clean refresh

Cold reattach still hitching: `tip-swapped` walked all 259 previews while
`refresh-visible` Continues Inserted the list, and enrichment phase-clear
scheduled a full rebuild for `mutations=0` (~0.6s). `ChatListColdPopulateGate`
pauses tip UI slices until cold fill completes; order-clean refreshes skip
`BuildVisibleRefreshSource`; enrichment release only reshuffles when dirty.

## Extraction 3.10 — SqliteHistoryQuietFinalize owns generation / delay

Quiet-finalize generation counter and the delayed entry that stamps it before
`SqliteHistoryQuietFinalizeDispatch` moved out of `WhatsAppService` into
`SqliteHistoryQuietFinalize` (WhatsAppClient). The client only implements
`ISqliteHistoryQuietFinalizeHost` I/O. Same ownership shape as
`HistoryHydrationBackfill` / `OfflineReplayFlush`.

## Mobile — list rematerialize + names-phase group listing

Returning to the chat list (and idle refreshes) still closed the process:
`post-replay-names` embedded `QueryAllGroups(force)` (~200s on Low) while
enrichment already owns a groups phase; `refresh-visible` rebuilt aligned
249-row lists for 18–26s and cold reattach Continues every 40ms starved
`incoming-pump` route. Fix: enrichment/background names skip group listing;
`IsRefreshing` covers source build + suppress nested pin refreshes; aligned
lists short-circuit; frugal cold fill uses budget 20 and 120ms Continue gaps.

## Mobile — Debug live paint + name-refresh coalesce

Debug overlay starved Back during FULL_HISTORY catch-up + `list-names-applied`
storms: 250ms log rebinds (up to 60k) and 2s full snapshot+recent. Frugal budget
now uses 1s / 8s timers, 12k log cap, timer health without recent dump, throttled
auto-scroll. `ChatNameRefresh.ApplyAsync` coalesces overlapping callers into one
catalogue walk (+ one follow-up if tickets arrived mid-pass).

## i18n — Legacy Mobile command bar + missing Settings/Debug keys

Chat-actions AppBar labels now resolve `Shell_LegacyChatActions_*.Label`
(was bare keys without `.Text`/`.Label`, so non-EN always fell back). Pivot
chats/status/archived got `x:Uid`. Added English strings for Settings section
hints and Debug Socket slice. English values shipped in every locale pack
except `pt-BR` (held for translators).

## Extraction 3.10 — HistoryHydrationBackfill owns lock / start

Background ON_DEMAND hydration lock and active flag moved from
`WhatsAppService` into `HistoryHydrationBackfill` (WhatsAppClient). The client
only implements `IHistoryHydrationBackfillHost` (candidates, socket request,
settle, diagnostics). Same ownership shape as `OfflineReplayFlush`.

## Mobile — large-group open: skip roster parse + no full name refresh + 5s settle

After flags-only apply, open still lagged until the process died: (1)
`ReadMetadata` always ran `ReadMemberDrafts` (up to 512) then discarded them;
(2) subject-cache kicked `ChatNameRefresh.ApplyAsync()` → `list-names-applied`
~190 storms; (3) `MobileScrollSettleHold` released at 1.8s while list Continues
kept mutating ~250 rows. Fix: `ReadMetadata(..., includeRoster)` / listing
skips drafts; open path drops full name ApplyAsync (row already labeled);
settle hold 5s.

## Extraction 3.10 — OfflineReplayFlush owns pending drain

Flush lock, idle timer, and `PendingMessageQueue` claim/drain moved from
`WhatsAppService` into `OfflineReplayFlush` (WhatsAppClient). The client only
implements `IOfflineReplayFlushIoHost` (live upsert, remove pending, catalogue
schedule, diagnostics). `IPendingMessageFlushHost` resolves to the flush owner.

## Mobile — background location-keepalive no longer paints a black list

With `location-keepalive`, the process stays alive while CoreWindow is hidden.
`refresh-visible` and `tip-swapped` kept mutating the list on that black surface.
`IAppVisibility.Changed` now defers `ChatListViewModel` visible refresh and pauses
`ChatPreviewReconciler` UI slices until the window is visible again.

## Extraction 3.10 — IncomingMessagePump owns the decrypted drain

Queue, Task.Run drain, live timeout / stall bookkeeping, and handle→façade
notify moved from `WhatsAppService.IncomingPump` into
`IncomingMessagePump` (WhatsAppClient). The client only enqueues from the wire,
forwards recovered placeholders, and asks for restart/reset/drain on health /
suspend / resume. Applied-message diagnostics counters live on the pump.

## Mobile — group open skips full roster apply (post-paint lag)

Paint was already gated; after Release, `RefreshGroupSendPermissions` still ran
`ApplyMembers` for 500+ rows and kicked a name refresh that froze the shell
(and Debug). Open path now applies announce/role/count flags only
(`includeRoster: false`); `EnsureGroupRosterLoadedFromStore` left SyncActiveChat.
Full roster stays on the Members pivot (`includeRoster: true`). Also:
`ApplyMembers` chunked off-UI (`rosterBuildChunkSize`), Info Detach cancels
roster CT, frugal name refresh skips roster (`membersToo: false`), Mobile
scroll-settle hold before releasing timeline priority.

## Mobile — group chat open no longer waits on 500+ roster apply

Opening a large group (~568 members) held the UI ~40s between Prepare and
timeline paint: `SyncActiveChat` restored/applied the full roster on the
dispatcher while `YieldForSurfacePaint` waited, and `ChatOpenMetadataProbe`
issued a second `QueryGroupMetadata`. Fix: ref-counted
`ChatTimelineLoadPriorityGate` held from Prepare→Complete; roster restore +
metadata apply wait while held; probe keeps RAM/SQL only (no wire query).

## Extraction 3.9b — client drops public MessagesByChat

`WhatsAppService` no longer re-exports `ChatStateStore.MessagesByChat`. Hosts and
diagnostics reach the store (`GetMessageCount` / `GetMessages` for counts and
on-demand history pages; cache clear/evict still on `_chatState.MessagesByChat`).
Dead client `TrimInMemoryMessageWindow` removed (trim already on `MessageFacade`).
`Chats` binding alias stays.

## Refactor wave — DeferredAvatars seam + pane chrome DRY + GroupJoin map

Two highs + light hygiene (Mobile test window kept clear of Legacy Hold):

- **H1:** `ScheduleDeferredAvatarsCore` unifies enrichment / catch-up / first-sync
  unlock deferred-avatar schedules (`FirstSyncUnlockDeferredAvatarDelay`).
- **H2:** `ChatPaneWideBothChrome` after `ChatPaneLayoutApply` on Unison/WhatsApp/UI
  Chats + Archived (WideBoth splitter vs narrow reset).
- Light: `GroupJoinNotifyMap` (+ tests), Share Complete docs, SyncWorkload regions,
  tipAdvanced asserts on MinValue watermark, ForgetChatStorage / AppState naming
  comments, ShellThemeStrategy fallback note, csproj helper comment.

## Legacy Mobile — Hold opens CommandBar only; dismiss scrim above list chrome

Touch Hold on a chat row still auto-opened the shared template `Grid.ContextFlyout`
(MenuFlyout) in parallel with the actions CommandBar — `Hide()` lost the race.
Legacy now detaches that flyout per row (`DetachRowContextFlyoutForLegacyHold`)
and keeps it for mouse `ShowAt`. Chat-actions dismiss matches ChatDetail
MessageActions: scrim on rows 0–2, actions bar on row 3 (`ZIndex` above
`ListCommandBar`), with the list chrome `IsHitTestVisible=false` while open.

## Open-chat rounds — VSM hitch + shared paint helpers

Two heavy + light cleanup pass while validating PreferFast/Normal yield:

- **H1:** Unison/WhatsApp/UI Chats (+ Archived) apply pane geometry via
  `ChatPaneLayoutApply` (Visibility/GridLength like Legacy) with skip-if-same-pane
  — no `VisualStateManager.GoToState` on list→detail.
- **H2:** `ChatOpenPaintSchedule` + `ChatOpenHostSequence` shared by all
  `ChatDetailView` / Chats hosts (Normal yield, PreferFast Complete).
- Light: Identity dead usings; host `IsWindowVisible` → `IAppVisibility`;
  `SharePickerCatalogRefresh`; csproj Compile for new UI helpers.

## Unison / WhatsApp — list tap opens chat as fast as Legacy

Mobile kept a 2s `TimelineMaterializeDelay` after the ProgressBar on Unison and
WhatsApp list→detail opens; Legacy already set `PreferFastTimelineLoad` on every
open and skipped it. Chats + Archived hosts now set PreferFast before
`CompleteActiveChatLoadAsync` (same path as toast/deep-link). Pre-load hitch:
Unison/WhatsApp yielded the paint turn at `CoreDispatcherPriority.Low` (queued
behind VSM/list layout); Legacy used `Normal` — aligned.

## Share Target — picker list refresh + same host window

Cold “Compartilhar com” opened the picker while Boot still had an empty
`ChatStateStore`, then `EnsurePendingSharePickerVisible` left `IsSharePickerOpen`
already true without rebuilding — overlay stayed empty after chats loaded.
Share now queues until Connected, always rebuilds on Ensure, and refreshes
candidates on `Chats.CollectionChanged` / display-name changes while open
(`SharePickerCatalog`). `ContactsVisualizerControl` applies `ItemsSource` updates
even during deferred open. Activation stays on the Share host window (warm reuses
Frame; cold boots then picker) — no `LaunchUriAsync` handoff — with visibility /
notification init parity to toast.

## Mobile — toast / deep-link chat open no longer waits 2s + tip flood

Opening a chat from a notification (or other deep-link) kept Mobile’s
`TimelineMaterializeDelay` (2s) and let `tip-swapped` UI slices run on the
dispatcher during `LoadMessages`, so the conversation felt frozen for seconds
after cold start. Toast hosts set `PreferFastTimelineLoad` before
`CompleteActiveChatLoadAsync`; that path (and deep-link list hold) skips the
delay (`ChatTimelineOpenPriority`) and holds `ChatTimelineLoadPriorityGate` so
`ChatPreviewReconciler` pauses tip UI until the timeline paints.
`Task.Delay` for the remaining list→detail pause uses `ConfigureAwait(false)`.

## Mobile — stop FULL_HISTORY hang after tip reconcile + stagnant catch-up

Long journals showed quiet waits between full tip walks, then catch-up finish
re-latching force-repair + hydration → periodic FULL_HISTORY forever on Low.
Three gates: full tip reconcile cool-down 5s→90s (`FullChatPreviewReconcileGate`);
`AllowStagnantHistoryRepairCascade` false on Low/Unsupported (no MarkForce /
hydration / periodic re-solicit after stagnant or max-continues; High still
true); seeding the catch-up tip watermark from `MinValue` is no longer
`tipAdvanced` progress (`HistoryCatchUpContinueDecision`).

## Share Target — stay on host window (fix Mobile splash→close)

`ReportCompleted` / `LaunchUriAsync(unison://share)` handoff still killed Mobile:
the share host is the only window, so completing the contract after splash exited
the process. Share Target now materializes the payload, binds
`IShareTargetSession` (`ShareTargetSession`), and routes the picker on that same
window. `ReportCompleted` runs only on picker cancel, after media apply, or on
suspend (text-only keeps the host alive for the composer). Removed the `unison`
protocol handoff.

## Mobile — tighter Low / Unsupported sync rules

`SyncWorkloadStrategy` for Low (1 GB Mobile) and Unsupported (512 MB) now backs
off harder during first sync and enrichment: Low skips history thumbs during
sync, caps adjacent FULL_HISTORY rounds at 4 (was 12), serial enrichment quiet
12s, avatar fetch batch 1, leaner name usync, and deferred-avatar retry at most
twice with a 40s delay. Unsupported disables deferred-avatar wake entirely
(viewport / open-chat only), lengthens quiet gaps, and keeps catch-up at zero.
`DeferredAvatarResolution` reads delay + max retries from the tier via DI.

## Mobile — stop background-names CPU loop + share NRE

Deferred avatar retry (`DeferredAvatarResolution` ~20s) was calling full
`TriggerBackgroundResolution`, so `ResolveMissingNamesAsync` re-ran forever while
avatars stayed deferred — journal `background-names` every ~20–30s after minute 10.
Retry is now pictures-only (`TriggerDeferredAvatarRetry`). Share Target cold start
also NRE’d in `ResumeConnectionWhenVisibleAsync` when connection DI was not ready;
null-guard skips with `visibility-reconnect-skipped`.

## Share Target — Mobile splash→close (handoff attempt; superseded)

Earlier handoff via `LaunchUriAsync(unison://share)` still closed Mobile because
the share host is the only window. Superseded by “stay on host window” above.
Cold boot still re-shows the picker when the connected shell mounts.

## Chat list — coalesce full tip reconcile (Mobile paint storm)

`post-replay` and `deferred-startup` each walked every chat tip within seconds,
flooding Low/Arm UI with `tip-swapped` PropertyChanged. Full reconciles are now
single-flight + cool-down (`FullChatPreviewReconcileGate`; later raised to 90s —
see “stop FULL_HISTORY hang” above); deferred-startup skips the second walk
unless dedupe merged rows or legacy tip repair rewrote strips. Frugal devices
also pause ~48ms between UI slices so the list can paint. Stale tips stay
visible until swap (no per-row “Loading”).

## Phase D — ConnectionConnectAbortedJournal

Prepare-abort journal strings (`connect-aborted` / `reason=…`) moved to
`ConnectionConnectAbortedJournal` in WhatsAppClient (same pattern as
`ConnectionKeyStoreOpenJournal`). Host still only calls `RuntimeDiagnosticsService.Write`.

## Share Target + contacts overlay (Mobile open) + Favourites WP8 jump

Share Target (`windows.shareTarget`) materializes text/files into `IncomingSharePayload`,
routes via `IAppActivationRouter.RouteShare` → shell picker → chat
`ApplyIncomingShareAsync`. Overlay on `MainView` / Legacy `ShellView`.

Contacts overlay open on Mobile: theme strategy now owns compact rows, deferred
`ItemsSource`, and fade (`ContactsPicker*` on `ShellThemeStrategy` /
`IShellThemeService`). Favourites picker is full-bleed (`Grid.RowSpan`);
hardware Back closes while open.

Favourites SemanticZoom jump list is always A–Z + # (`AlphabetJumpTile`); empty
letters stay visible but disabled (WP8-style accent tiles).

## Favorites — SemanticZoom jump list no longer crashes open

Zoomed-out `CollectionGroups` items are `ICollectionViewGroup`, not `AlphabetChatGroup`.
`x:Bind` with the wrong `x:DataType` threw WinRT `0xC000027B` when opening the tab.
Header / jump templates now use `{Binding Key}` / `{Binding Group.Key}`.

## Chat list — context menu no longer opens twice

Modern `ChatListView` had `Grid.ContextFlyout` (platform open) **and** ListView
`Holding`/`RightTapped`/`PointerPressed` calling `ShowAt` — two stacked menus.
Restored feature/2.1 behaviour: ContextFlyout only; clear `ListViewItem.ContextFlyout`.
Legacy still hides the flyout on Hold → CommandBar and ShowAt for mouse.

## Phase D — connect open ownership closed (pump/reconnect stay UWP)

`IConnectionSocketAssignment` lives in Core next to the open host. Abort/clear of the
assigned socket and key-store open journal strings are portable helpers
(`ConnectionAssignedSocketClear`, `ConnectionKeyStoreOpenJournal`). Open sequence
unchanged; **incoming pump and reconnect timers stay on `WhatsAppService`** until an
explicit follow-up (Mobile hot path — do not move without confirmation).

## LidMapping — no boot warm; High only gets a larger LRU

Removed critical-path `GetAllAsync` LID cache warm (hung Mobile cold boot; wasted I/O
even on PC because the LRU already capped entries). **Every** tier:
`WarmMaxPairs = 0` — fill RAM as PN/LID pairs arrive. LRU caps differ only:
Unsupported 512 / Low 1024 / High 2048 pairs. `GetRecentForwardPairsAsync` remains
for tests or a future opt-in seed, not boot. Wiki: [Socket stack](Socket-Stack#addressing-lid-not-jidalias).

Other lifecycle warms audited (left as-is): `ChatStore.WarmAsync` is catalogue-sized
(~hundreds of mute/pin rows, not a mapping dump); `ChatAuthorProjection` person
lookups are per-JID on demand; `FileKeyStore` secondary warm is Signal crypto, not
PN/LID.

## Boot — registered account no longer lands on Start/QR mid-init

Mobile double/triple `OnLaunched` used to hit `InitializeAsync` while cold start
was in flight and return immediately on `_startInProgress`, leaving `AppSurface`
at Startup — Boot then navigated to the language Start screen. Concurrent
callers now await the shared cold-start task; Boot also promotes Connected
before treating leftover Startup as Start. Persisted JID alias restore is
budgeted (3s) and deferred like lid-warm so `jid-aliases` cannot stall the
critical path for 10s+.

## Phase D — ConnectionOpenHost (portable open host)

`ConnectionOpenHost` implements `IConnectionConnectOpenHost` in
`Unison.WhatsAppClient`. `WhatsAppService` only exposes
`IConnectionSocketAssignment` (assign session / key store / refuse / health);
`OpenConnectAsync` routes through the portable host + factory. God client is
no longer the open-host type.

## Extract — ForgetChatStorageDispatch

`ForgetChatStorageDispatch` + `ForgetChatStorageKeys` + `IForgetChatStorageHost`.
Durable chat-delete order (tombstone → history → RAM cache → catalogue) left the
client; store I/O stays on the host. Core tests for key merge and run order.

## Extract — ChatCatalogPersistDispatch

`ChatCatalogPersistDispatch` + `IChatCatalogPersistHost`. Debounced catalogue
`SchedulePersist` / `EnableScheduledPersist` left the client; `PersistScheduler`,
timer and `PersistDataAsync` stay on the host. Core tests for defer / arm /
restore / enable-with-deferred.

## ConnectionFacade — drop IWhatsAppService

`IConnectionEventSource` + `IConnectionSessionHost` (WhatsAppService). Facade
hooks events in the ctor; `AttachWhatsAppService` left `IConnectionService`.
Ensure / resume / lifecycle / session wipe no longer null-check a late attach.

## Extract — IncomingPumpDrainDispatch (Netstandard D)

`IncomingPumpDrainDispatch` + `IIncomingPumpDrainHost`. Live-first drain loop,
live timeout / retry / apply counters left the client; typed queue item and
`HandleDecryptedMessageAsync` stay on the host. Core tests for empty / offline /
timeout / success / fault.

## Extract — serialized post-message enrichment into dispatch

`PostMessageEnrichmentDispatch.RunSerializedAsync` owns the low-memory avatars →
groups quiet gaps. Host ports: defer-avatar gate, deferred schedule, picture
retrieve, group listing. Core tests for defer vs retrieve paths.

## Extract — OfflineReplayFlushDispatch

`OfflineReplayFlushDispatch` + `OfflineReplayFlushBatch` + `IOfflineReplayFlushHost`.
Flush body, ApplyFlushAction and idle-timer claim left the client; timer field /
flush lock / SQLite ports stay on the host. Core tests for id split, apply,
empty drain, persist and restore-on-failure.

## Extract — PostMessageEnrichmentDispatch

`PostMessageEnrichmentDispatch` + `PostMessageEnrichmentGates` +
`IPostMessageEnrichmentHost`. TrySchedule gates (heavy / catch-up / FULL_HISTORY /
list-paint) and the enrichment run body left the client; CAS + CTS schedule stay
on the host. Core tests for classify / try / run paths.

## Extract — PostReplayMaintenanceDispatch

`PostReplayMaintenanceDispatch` + `PostReplayMaintenanceGates` +
`IPostReplayMaintenanceHost`. `SchedulePostReplayMaintenance` only swaps the CTS
and runs the helper (quiet / memory / catch-up / list-paint → ChatFacade notify →
enrichment arm). Core tests for gates and paths.

## Extract — remaining WireSocketEventHandlers thin-wires

`QrCodeWireDispatch`, `AuthStateWireDispatch`, `InboundWireNodeDispatch`,
`DecryptedMessageWireDispatch`, `SocketFacadeWireDispatch` (presence / missing /
outgoing status / receipt / link-code) over host ports. Wire handlers only gate
current-socket then call the helper. Core tests for each.

## Extract — SocketError / HistorySyncWire / SessionInitialized dispatches

Thin-wire trio after ConnectionUpdate: `SocketErrorDispatch` + `ISocketErrorHost`
(OnError / OnStreamError), `HistorySyncWireApply` + `IHistorySyncWireHost`
(OnHistorySyncReceived; still not gated on current socket),
`SessionInitializedDispatch` + `ISessionInitializedHost`. Core tests for each.

## Extract — ConnectionUpdateDispatch from WireSocketEventHandlers

`ConnectionUpdateDispatch` + `IConnectionUpdateHost`. OnConnectionUpdate only
checks current-socket then runs the helper; close disposition apply left the
partial. Core tests cover shutdown / restart / pairing-pending / soft-reconnect /
QR expired / fatal streak.

## App-state contact LID Store(1) coalesce

`JidAliasTable.IsBulkImporting` + pending socket-alias queue in
`WhatsAppService.Identity`: app-state ContactAction / PnForLid dual-writes become
one `RegisterJidAliases` (one Bridge Store log) per collection apply instead of
N× `Stored 1 LID… from app-state-contact`.

## LID mapping disk persist — paced + after history

`SyncWorkloadStrategy` owns `LidMappingPersistBatchSize` / `LidMappingPersistDelayMs`
(Unsupported 8/3000, Low 40/1500, High 120/400). `LidMappingStore` write-behind caches
immediately, queues disk until `ILidMappingDiskPersistGate` opens (HistoryFacade after
quiet-finalize or warm with no hold). `LidMappingPersistHost` debounce + suspend flush.
Not in parallel with first history sync.

## Extract — offline-replay release out of WireSocketEventHandlers

`OfflineReplayRelease` + `OfflineReplayReleaseGates` + `IOfflineReplayReleaseHost`.
Pending-notification handler only checks current-socket then runs the helper.
Four Core tests.

## Extract — 3.3c quiet media save off the client

`QuietMediaMessagePersist` implements `IMediaDownloadHost` over
`IOutgoingMessageHost.PersistLiveAsync` (swallow on failure).
`WhatsAppService` no longer implements the port; `WhatsAppService.Media.cs` gone.
Three Core tests.

## Extract — connection wire pure rules → WhatsAppClient

`SocketTransportFailure`, `FatalStreamCodeFromException`, `PairingRestartStreamCode`,
`ConnectionUpdateRoute`, `StaleSocketEventGate` — OnError / OnStreamError /
OnConnectionUpdate decisions leave the client; hosts only apply side effects.

## Favourites — protocol + SQLite + FavoritesView

Protocol already had `favoritesAction` (bulk list). SQLite gained `Chat.IsFavorite`;
`ChatItem.IsFavorite` is real. `IChatService.SetFavoriteAsync` updates local + sends the
full favourites list (`AppStatePatchFactory.Favorites`). Inbound list replace via
`SyncActionProcessor.FavoritesChanged`. UI: empty CTA, A–Z SemanticZoom, overlay
`ContactsVisualizerControl` (Title + Items + ICommand — no NavigationService hop),
context menu + Legacy More. Filter chip already used `IsFavorite`.

## Phase D — IConnectionSocketSessionFactory (connect open leaves the god client)

`ConnectionConnectOpen` takes `IConnectionSocketSessionFactory`: UWP
`UwpConnectionSocketSessionFactory` owns `SocketBridge` build, remote hooks,
`SocketEventHandlerWiring`, key-store init, and transport open.
`WhatsAppService` only assigns the session + key store and starts health.
App registers concrete `WhatsAppService` so host ports no longer cast
`IWhatsAppService`.

## Phase D — Init(IWaTransport) shape on connect open

Host builds transports (`WaTransportConnectAttempt` + factory) and calls
`SocketBridge.ConnectWithTransportsAsync`. Bridge no longer chooses/news WinRT.
Remote façade hooks left `BuildSocketBridge` (`SocketBridgeRemoteHooks`). Memory
diagnostics go through `IAppMemoryInfo.LimitBytes`. Self PN/LID filing is
`SelfIdentityAliasPair`.

## Host owns transport construction — IWhatsAppTransportFactory

`SocketBridge` no longer `new`s StreamSocket/MessageWebSocket or reads DeviceFamily.
UWP `UwpWhatsAppTransportFactory` + `ISystemInfoProvider.IsMobile` feed connect order
(`WaTransportConnectOrder`). First step toward Init(IWaTransport) / host-only UWP.

## Phase 3.7b done — LidMappingStore behind JidAliasTable seam

Key shapes reconciled (`TryGetCachedPairedJid` re-attaches device/hosted). Shared
`LidMapping.TryFromAliasPair`. Durable warm on init (`GetAllAsync` /
`WarmCacheFromStorageAsync`). Dual-write + bulk restore already in. Table stays
the sync owner (self-poison / lid-like rules); retiring it is a later phase.

## Extract — SentMessageRetryRebuild (text-only retry bytes)

Rule for rebuilding a peer-requested resend from the persisted row lives in Core;
`ResolveSentMessageForRetryAsync` only loads and logs.

## Phase 3.7b — bulk import + dual-write coalesce on restore

`JidAliasTable.BeginBulkImport` + `RememberPairs`: persistence restore writes the
table once, then one store batch (not N fire-and-forgets / N `Changed`).

## Phase 3.7b — dual-write table → LidMappingStore

`ILidMappingMemory.RememberPair` + `LidMappingMemoryAdapter` fire-and-forget
`StoreMappingsAsync`. `JidAliasTable` indexer/`Add` dual-write LID↔PN pairs so
the store stays warm with the sync map.

## Phase 3.7b started — LidMappingStore shared + sync peek

Group `@g.us` lowercased in `JidHelper.Normalize`. One DI `LidMappingStore` feeds
`SocketBridge` and `JidAliasTable` via `ILidMappingMemory` (cache promote on miss).
Table still owns the sync map.

## Phase 4 — ConnectAsync transport open + handler wiring

`ConnectionConnectOpen` builds/wires/opens the transport after prepare.
Handlers live in `WireSocketEventHandlers`. Three Core tests.

## Phase 4 — ConnectAsync prepare + close disposition

`ConnectionConnectPrepare` drops the previous socket / loads auth / applies
registered-session connect state. `ConnectionCloseDisposition` decides restart /
registered-close / QR-expired reconnect policy. Sixteen Core tests.

## Phase 4 — ConnectionHealthMonitor loop extracted

Background health loop (defer-aware + 1.8.3 A/B) is `ConnectionHealthMonitor` +
`IConnectionHealthMonitorHost`. Policy thresholds stay in `ConnectionHealthPolicy`.
Three Core tests.

## Fix — toast activation remounted Boot on WhatsApp Legacy

`IsKnownRootContent` only knew `MainView`. Legacy AppShell is `ShellView`, so a
toast while the app was open remounted Boot (intro again → black screen). Now
recognizes Legacy `ShellView` and any strategy `AppShell` page. Unison /
WhatsApp (non-legacy) already used `MainView` and were fine.

## Phase 4 — soft-reconnect + lifecycle + Connect gates on façade/helpers

`ConnectionFacade` implements `IConnectionSoftReconnect` over
`IConnectionSoftReconnectHost`. Suspend/shutdown is `ConnectionLifecycle` +
`IConnectionLifecycleHost`. `ConnectAsync` early gates are
`ConnectionConnectGates`. Health-monitor *loop* still on the client.

## Phase 4 wave 2 — ConnectionBrokerTransfer policy extracted

Warm broker handoff (ready check, suspend prep, transfer, health restart on
failure) is `ConnectionBrokerTransfer` + `IConnectionBrokerTransferHost`. Answers
true only when ownership moved. Five Core tests.

## Phase 4 wave 2 — ConnectionPairingStage2 policy extracted

Close-515 stage-2 reconnect (wait, ConnectAsync, soft-reconnect on registered
failure) is `ConnectionPairingStage2` + `IConnectionPairingStage2Host`. Four
Core tests.

## Phase 4 wave 2 — ConnectionResume policy extracted

Foreground resume (fatal block, broker reconnect consume, reclaim, force-fresh
ensure, soft-reconnect fallback) is `ConnectionResume` + `IConnectionResumeHost`.
`ConnectionFacade.ResumeAsync` runs it; five Core tests.

## Phase 4 wave 2 — ConnectionEnsure policy extracted

Ensure-connected budget (healthy check, drop, connect timeout, session gate)
is `ConnectionEnsure` + `IConnectionEnsureHost`. Façade and send host share it;
four Core tests.

## Phase 4 — catch-up idle decide on HistoryFacade

`NotifyCatchUpIdleBatch` owns quiet-lot / watchdog / timeout decide + adjacent
FULL_HISTORY. Client keeps `IHistoryCatchUpHost` + shared `HistoryCatchUpContinuation`.

## Phase 4 — IConnectionSoftReconnect port

`RequestSoftReconnect` / `RequestCatchUpContinueReconnect` expose the client's
auto-reconnect and catch-up-continue seams without naming the whole service.

## Phase 4 — MediaAvailability EnsureConnected via IConnectionService

On-demand media no longer names `IWhatsAppService` for connect; it uses the
connection façade like App/shell.

## Phase 3 — UsyncAliasHost + ISocketAliasRegistrar

`TryFileUsyncAlias` left the client: `UsyncAliasHost` files via `UsyncAliasFiling` then
calls `ISocketAliasRegistrar` (socket register + Me heal). Shared with alias persistence.

## Phase 3 — media hydrate uses session transport readiness

`IMediaDownloadHost.HasLiveSocket` removed; image/sticker hydrate asks
`IWhatsAppSessionProvider.IsTransportReady`. Host is quiet-save only.

## Phase 3 — DeferredAvatarResolution owns the retry timer

`IDeferredAvatarResolution` is a WhatsAppClient singleton; the client no longer
holds the CTS. Shutdown / socket replace cancel via the port.

## Phase 3 — BackgroundResolutionPass + IBackgroundResolutionGate

Enrichment orchestration (quiet / handshake / replay / catch-up / avatar defer)
moved to `BackgroundResolutionPass` on `ContactFacade`. Client keeps
`IBackgroundResolutionGate`. Six Core tests.

## Phase B — post-replay, deferred startup, offline release, receipt metadata, self name

`NotifyPostReplayMaintenanceAsync` / `NotifyDeferredStartupListRepairAsync` on
`ChatFacade`. `NotifyBackgroundResolutionDueAsync` (names + group listing) on
`ContactFacade`. `NotifyOfflineReplayReleasedAsync` + `CompleteFirstOfflineRelease`.
Receipt path: façade applies group metadata then counts; host is IQ + cache.
`SelfDisplayName` blank filled from `SelfProfileState` on `MessageFacade`.

## Phase B — dead host Func/event, inbound stanza Notify*, history landed

Dropped unused `ExpandNameLookupCandidates`, host `IStatusService` Func, and orphan
`OnMessage` raise. `ContactFacade.NotifyInboundMessageNode` owns push-name gates.
`HistoryFacade.ApplyHistorySyncAsync` calls `IHistorySyncHost.NoteHistorySyncLanded`
(persist enable + first-content enrichment).

## Phase B — outgoing UI notify/accept/preview; media + avatar off host; wire Notify*

`OutgoingTextSend` / `OutgoingMediaSend` call façade callbacks for accept, local
preview, and `NotifyChatMessagesChanged` (removed from `IOutgoingMessageHost`).
`LoadLiveOverlay` is self-call on `MessageFacade`. Media download and
`ChatAvatarFetch` notify via lazy `IMessageService` / `IContactService`
(`IAvatarReport` gone). Socket acks/status/receipts use
`NotifyInboundWireAck` / `NotifyOutgoingStatusAsync` / `NotifyReceiptAsync`.

## Phase B — MissingMessageLedger + PlaceholderResendDispatch on MessageFacade

Ledger, schedule, drain, ack apply, and peer-data claim live on `MessageFacade`.
Host keeps only `IPlaceholderResendSocket` (handshake + generate id + wire send).
`IMissingMessageChatHost` is forget-only; ChatFacade resolves it to the message façade.

## Phase B — UI marshal, offline settle, sqlite notify, decrypted notify, drain deferral

`NotifyChatMessagesChanged` marshals via `IDispatcher`. `NotifyOfflineReplaySettledAsync`
owns tips + optional placeholder drain. `NotifySqliteHistoryChunkApplied` raises the null
history surface notify. `NotifyIncomingDecryptedAsync` fills quiet/window/active context.
Drain deferral uses `SyncWorkGate` / history-on-demand on the façade (host keeps single resend).

## Phase B — placeholder drain, journal recover, receipt group metadata

`SchedulePlaceholderResendDrain` / drain loop on `MessageFacade` (host keeps
ledger + deferral + single resend). `RecoverPendingIncomingJournalAsync` on
`MessageFacade` (flush via `IPendingMessageFlushHost`). Receipt path applies
group IQ via `IGroupService.ApplyGroupMetadataFromResponseAsync`.

## Phase B — HistoryFacade.ApplyHistorySyncAsync owns chunk apply + notify

Connection calls `ApplyHistorySyncAsync` (persist via `SyncMessageHistoryAsync` +
`NotifyHistorySyncReceived`). Enrichment gates stay on the host.

## Phase B — legacy preview surface refresh on ChatFacade

After repair, ChatFacade clears `IMessageStore` RAM cache and calls
`IHistoryService.NotifyHistorySyncReceived(null)`. Dropped
`IOfflineReplayHost.NotifyHistorySurfaceRefresh`.

## Phase B — Route owns session-control early exits; NotifyChatMessagesChanged nudges store

`RouteIncomingChatEnvelopeAsync` classifies peer-data / placeholder / app-state
session-only (pump only builds the request). `NotifyChatMessagesChanged` also
calls `ChatStateStore.NotifyMessagesChanged`; host Raise is marshal-only.

## Phase B — ProfileFacade via IConnectionService

`ProfileFacade` uses `SessionEstablished` + `EnsureConnectedAsync` on
`IConnectionService` instead of `IWhatsAppService.OnSessionInitialized` /
client `EnsureConnectedAsync`.

## Phase B — history / contact / group notify owns former client events

`NotifyHistorySyncReceived` / `NotifySessionCleared` / `NotifyBackgroundHistorySyncBounced`
on `HistoryFacade`; `NotifyAvatarCached` / `NotifyJidAliasResolved` on `ContactFacade`;
`NotifyGroupListingDue` on `GroupFacade`. Host raises those instead of
`OnHistorySync*` / `OnAvatar*` / `OnJidAlias*` / `OnGroupListingDue` /
`OnBackgroundHistorySyncBounced`. Contact and Group façades no longer take
`IWhatsAppService` only to subscribe.

## Phase B — history ack status + EnsureConnected via IConnectionService

Rejected FULL_HISTORY ack raises sync status on `HistoryFacade`; host only ends
the catch-up banner / resync wait. Resync connect uses `IConnectionService`.

## Phase B — PresenceUpdated owned by MessageFacade; drop IWhatsAppService

`NotifyPresenceUpdated` replaces client `OnPresenceUpdate`. `MessageFacade` no
longer takes `IWhatsAppService`. Connection forwards socket presence and both
ack kinds (placeholder + history-on-demand) in one place.

## Phase B — history-on-demand ack on HistoryFacade

`IHistoryService.HandleOnDemandAck` owns registry Ack + logging; catch-up banner /
timeout stay on `IHistorySyncHost`. Connection only forwards ack attrs.

## Phase B — require connection/enqueue/history deps; thin Connection socket hooks

`MessageFacade` requires `Func<IConnectionService>`, `IIncomingMessageEnqueueHost`,
and `HistoryOnDemandRegistry` (pin connect has no WA fallback). Connection
forwards missing-message / outgoing status / receipts straight to the façade.

## Phase B — ChatMessagesChanged owned by MessageFacade

`IMessageService.NotifyChatMessagesChanged` replaces client
`OnChatMessagesChanged`. Host still marshals to the UI thread and nudges
`ChatStateStore`; VMs listen only on the façade.

## Phase B — history LID mappings via IJidAliasPersistence

`HistoryFacade` files chunk LID↔PN pairs through `IJidAliasPersistence`;
`ApplyHistoryLidMappings` left `IHistorySyncHost`. Placeholder-resend ack
attrs are forwarded from Connection directly into `MessageFacade`.

## Phase B — alias hints in Route; peer-data + receipts on MessageFacade

`RouteIncomingChatEnvelopeAsync` registers envelope alias hints. Peer-data
responses are `HandlePeerDataOperationResponseAsync` (history observe logs +
placeholder recovery). `HandleReceiptAsync` is on `IMessageService`.

## Phase B — drop message-control queue; peer-data awaits on pump

Peer-data responses await on the ingest pump like placeholders. Serial
`QueueMessageControlWork` and its tail fields are gone.

## Phase B — stanza notify push-name on ContactFacade

`IContactService.ApplyStanzaNotifyPushName` owns notify sanitize, remember,
self-capture, and placeholder row relabel. Connection only forwards stanza attrs.

## Phase B — placeholder ack + socket missing-message on MessageFacade

`HandlePlaceholderResendAck` and `NoteMissingMessageAndRequestResendAsync` own
ack logging/ledger apply and the socket missing-message path. Connection only
forwards attrs / event fields.

## Phase B — peer-data placeholder recovery + pin connect via façade

`ApplyPeerDataPlaceholderResendsAsync` decodes resend payloads and re-enqueues
through `IIncomingMessageEnqueueHost` (no recursive pump). Message pin
`EnsureConnected` goes through `IConnectionService`.

## Phase B — placeholder envelopes on MessageFacade

`IMessageService.HandleIncomingPlaceholderAsync` notes the id and requests a
resend via `IMissingMessageChatHost`. Pump no longer registers or queues that
path; dead alias-linked helpers removed from `IncomingPump`.

## Phase B — RouteIncomingChatEnvelope owns post-session inbound path

`IMessageService.RouteIncomingChatEnvelopeAsync` covers status, offline fast-path,
DM routing, self-collapse, envelope controls, and content. Pump keeps session /
peer-data / alias-hint / drain only.

## Phase B — receipts host, alias hints, envelope control, AppStateSync, journal tips

`IOutgoingReceiptHost` no longer forwards status. Envelope alias hints and
revoke/pin/reaction dispatch live on Contact/Message façades. AppStateSync
calls façades directly; journal recovery previews on `ChatFacade`.

## Phase B — ProcessIncomingChatContent on MessageFacade

Render → push-name → sender/attention → bubble → AcceptIncomingTimeline →
alias/duplicate/insert follow-up lives on `IMessageService.ProcessIncomingChatContentAsync`.
Pump after revoke/pin/reaction only supplies envelope fields + quiet/active flags.

## Phase B — alias consolidate, status ingest, reaction/offline wrappers

`ApplyIncomingAliasConsolidatedAsync` owns finalize + tip. Live status builds and
ingests on `IStatusService.IngestLiveFromDecryptedAsync` (pump no longer raises
`OnLiveStatusReceived` for this path). `TryHandleOfflineDuplicateFast` and
`ApplyIncomingReactionFromEnvelopeAsync` collapse pump orchestration. Dead
`IIncomingRevocationHost` removed.

## Phase B — incoming insert + duplicate follow-up on MessageFacade

`IMessageService.ApplyIncomingInsertedAsync` owns offline tip/persist/unload and
live list-apply + notify + persist + hydrate. `ApplyIncomingDuplicateAsync` owns
duplicate persist/notify/missing-resolve/tip. `IMissingMessageChatHost.ResolveMissingMessage`
exposes ledger clear. Alias-consolidate finalize stays pump-queued.

## Phase B — incoming envelope preview on ChatFacade

`IChatService.ApplyIncomingEnvelopePreviewAsync` owns live tip refresh vs offline
replay tip (+ optional dirty mark). Pump alias/duplicate/insert-offline paths call
one helper; online still queues control work, offline stays on the pump thread.

## Phase B — self push-name app-state + media hydrate schedule on façades

`IContactService.ApplyRemoteSelfPushNameAsync` owns app-state self push-name
(`CaptureSelfPushName` + contact-name batch); `IResolvedNameApplyHost` no longer
has `ApplySelfPushNameFromAppStateAsync`. `IMessageService.ScheduleIncomingMediaHydration`
owns fire-and-forget sticker/image hydrate beside the pump.

## Phase B — app-state delete + message pin on façades

`IMessageService.ApplyAppStateDeleteMessageAsync` and
`ApplyPinnedMessageStateAsync` own delete-for-me and local/inbound message pin
(RAM, pending hold, SQLite pins, notify). `IChatService.ApplyAppStateDeleteChatAsync`
owns chat delete RAM + badge; durable I/O is `IAppStateLocalHost.ForgetChatStorageAsync`
only. `IAppStateLocalHost.ApplyChatDeletionAsync` / `ApplyMessagePinAsync` removed.
SocketBridge and AppStateSync forward to the façades. `PendingMessageState` leaves
the client ctor (DI singleton stays for `MessageFacade`).

## Phase B — revoke host collapsed; AcceptOutgoing + LoadLiveOverlay on façade

`IIncomingRevocationHost` removed: revoke uses `ChatStateStore` + `IBoundMutationGate`
+ `IChatService.RefreshChatPreviewAsync`. `AcceptOutgoingTimeline`,
`ApplyHeldMessageState`, and `LoadLiveOverlayAsync` live on `IMessageService`;
`IOutgoingMessageHost` AcceptOutgoing / LoadLiveOverlay forward to the façade.

## Phase B — outgoing status on MessageFacade + PendingMessageState DI

`IMessageService.ApplyOutgoingStatusAsync` owns receipt/send-ack status on
`MessagesByChat`, list-tip ticks, hold/forget via shared `PendingMessageState`
singleton, and persist enqueue. `HandleReceiptAsync` applies through that path;
`IOutgoingReceiptHost.ApplyOutgoingStatusAsync` forwards. Pin hold still uses the
same `PendingMessageState` instance on the client.

## Phase B — reaction, push-name, alias finalize, cached-id probe

`IMessageService.ApplyIncomingReactionAsync` owns reaction map/persist/notify.
`IContactService.AcceptIncomingPushName` owns envelope push-name accept (self + peer).
`IMessageService.FinalizeAliasConsolidateAsync` owns post-AliasConsolidated store
delete / survivor persist / list dedupe. `HasCachedMessageId` drives the offline
fast-path probe. Preview refresh after alias consolidate stays pump-orchestrated.

## Phase B — offline duplicate enrich + shared PendingMessageQueue

`IMessageService.EnrichOfflineDuplicateFast` owns the offline fast-path name/participant
patch (no render/UI). `PendingMessageQueue` is a DI singleton shared by
`MessageFacade.QueueIncomingPersist` and Persistence flush; flush-now / idle timer stay
on `IPendingMessageFlushHost` (client timer + SQLite drain).

## Phase B — AcceptIncomingTimeline + QueueIncomingPersist on MessageFacade

`IMessageService.AcceptIncomingTimeline` runs `IncomingTimeline` over
`ChatStateStore.MessagesByChat` (alias collect via `AliasLinkedDirectChats` /
`NameLookupCandidates`). `QueueIncomingPersist` uses `IOutgoingMessageHost.QueueForPersist`
(pending SQLite batch + catalogue schedule). Pump only calls the façade; private
wrappers removed. Alias-consolidate SQLite/dedupe side-effects stay pump-orchestrated.

## Phase B — inbound revoke + pin-in-chat on MessageFacade

`IMessageService.ApplyIncomingRevocationAsync` owns revoke apply (envelope cleanup,
`MessageRevocationContent` tombstone, persist, active-chat notify, tip refresh when
the revoked row was the list preview). Host port `IIncomingRevocationHost` keeps
`MessagesByChat` find/remove and LocalizedChatStripLabels tip refresh.
`IMessageService.ApplyIncomingPinInChatAsync` computes `MessagePinWindow` and writes
through `IAppStateLocalHost.ApplyMessagePinAsync`. Pump only queues/dispatches.

## Phase B — self push-name capture on ContactFacade

`ContactFacade.CaptureSelfPushName` owns dash/PreferEstablished/RememberPersonName/
list relabel. `IResolvedNameApplyHost` is auth+sidebar write (`WriteSelfDisplayName`)
plus identity reads. `StartupPhaseTrace` lives in WhatsAppClient over `IRuntimeDiagnostics`.

## Phase B — usync alias merge uses TransientChatMerge

`ChatListAliasMerge.MergeAsync` applies `TransientChatMerge` before dropping the
LID row (same preview/unread/avatar/name policy as live collapse). App-state
self push-name capture goes through `IContactService.CaptureSelfPushName`.

## Phase B — transient direct-chat collapse on ChatFacade

Live self-chat LID collapse is `IChatService.CollapseTransientDirectChatAsync`
over enriched `ChatListAliasMerge.CollapseTransientAsync` (`TransientChatMerge` +
name maps). Missing-message ledger forget is `IMissingMessageChatHost`. Socket
`ContactUpdate` → `AccountContactUpdate` mapping is `AccountContactUpdateMap`.

## Phase B — chat flags / read on ChatFacade

`ChatFacade` owns local archive / pin / mute / read (`ApplyLocalChatFlagsAsync` /
`ApplyLocalChatReadStateAsync`). `IAppStateLocalHost` keeps only chat delete and
message pin. SocketBridge fallbacks and dead `ApplyChatUpdateAsync` / contact
update wrappers removed.

## Phase B — stored preview repair via ChatFacade

Post-replay large-drain in-memory tip repair calls
`IChatService.ReconcileChatListFromStoredAsync` /
`RefreshAllChatPreviewsFromStoredAsync`. `WhatsAppService` no longer holds
`StoredChatPreviewRefresh`.

## Phase B — ChatNameRefresh leaves WhatsAppService

`IContactService.ApplyResolvedNamesToChatListAsync` is the catch-up / self-name list
relabel. `ContactFacade` owns `ChatNameRefresh.Applied` (diagnostics + `DisplayNamesUpdated`);
`WhatsAppService` no longer holds the helper.

## Phase B — resolved-name batch + tip reconcile on façades

`ContactFacade` owns `ApplyResolvedNameBatchAsync` and `NormalizePersistedChatNamesAsync`
(remote subjects / contact names / account contact updates go through it).
`IResolvedNameApplyHost` is self push-name only. Client startup / catch-up tip reconcile
calls `IChatService.ReconcileChatPreviewsFromSqliteAsync`; `ChatPreviewReconciler` is no
longer held by `WhatsAppService`.

## 2.0.19 — per-JID hydration fallback after empty FULL_HISTORY

When FULL_HISTORY catch-up finishes stagnant/empty (or freshness reconnect is on
cooldown) and tips stay stale, hydrate via per-chat `HISTORY_SYNC_ON_DEMAND`
(ledger Pending → InFlight → HasMore/Synced), then solicit FULL_HISTORY again.
Day retries: every 3 hours, max 5 attempts, until tips look up-to-date.

## 2.0.18 — legacy attach icons + toast deep-link sync UI

WhatsApp Legacy attach tiles use dedicated glyphs (picture, video, doc, audio,
contact, location). Toast/tile cold open keeps only "Preparing conversations…"
on the list until the conversation loads — "Synchronizing…" is deferred and
flushed after deep-link release (warm toast only hides the sync line, no overlay).

## 2.0.13 — camera preview orientation on Mobile

In-chat camera preview and stills were sideways on portrait-first phones because
`MediaCapture` had no enclosure / display rotation. `ICameraOrientationService`
(Core math + UWP WinRT sensors) applies `MF_MT_VIDEO_ROTATION`, mirrors the front
camera, and stamps JPEG EXIF — same path as Unigram / CameraStarterKit. Desktop
webcams stay unrotated.

## 2.0.12 — first-sync list hold until history + names

Chat list stayed behind `x:Load` until zero-sync is really done: FULL_HISTORY
catch-up idle, then directory names, then unlock (photos after). Empty StatusV3
quiet (`sqlite-empty-lot` with `processed=0`) no longer finishes catch-up while
the first-sync hold is up — Bootstrap/Recent often arrives next. Toast deep-link
holds the list until the conversation is ready. Avatar network work stays deferred
until after list release.

## In-chat camera pick

`AttachCameraCommand` shows `CameraPickView` over the conversation
(`ContentPresenter` on each chat-detail shell). Chrome: back, flash on/off,
switch camera when `IsMultipleCameras` (WinRT video devices). Shutter JPEG bytes
go through `CameraPickViewModel.PhotoCaptured` into the existing image-send
preview. Webcam capability added to the package.


## Composer can send documents

`AttachFileCommand` opens a document-only picker (`OutgoingDocumentKinds`: PDF, office,
archives, text — not image/audio/video). The send path mirrors image/audio:
`OutgoingMediaSend` → `IOutgoingMessageHost.SendDocumentAsync` →
`SocketBridge.SendDocumentMessageAsync` → Baileys `MediaType.Document` /
`DocumentMessage`. `IMessageService.SendDocumentAsync` is the façade entry.


## Startup UI load left the client contract

`LoadPersistedUiStateAsync` and `StartDeferredStartupMaintenance` go through
`IStartupUiHost`. `ConnectionFacade` is the caller; both members left `IWhatsAppService`.


## Usync alias filing left the client contract

`TryFileUsyncAlias` is `IUsyncAliasHost`. The usync resolver no longer takes
`IWhatsAppService` for that write. The member left the contract.


## History sync notifies left the client contract

Chunk started/applied, LID filing from history and the full on-demand request go through
`IHistorySyncHost`. `HistoryFacade` is the caller; the four members left `IWhatsAppService`.


## Conversation resync left the client contract

Wiping in-memory chats, forcing app-state pin/mute re-report and the no-socket full
resync fallback go through `IConversationResyncHost`. `HistoryFacade` is the only
caller; the three members left `IWhatsAppService`.


## Personal chat keeps the profile name

The notes-to-self row used to take a WhatsApp push nick or an agenda entry under the
account's own number ahead of the logged-in profile name, so name enrichment could rename
it to something unrelated. `ContactDisplayNames` now prefers the profile (then credentials)
for self addresses; push and agenda only fill gaps.


## Chat pin and delete no longer name the client

Local chat pin, chat delete and message pin go through `IAppStateLocalHost`. The chat
façade dropped its `IWhatsAppService` dependency. The three members left the contract.


## SQLite tip reconcile and deferred avatars left the client contract

`ChatFacade` owns `ReconcileChatPreviewsFromSqliteAsync` over `ChatPreviewReconciler`.
`ChatAvatarPolicy` asks for the next enrichment pass through `IDeferredAvatarResolution`.
Both members left `IWhatsAppService`. No behaviour change.


## Open-chat merge left the façade body

Combining SQLite history rows with the live RAM overlay is `OpenChatMessageMerge`. The
message façade maps history rows and asks `IOutgoingMessageHost.LoadLiveOverlayAsync` for
the overlay; `LoadMessagesForChatAsync` left `IWhatsAppService`. No behaviour change.


## Alias merge and usync filing left the client

Collapsing a LID chat into its phone row is `ChatListAliasMerge`. Filing an accepted usync
pair into the alias table is `UsyncAliasFiling`. The chat façade and the usync resolver call
the merge helper; the client only keeps `TryFileUsyncAlias` so it can register the pair with
the live socket and heal our own identity afterward. `MergeDuplicateChatsAsync` and
`RequestAliasChatMerge` left `IWhatsAppService`.
 This is a wiki-facing merge of the Unison.Socket architecture PR, the product “What’s New” notes, the Socket Broker work, v6.9, and v6.8. It is not a substitute for git history.

---

## App lifecycle goes through the connection façade

Resume, memory release, broker hand-off, suspend and shutdown are called on `IConnectionService`
instead of the WhatsApp client. The façade forwards to the client as before, and the hand-off still
reports true only when the broker took the socket. No behaviour change.

The Debug-only file-watch sender is started once by `App` instead of being started and stopped by
the connection; it already waited for a ready transport before sending.

## Façades read the chat list and name tables directly

The chat and contact façades now take the chat list, the address-book names, the conversation row
index and the push-name lookup from the shared Core objects instead of asking the client.
`Chats`, `PhoneContactNamesByJid`, `GetTotalUnreadCount`, `GetLiveMessages`,
`GetChatRowsForCanonicalJid`, `HasResolvedContactName` and `SeedChatMessagesInMemoryAsync` left
`IWhatsAppService`. No behaviour change.

## Chat names are applied to the list after sync

When a sync ended, names the app already knew could stay off the chat list, which kept showing
numbers and addresses even though opening the chat showed the name. The opportunistic name pass
skipped the local re-apply on every early exit (cooldown, a refresh running, nothing left to ask the
server). It now applies known names first, and the end of the history catch-up applies them too,
without waiting on the post-sync enrichment.

## Group recipient count left the client

How many members a group receipt has to hear from before a message turns delivered or read is cached
by `GroupRecipientCountCache` in Core, 30 minutes per group as before. The client lost the dictionary,
its entry class and `_messageStateLock`. No behaviour change.

A pin arriving from another device now writes each store key once (`ChatPinStoreKeys.Merge`); the
row and wire keys used to overlap and repeat the upsert. Two duplicated client blocks became helpers
(find-or-add row for app-state, apply a message as the list tip).

## Calls and Favorites empty states are unlocked

Unison and WhatsApp shells can open Calls and Favorites from the sidebar (they were greyed out).
Each section is a shared page with title and hamburger, and a shared empty-state control for the body:
desktop shows the hint at the top-left, mobile centered. The Legacy pivot uses the same controls
instead of “Coming soon”. There is still no call history or favorites list — only the empty copy.

## UI thread and chat-list save are no longer client members

Facades and contact helpers now get the UI thread from an injected `AttachedUiDispatcher` and save
the chat list through `IChatCatalogPersistence`, instead of calling `RunOnUiThreadAsync`,
`SchedulePersistPublic` and `PersistChatListRowsPublic` on `IWhatsAppService`. Those three members
left the contract. The save debounce itself still lives in the client until the connection
shutdown moves (phase 4). No behaviour change.

The picture a contact lookup finds is fetched by the contact façade too
(`FetchAvatarForResolvedContactAsync` left the contract). It now fills the same row the "has no
picture yet" check found; before, when a person had two rows, it could look at the one that already
had a picture and fill nothing.

The group listing at the end of the background pass is started by an event the group façade
listens to (`OnGroupListingDue`), so the client no longer holds the group service. The pass clears
its own status before handing over, and the façade shows "Loading group info" until the listing ends.

When a phone number and a LID are newly paired, the rows still without a picture are handed to the
contact façade by an event (`OnAvatarRetryDue`) instead of a client forward, and the façade forces
the retry. A failing retry no longer aborts the alias follow-up; the duplicate merge still runs. The
"no contact façade" picture fallback of the background pass is gone — it only forwarded back to the
façade.

## A deleted message is a state, shown in your language

Deleting a message for everyone used to overwrite its text with the English "[Message Deleted]", and
that string was what the bubble, the chat list and the store all read. Now the message is only flagged
(`IsRevoked`) and emptied; the bubble shows an icon and "This message was deleted" in the app language,
and the chat list shows the same through a new `Revoked` preview kind. A deleted last message stays on
the list line, as on the phone, instead of the reconcile pass bringing back the message before it. A
list line saved by an older build with the English text is repaired once at startup.

## A contact found by number keeps its pin, mute and unread count

When a contact lookup or a new chat pairs a LID row with the phone row of the same person, the two
rows now fold through the same pass as the list dedupe. The LID row's pin, mute, unread count,
newer preview and picture used to be dropped; only its messages moved. Removing a message deleted on
another device, and the leftover row of an old revoke, also go through the message cache now, so the
message id is forgotten with it. A row repaired from an old "[Message Deleted]" line with nothing to
replace it also loses the stale message id. A chat update that touches only pin or only mute is read
by `AppStatePinMapping` / `AppStateMuteMapping`, and the badge total, the chat-row index, the reconcile
tip choice, the self name precedence and the pin-in-chat window are Core rules with tests.

## Usync names filed by the contact façade

What a contact lookup learns about a name is now stored by `ContactFacade` directly in the shared
name table (`UsyncContactCaches`), and the "already a known number?" search reads the alias and name
tables itself. Three members left `IWhatsAppService`. Filing the LID/phone pair, fetching the picture
and merging duplicate chats still go through the client.

## Resolved names written in one pass

Applying a freshly resolved name to a chat title, and to a group member, is `ResolvedNameApply`.
The two copies in the client now call it. A group member is still renamed on any non-blank name
that differs, which is the rule that copy already had.

## Merged duplicate chats keep the newer preview

When two rows for the same contact merge (phone and LID), the newest message is now compared on each
row's own messages before they are combined. The row that was folded away used to read as empty, so
the surviving row could keep an older last-message line than the one it absorbed.

## Alias follow-up keeps its avatar retries on failure

The follow-up that runs after new LID/phone pairs arrive (rewrite the alias file, merge duplicate
rows, retry missing avatars) keeps what it owes in `AliasFollowUpQueue`. A pass that failed used to
drop its avatar retries; they now wait for the next pass.

## One snapshot for every chat-list save

The periodic, suspend and identity saves of the chat list now take the same snapshot
(`ChatCatalogSnapshot`), mapped while still on the UI thread. The identity save, which runs after
duplicate conversations are merged, used to drop the newest message's id, its mentions and the group
sender when it was the first to write a row.

## Legacy command bar centred on the whole bar

The primary buttons on the chat list, Status and section bars are now centred on the full width of
the bar, not on the width left of the … button. Buttons sit 2px closer on each side, and the label
under each icon keeps 2px off the bottom of the bar.

## Message timelines have one owner

Every edit to an open chat's in-memory messages now goes through `ChatMessageCache`: the initial
window, load-more, the pinned-message insert, and the chat store's own upsert and remove. The store's
writes used to skip the seen-id index and sort on raw timestamps. Load-more no longer loses room to
duplicates inside one page.

## Message cache keys canonicalized in the cache

Folding conversations stored under an alias key into their canonical one is
`ChatMessageCache.CanonicalizeKeys`. Same behaviour, now with tests.

## Contact update reading moved out of the client

How a synced contact is read (which LID/phone pair it names, which name it carries, and under which
addresses that name is filed) is `ContactUpdateFiling` in Core, with tests. Two fixes on the way: a
contact whose name is only spaces now falls back to its push name, and a LID address with stray
whitespace is no longer filed as a phone number.

## Alias filing moved out of the client

Writing an accepted LID/phone pair into the alias table is `AliasPairFiling` in Core. The live
alias path and the usync answer file both ways; the duplicate-row merge keeps a phone address
that already points at a LID. Same behaviour, now one place with tests instead of three hand copies.

## WhatsApp Legacy icon font rebuilt

`WhatsAppLegacyIcons.ttf` is regenerated from new sources in `scripts/icons/whatsapp-legacy/`.
The generator reads ink from alpha only (the red mic was partly dropped), fixes contour winding,
and fits every glyph centred into the same box, so app-bar, composer and search icons share one
size per surface.

## History catch-up progress moved out of the client

Where the paginated history catch-up stands between lots (round, lots without progress, newest
tip seen) and the two "ask again or stop" decisions are `HistoryCatchUpContinuation` in Core.
Same behaviour; the state is now read and updated under one lock instead of from three threads
without one.

## Message history store opens again on Mobile

On release (.NET Native) builds the message history database failed to open on every
start with "duplicate column name: flag_deleted", so no messages were saved or read:
chats showed only their last message and the first sync never finished. The column check
read `PRAGMA table_info` into a private row type whose properties .NET Native strips;
it now adds the column and treats "already exists" as done. The deleted-media flag and
the cached-media list no longer map private row types either.

## No broker handoff during the first sync; chat-open journal

While the first sync after login is still arriving, entered-background and suspending
keep the socket in the app instead of handing it to the broker (`BrokerHandoffHold`).
Opening a chat now writes `chat-open` lines to the diagnostics journal: rows from memory
and SQLite, the total SQLite row count when the chat got none, whether the thin-timeline
history request went out, loads abandoned before rendering, and whether the list preview
had to stand in for an empty timeline.

## On-demand history bookkeeping

What history has been requested from the phone and is still owed — per-chat pages and
the full catch-up — is one Core type (`HistoryOnDemandRegistry`) instead of nine fields
spread over four files. Every read and write now happens under its lock (deleting a
chat, the frugal-budget check and the avatar-fetch deferral used to read or write
outside it), and claiming the full catch-up can no longer be won by two callers at once.

## Chat window trim and duplicate-row merge rules

The open chat's in-memory window (`ActiveChatMessageWindow`) and the dedupe pass's
row merge (`DuplicateChatRowMerge`) are Core rules with tests. Three fixes came with
them: the window picks its newest messages by comparable UTC instead of the raw clock,
so a row read back from SQLite is no longer dropped in favour of an older live one; a
pinned message without an id is no longer kept twice; and a merged LID/phone row takes
the whole preview, including the author line and message id, instead of only the text
and clock.

## App logo

The start tile, splash and boot screen use the isometric mark. Live tiles are
the mark alone, on a transparent background. The previous artwork is kept under
`Assets/LegacyLogo` for a later feature.

## Broker handoff on the socket stack

Suspending hands the live socket to the background task again, now through the new
session: `ConnectionHandler` stops its keep-alive, checkpoints Noise under the send gate
and lets the transport transfer ownership. Resuming reclaims it and replays what the
broker journaled before the session continues. A failed transfer keeps the socket in
the app, and a failed reclaim connects fresh, as before. Not wired: picking up a broker
socket after the app process was terminated; that socket is closed on the next connect
and the server redelivers what the broker read.

## Media fetch off the client

On-demand media downloads fetch the blob through `IEncryptedMediaDownloader` directly
instead of asking the client to reach its socket. The fetch was already plain HTTP, so it
now also works in the window where the client has dropped its socket reference. A voice
note you just sent is prepared for playback by the message façade; the client's copy of
that path is removed. The quiet save of the repaired row still goes through the client.

## List strip from one stored message

Delete, bulk refresh, reconcile and the history tip were each assembling the same
chat-list fields. That assembly is `ChatListStrip` (Core). Whether a typed number
already matches an alias or a stored name is `KnownJidByPhoneDigits`. The download
orchestration and the broker handoff are unchanged: the first still differs per
kind, and `TransferSocketToBrokerAsync` still returns false.

## Message cache behind ChatMessageCache

`MessagesByChat` is a `ChatMessageCache` (Core) instead of a bare dictionary. Which
conversations exist is locked; walking all of them goes through a snapshot, so a loop
may remove the one it is looking at. "Create the list if missing" is `GetOrAdd`, which
also replaces a null entry that used to crash the next insert. The in-memory catch-up
scan no longer needs its retry around a dictionary that changed mid-copy. The lists
inside are unchanged: still edited in place on the UI thread. `IncomingTimeline`,
`AliasLinkedMessageFind` and `AliasDuplicateMessageMove` take the cache.

## Display-name maps lock on their own

The push-name and address-book maps on `ChatStateStore` are `DisplayNameTable` (Core)
instead of bare dictionaries. The address-book reader wrote its names off the UI thread
while the chat list read the same map on it; now every read and write takes the table's
lock and enumeration walks a copy. "Add only if missing" and "move from the old address"
are single calls (`TryAdd`, `Remove`) instead of a check followed by a write.
`MessagesByChat` is the last transitional dictionary.

## Placeholder resend dispatch

The 5-second wait before a resend, the send itself, and the 15-second window for its
answer are `PlaceholderResendDispatch` (Core). It reaches the socket through
`IPlaceholderResendSocket`. The client still decides whether a resend may start at all
(socket up, nothing deferring it).

## Incoming timeline accept

Whether an arriving message is moved from the contact's other address, only upgrades a
bubble that is already there, or is inserted is `IncomingTimeline` (Core). Groups never
look under an alias. The client hands it the message cache, the id index, the alias
chats and the trim.

## Offline replay tips on ChatFacade

Recording a replayed message into its chat's tip, deciding its unread, the 180 ms
throttle and the flush onto the list moved from the incoming pump to `ChatFacade`, through
`OfflineReplayTips` (Core). The client answers what only it knows (open chat, window,
catch-up progress, persist) through `IOfflineReplayHost`.

## Incoming message queue

The two lanes the incoming pump drains (live first, then offline replay), the generation
that retires a stalled drain, the current stage, and the retry-once list for live
messages that time out are one Core type, `IncomingMessageQueue<T>`, under one lock. The
pump still runs the loop, waits on each message and decides when to reset.

## Placeholder resend book

The missing-message ledger now owns each step of a repair: arm the timer, claim it,
record the stanza, expire it, give the try back when the send throws, take a peer-data
answer, mark an ack, and start the per-chat quiet period. `PlaceholderResendAck` reads
the ack node. `PlaceholderResendDeferral` names why a resend waits. `IncomingPumpStall`
says when the pump has sat too long. The pump still waits, sends, and holds the queue.

## Placeholder resend permit

A missing message is asked again only when it is under two tries, nothing is in flight,
and the previous answer has had its wait. That is `PlaceholderResendPermit`.

## Missing-message drain order

The repairs a drain may send are chosen by `MissingMessageLedger`: not in flight, not
already timed, under two tries, a direct chat before a group, then only as many as the
budget allows.

---

## Name lookup addresses

The phone, the LID and the stored alias of either are one set, `NameLookupCandidates`.
Name lookup and the alias-message search both walk it.

## Where an alias message already sits

Finding a message id under one of those addresses is `AliasLinkedMessageFind`. The first
chat in the list that holds it is the one the duplicate move uses.

---

## Offline replay tips — one book

The compact per-chat tips gathered during an offline replay now live in
`OfflineReplaySummaryBook`. Recording a tip and putting it back after a failed
list apply share that book. The 180 ms timer still fires from the incoming pump.

## Alias addresses for one person

Which direct chats to search when a message might already exist under the contact's
other identity is `AliasLinkedDirectChats`. A group address is not one of them.

---

## Alias duplicate bubble — one move

When the same message is held under both addresses of one person, moving it onto the
target chat is `AliasDuplicateMessageMove`. A target that already has the id keeps its
copy. The incoming pump still decides when the two addresses are the same person.

---

## Missing-message ledger — one lock

Placeholder repairs for messages that never arrived now live in `MissingMessageLedger`.
Noting a gap, resolving it, and forgetting a deleted chat share one lock with the resend
they are waiting on. The request to the server still goes out from the incoming pump.

---

## Broken chat picture — cleared by `ContactFacade`

A picture that fails to draw is dropped by `ContactFacade`: the cached file is deleted, the row
is cleared, and a new fetch is asked for at once. The 30-minute backoff is still not applied to
that failure.

---

## Cached chat pictures — filled in by `ContactFacade`

Pictures already on disk are written onto the rows by `ChatAvatarFetch`, on one UI pass
around a disk probe. Startup and the avatar batch both ask `IContactService` for that.

---

## Chat picture fetch — on `ContactFacade`

Fetching a chat picture and writing it on the row, including a group's parent or a sibling with
the same name, left `WhatsAppService`. `ChatAvatarFetch` does that work. Pictures already on
disk are still filled in by the client at startup.

---

## Live image and sticker — on `MessageFacade`

An image or a sticker that arrives on its own is no longer downloaded inside the incoming pump.
`MessageFacade` fetches it, including the embedded thumbnail and a Lottie that cannot be shown.
It waits on the same download gate as a file the user opens.

---

## On-demand media download — on `MessageFacade`

Opening an image, a sticker, a voice note, a video or a document no longer downloads inside
`WhatsAppService`. `MessageFacade` does it. The phone still allows one download at a time and the
desktop three, and a picture that arrives live waits on that same gate.

---

## Playback repair — PNG sibling and playable voice note

Building the PNG a phone can show, and the M4A or WAV a phone can play, left the download methods.
`MediaDerivationService` does that work. The client still writes the new URI onto the message and
saves it. A file that is already a `_display` sibling is still left alone.

---

## Member pictures — on `GroupFacade`

A member picture GET and the stamp onto every matching roster row left `WhatsAppService`.
`GroupFacade` asks through the same usync gate as a 1:1 picture. A confirmed miss is still
remembered, and any transient failure still puts the member back in the queue. The queue itself
stays in `GroupRosterPolicy`.

---

## Group picture fallback — which addresses to try

When a group has no picture of its own, the parent and community addresses to ask now come from
`GroupAvatarFallbackJids`. The fetch stays in the client. The group's own address is still left out,
a bare id is still completed to `@g.us`, and the same address is still asked once.

---

## Group picture — full size on `GroupFacade` (3.2b)

The full-size group picture no longer runs inside `WhatsAppService`. `GroupFacade` fetches it
through `AvatarFetcher` and writes `AvatarHighUrl` on the UI thread. A direct chat still skips
the round trip. `EnsureHighQualityGroupAvatarAsync` left `IWhatsAppService`. Member pictures stay
in the client.

---

## Group listing — on `GroupFacade` (3.2b)

`QueryAllGroupsAsync` and the per-group metadata fallback left `WhatsAppService`. `GroupFacade`
runs both, and `GroupQueryWindow` is the one two-minute reuse window the name refresh and the
background pass share. `QueryAllGroupsAsync` and `QueryUnresolvedGroupMetadataAsync` left
`IWhatsAppService`. The high-quality group picture still forwards to the client.

---

## Group info pane — one roster rule (3.2b)

The member-message match and the groups-in-common lookup in `ChatDetailInfoViewModel` now call
`GroupRosterRules`, the same rule the metadata apply writes memberships with. A missing resolver
still lists and compares the addresses the member already carries. The reader's unused
`IsIdPlaceholder` forward is gone; callers use `GroupIdPlaceholder`.

---

## Group apply — moved to Core, refresh on `GroupFacade` (3.2b)

Putting a w:g2 listing or metadata reply on the chat rows no longer runs inside `WhatsAppService`.
`GroupMetadataApply` (Core) owns the subject cache, the synced label, announce-only, role, member
count and the roster replace-or-merge with its saves, and still applies a whole listing in one UI
pass. `GroupFacade` runs the send-permission refresh itself; `RefreshGroupSendPermissionsAsync`
left `IWhatsAppService`. The reader returns `GroupMetadataSnapshot` (Core). The client port grew
from `IGroupRosterHost` into `IGroupHost`. The query passes stay in the client.

---

## Group roster — rules out, restore on `GroupFacade` (3.2b)

`GroupRosterRules` (Core) owns the roster copy for the store, the rebuild from the store, the
"never over a live roster" check, prior-member matching across LID / PN / phone, and the
groups-in-common person keys. The client's metadata apply calls it. Restoring a persisted roster
onto a group row now runs in `GroupRosterRestore`, built for `GroupFacade`, which reaches the client
only through `IGroupRosterHost` (UI dispatch and member labels).
`EnsureGroupRosterLoadedFromStoreAsync` left `IWhatsAppService`.

---

## Alias keys — one expansion, and a device suffix no longer hides the pair (3.7)

History reads, avatar lookups and contact phone lookup were each rebuilding the same
PN/LID key list that `ChatPinStoreKeys` already owned for pins. They call it now.
`ChatPinStoreKeys` and `JidResolver.TryGetAlias` normalize before asking the table, so a
`:device` address finds the pair stored under the plain one. A pin write does the same
for the row it is updating.

---

## Send — moved to `MessageFacade` (3.4)

Text, image and audio sends no longer run inside `WhatsAppService`. `OutgoingTextSend` and
`OutgoingMediaSend` (Core, built by `MessageFacade`) own the whole flow: the bubble, the retry, the
settled status and the order of the side effects. They reach the timeline caches, the outbox and
the socket through `IOutgoingMessageHost`, which the client implements explicitly. The three send
methods left `IWhatsAppService`; the debug sender goes through `IMessageService`.

---

## Diagnostics, unix time, self push name, and MessageKey alt JID

`DiagnosticJidMask` keeps four characters of a JID in the journal. `UnixTime` and
`DiagnosticUtcTicks` are the two clock conversions the client was doing inline.
`SelfPushNameCapture` rejects a dash and refuses to overwrite a trusted self name except from
app-state. `MessageKeyAltJidScan` reads an undeclared user JID out of MessageKey bytes; turning
the protobuf into bytes stays on the client. `FirstNonBlankText` is the shared fallback pick.

---

## Send path, disconnect text, and replay noise — rules left the client

`OutgoingMessageId` formats the companion id (`3EB0` + hex). `OutgoingSendSettlement` refuses to
overwrite a bubble whose status already moved past pending. `DuplicateChatRowPick` chooses which
PN/LID row a local send repositions, and the first non-blank group name. `FatalStreamCodeText`
reads a close code out of an exception message. `ReplayDiagnosticNoise` recognises the protocol
lines a history replay may drop. A typed `WaConnectionException` is still trusted first, and the
replay suppression switch stays on the client.

---

## Text send retry — the decision left the client (3.4)

`OutgoingTextSendRetry` decides, for one text-send attempt, whether to drop the socket and try
again. Two attempts; the second gets a shorter connect budget; a refusal stops immediately and
keeps the connection. The loop, the diagnostics and the socket still live on the client.

---

## Usync contact resolution — moved to `ContactFacade` (3.6)

`ContactUsyncResolver` (built by `ContactFacade`) owns the usync pass end to end: number selection,
`IUsyncGate`, the session, `ResolveContactNamesUseCase` and the per-contact apply plan. The
number-search fallback moved with it. `IWhatsAppService.ResolveContactsAsync` and
`SearchContactAsync` are removed; the client keeps narrow façade-only primitives for the alias, name
and avatar writes.

---

## Usync contact apply — the decision left the client (3.6)

`ResolvedContactApplyPlan` decides what one usync answer may change: file the alias, merge the two
chats only the first time that LID is seen, store the push name, and fetch an avatar only for a
listed chat that has none. The writes still run on the client, because the alias table, name cache
and auth state have not moved.

---

## Contact lookup — one usync path (3.6)

`ResolveContactsAsync` kept a hand-built usync query behind the `ResolveContactNamesUseCase` path. It
could only run on a disconnected session, through that session, so it always failed; it is removed
along with `allowBatchFallback` and `IWhatsAppSocket.QueryUsyncAsync`. Numbers for the live query now
come from `ContactLookupNumber` (brackets and dots stripped, device suffix cut), and a LID with no
known phone pair is skipped (`UnmappedLid`) instead of being queried as a fake number.

---

## FULL_HISTORY catch-up — ACK-only loops + debug controls

Catch-up idle lots treated `ack-accepted` and `banner-begin` as progress signals, so
`stagnant` never rose and adjacent FULL_HISTORY kept firing forever when the phone only ACKed.
Those notes still refresh the idle clock; only sqlite/offline/tip work bumps lot progress.

Diagnostics dialog: copy-to-clipboard (copy glyph) + **Request Full History On-demand**.
Debug view: same history button (`IHistoryService.RequestFullHistoryOnDemandAsync`, force clears a stuck gate).

---

## Chat-list pins still missing after resync — protocol path fixed

Baileys returns pins from **two** places: app-state `pin_v1` / `pinAction` (timestamp|null on
`chats.update`) and optional `Conversation.pinned` on history. Unison already decoded both, but:

1. After a local conversation wipe, LT-hash was already current so `regular_low` mutations
   (including every `pin_v1`) were **not re-reported** — force snapshot + `reportAllMutations`.
2. Pin was written under one JID while the list row used the PN/LID sibling — dual-write +
   alias fallback (`ChatPinStoreKeys`).
3. History skipped Conversations with pin/mute but no listable tip — flags now reach ChatStore.

---

## Pin ≠ Favourites — undo bad alias

During the pin protocol fix, `ChatItem.IsFavorite` was briefly aliased to `IsChatPinned` so the
Favorites filter would show pins. That is wrong: pin is `pinAction` / `Conversation.pinned` (icon +
top of list); Favourites is `favoritesAction` (~500 contacts) with no store/UI yet. `IsFavorite`
is a stub again (`false`). List pin UI and sort keep using `IsChatPinned` only.

---

## Status viewer — black screen / stuck at 0 progress (Baileys-aligned)

Compared with Baileys rc14: Status media is the same `imageMessage` / `videoMessage` envelope as
chat (`status@broadcast` + participant). List rows only need author + time; opening needs keys.

Fixes:

- **`HistoryStatusStore` upsert** merges media fields so a later history chunk without keys cannot
  wipe `mediaKey` / `directPath` / materialized thumbs (`HistoryStatusMediaMerge`).
- **`StatusFacade.EnsureMediaAsync`** persists a successful full-media URI and falls back to poster /
  thumb when download fails (Baileys also shows media from the same envelope fields).
- **Viewer** never waits forever for `NaturalDuration` when proto `seconds` is 0; thumb URIs for
  video render as images (`StatusMediaDisplay`); `MediaOpened` without a timespan still advances.

---

## Protocol pins still missing after mute fix — timestamp 0 = unpin

Baileys emits `pinned: timestamp` when `pinAction.pinned` is true, else `null`. Our processor wrote
`Pinned = timestamp` and the host decided pin with `Pinned > 0`. Protobuf leaves
`SyncActionValue.timestamp` at **0** when absent, so a real pin collapsed to unpin and never set
`IsChatPinned`. `AppliesPin` + fallback timestamp (like the legacy path) fix that.

**Not Favourites.** Chat-list pin (`pinAction` / `Conversation.pinned` → `IsChatPinned`, pin icon +
top of list) is unrelated to WhatsApp Favourites (`favoritesAction`, ~500 contacts). Favourites
have no store/UI yet; `IsFavorite` stays a stub (`false`). Do not alias Favourites to pin.

---

## Pin / mute vs Baileys 7.0.0-rc14 (protocol)

Compared with rc14 `processSyncAction` (`chat-utils.ts`):

- **Unmute** must be `muteEndTime: null`. We emitted `0`, and `ChatMuteHelper` treats `0` as
  forever — so an unmute from app-state looked permanently muted.
- **Mute deadlines** on the wire are usually milliseconds; `ChatItem.MutedUntil` is unix seconds.
  History already converted; app-state did not — mid-sync mutes looked eternal.
- **Pin sort keys** mix `Conversation.pinned` (seconds) with `SyncActionValue.timestamp` (ms);
  normalize to seconds so order does not prefer the wrong unit.

`SyncActionProcessor` now sets `AppliesMute` and null for unmute; the host maps through
`AppStateMuteMapping` / `AppStatePinMapping`.

---

## Pin / mute still wiped mid-sync — mute-only cache stub

The earlier write-merge fix was necessary but not sufficient. `RememberMutedUntil` (and any
single-field remember) created a cache row whose *other* fields defaulted to off. `ApplyTo` then
treated `IsChatPinned = false` as an answer and cleared chat-list pins that history or app-state had
already put on the row. Warming the store from SQLite could also overwrite a pin still only in the
cache.

`ChatLocalState` now tracks which fields are known; `ChatLocalStateApply` only assigns those.
Warm merges unknown fields from disk and leaves known cache flags alone. PN/LID dedupe carries mute
as well as pin, and the alias fallback no longer stops at a mute-only stub for the exact JID.

---

## Pin / mute dropped from the list during a sync — found and fixed

Two independent causes, one symptom.

**The store was undoing its own per-field promise.** `ChatStore.WriteAsync` read the row, awaited
SQLite, then put that copy back into the cache — and `InsertOrReplace` rewrites every column from
it. Pin and mute arrive from two senders that overlap for the whole of a sync (app-state patches and
the history `Conversation`), so whatever the other one remembered inside that await was erased, in
the cache `ApplyTo` reads *and* in the durable row. The merge now happens next to the INSERT, on
whatever the cache currently holds: `ChatLocalStateCache` (Core, 11 tests) owns that half of the
store, and a disk read can no longer seed over a newer remembered flag.

**A pin arriving mid-sync could not move its row.** The batch release loop only appends, and the
debounced `RefreshVisibleChats` is suppressed while batching or in safe mode, so a conversation
pinned from app-state stayed wherever its tip had put it until the sync ended. Order-bearing
property changes (`ChatListReorderTrigger`: pin, pinned timestamp, status) now mark the visible
order stale, and the release tick re-sorts in place — as does batch completion, which safe mode can
outlive.

---

## Pure rules lifted out of WhatsAppService (phase-3 nibble)

Safe extract loop continued: unit tests that pin today’s behaviour, then a Core helper, then a
one-line forward from the client / façade. New helpers include `HistoryCatchUpContinueDecision`,
`HistoryFreshnessStaleDecision`, `AutomaticPlaceholderRecoveryTrigger`, `ExplicitLogoutStreamCode`,
`ListEnrichmentPhase`, `UserJidShape`, `HistoryOnDemandSyncType`, `GroupAvatarFallbackDecision`,
`RelinkDisconnectReason`, `WebPCacheUri`, `WebMessageStatusMap`, `LegacyGroupAvatarMissReason`,
`ReceiptTypeStatusMap`, and `AvatarBatchProgressRaise`. No product behaviour change
intended — orchestration stays where it was.

---

## FULL_HISTORY catch-up pagination stopped after one bounce

SQLite quiet finalize (`sqlite-finalized`, ~900 ms after a Full lot) was clearing the
in-flight `FULL_HISTORY` request and ending the catch-up banner. The idle watchdog then
exited with `request-cleared` and never called `DecideCatchUpAfterIdleBatch`, so adjacent
pages never ran. Quiet lots during an active catch-up now hand off to that continue path
(banner stays up) instead of treating the first lot as finished.

---

## Group author strip survives restart + no group-title fallback

`HistoryChatPreviewStore` now treats author/sender/participant changes as strip
updates and writes those columns on same-tip upserts (projection persist used to
be a no-op on disk). Live tip apply no longer blanks a resolved `LastMessageAuthor`
with an empty prefix. Group subject is rejected as a sender label (legacy sync
fallback) in projection, live apply, and `ComposeAuthor`.

---

## Pin/mute survive history tip refresh + live list order

History tip updates no longer call `IChatStore.ApplyTo` before pin/mute land in the cache
(that was clearing `IsChatPinned` / `MutedUntil` while chunks kept arriving).
`RememberChatPinned` / `RememberMutedUntil` stage the cache immediately; live tip refresh and
reconcile use `ChatDisplayOrder.Reposition` / `SortInPlace` instead of `Move(0)` / tip-time-only
sort so pinned rows stay on top. Visible move-to-match uses pin-aware order.

---

## MeaningfulChatLabel + SelfIdentityHealingDecision (3.6 rules)

`MeaningfulChatLabel` unifies UWP `IsMeaningfulChatLabel` with the weaker history
stand-in (masked phone / phone echo / group id). `GroupIdPlaceholder` owns the group-id
test; `GroupMetadataReader.IsIdPlaceholder` forwards. `SelfIdentityHealingDecision`
collapses the duplicated usync heal/purge branches (modern contact path + legacy IQ).

---

## Revoke + preview refresh on façades (3.10 apply)

`IMessageService.ApplyIncomingRevocationAsync` owns inbound revoke apply (tombstone via
`MessageRevocationContent`, persist, active-chat notify). `IMessageService.ApplyIncomingPinInChatAsync`
owns inbound pin/unpin apply. `IChatService.RefreshChatPreviewAsync` owns single-tip strip refresh;
bulk re-tip / in-memory reconcile forward through the chat façade while `MessagesByChat` remains on
the host. Pump keeps queue/dispatch and offline summary record.

---

## Offline list apply + timeline accept on façades (3.10 apply)

`ChatFacade.ApplyOfflineReplayChatSummariesAsync` reuses the live strip path with recorded
`UnreadDelta` (never re-asks IncomingAttention). `IMessageService.AcceptIncomingTimeline` owns
insert/same-chat enrich/alias detect; `QueueIncomingPersist` forwards the debounced persist batch.
Alias consolidate store/dedupe side-effects stay pump-orchestrated.

---

## Live list apply moved to ChatFacade (3.10 apply)

`IChatService.ApplyLiveIncomingChatListAsync` owns create-row, strip tip (`LiveChatPreviewApplier`),
reposition, unread bump and total-unread for toast. Pump still inserts into `MessagesByChat` and
queues persist. Transitional client helpers: `GetChatRowsForCanonicalJid`, `RequestChatListDedup`,
`RequestAliasChatMerge`.

---

## Live incoming notify moved to MessageFacade (3.10 apply)

Toast / badge / tile for live inbound messages go through `IMessageService.NotifyLiveIncoming`.
`IncomingLiveNotifyGate` skips from-me; mute comes from `IChatStore`. `AttachNotificationService` is
gone from `WhatsAppService` — the façade owns `INotificationService` directly. List preview / unread
insert still run in the pump.

---

## IncomingPump rules extraction closed (3.10)

`IncomingLiveDirectChatRouting` took the last pure live-DM bucket decision (self-chat, from-me
recipient/peer hints, from/sender LID, fallbacks). Pure rules from the pump are in Core; apply
orchestration (row, unread, toast, persist) stays until façades own it. `.Connection.cs` awaits
phase 4 — no further rule slices there.

---

## Incoming empty-content, status author, self-chat collapse left WhatsAppService (3.10)

`IncomingEmptyContentSkip` (ledger clear on empty render), `IncomingLiveStatusAuthor`, and
`IncomingSelfChatCollapseGate` are Core decisions. The pump still logs, reports status, and queues
the transient-chat merge.

---

## Incoming pump early exits and media hydrate plans left WhatsAppService (3.10)

Four more Core rules: `IncomingMediaHydrationPlan` (offline/live sticker+image arms),
`IncomingPushNameTarget` (who receives the push name), `IncomingEnvelopeAliasHints` (PN/LID pairs
before usync), and `IncomingEnvelopeDisposition` (session/status/revoke/pin exits). The pump still
queues and registers; only the decisions moved.

---

## Incoming pump always builds ChatMessage through MessageFacade (3.10)

The temporary hand-built `ChatMessage` path (missing media flags) is gone. Snapshots come from
`IncomingChatMessageSnapshot.FromRender`; a missing façade attachment fails closed. Placeholder
resend priority is `MissingMessagePriority` in Core.

---

## Offline replay tip merge left WhatsAppService (3.10)

`OfflineReplayChatSummary` and the record/rollback tip rules are `OfflineReplaySummaryMerge` in
Core. Unread still accumulates when the tip is older; a failed UI apply restores every tip field
including the group author prefix (the catch used to leave it behind).

---

## Incoming media metadata left WhatsAppService (3.10)

Proto → `ChatMessage` media fields (keys, mime, URL, caption, PTT) live in `IncomingMediaMetadata`.
The pump applies them in one call from `MessageRenderInfo`; hydrate still uses the typed helpers.
Incoming toasts go through attached `INotificationService` instead of only `NotificationService.Instance`.

---

## Live chat-list strip apply left WhatsAppService (3.10)

`ApplyChatPreviewIfNewer` and `ResolvePreviewKind` are now `LiveChatPreviewApplier` in Core — the
same shape as the history preview applier. The client still decides *when* to update the strip; only
the write (staleness, body, author, kind, ticks) moved, under nine tests.

---

## Group list strip kept LID digits after history sync

History push names land under the phone JID while group envelopes often name the sender by LID.
`BuildPushNameMap` now mirrors names across the chunk's LID↔PN pairs, so the preview strip can
resolve "Ana" instead of bare digits. People upsert and the in-memory push-name map do the same
mirror, and when a LID/PN alias arrives later the author projection is nudged via
`NotifyDisplayNamesChanged` instead of waiting until the group is opened.

---

## Group message keys disagreed on casing; hydrate failures were silent

`MessageIdIndex` already keyed chat JIDs with `OrdinalIgnoreCase`. `ChatStateStore.MessagesByChat`
(and the push-name / address-book maps) used `Ordinal`, and `FindChat` compared with `Ordinal`
too — so a mixed-case `@g.us` that `JidHelper.Normalize` leaves alone could be "already seen" in
the index while missing from the message list. Those maps and `FindChat` now match the index.
`JidHelper` itself is unchanged; lowercasing group servers is still a separate identity change.

Image and sticker hydrate tasks that run beside the incoming pump were started with `_ =` and
any throw left the bubble without media and no log. They now go through `ObserveIncomingWork`,
which records the failure under the messages diagnostics channel.

---

## Offline unread counted twice and disagreed with live

The offline summary recorded an unread delta under `IncomingAttention`, then the apply pass asked
attention again — with `isFromMe` hard-coded to false. Opening or closing the chat between drain and
apply dropped counts the live path would have kept. Apply now trusts the delta decided at record.

Image hydration during offline replay also matched live: closed conversations no longer wait until
opened to start downloading a picture that stickers already fetched.

`IncomingSenderResolver` and `PushNameAcceptDecision` took the two name decisions out of the pump
so live and offline cannot answer "who wrote this" or "may this push name enter the map" differently.

---

## Offline duplicate fast-path dropped upgrades the live path kept

Three follow-ups from the same pump scan that found the blank group author.

A second delivery of a message we already have can still carry a participant JID or a sender
name the first delivery lacked. The full duplicate path applied those; the offline fast-path
only cleared the missing-message ledger and returned — so a reconnect that re-delivered the
batch never filled the blanks. Both paths now go through `DuplicateArrivalEnrichment`.

An unrecognised / empty payload that arrived as a placeholder recovery also returned without
clearing that ledger, so the resend drain kept asking for a message that would never draw.

And `GetTotalUnreadCount` walked the UI-bound `Chats` collection from the pump's `Task.Run`
thread; on failure it returned 0, so the toast badge could claim nothing was unread right after
a message had just been counted.

---

## Offline replay wiped the group author strip

The live path computes `listAuthorPrefix` and passes it into `ApplyChatPreviewIfNewer`. The offline
replay summary path recorded the body and forgot the author, so every reconnect wrote
`LastMessageAuthor = ""` over whatever the list already showed — groups lost "Nome: …" until the
next live message. The same hole was in the alias-duplicate refresh.

The summary now carries the prefix. The live path also started passing `ParticipantJid` into
`FormatListAuthorPrefix`, so a message without a push name still has the short LID/phone fallback
instead of a blank strip.

---

## Pin and mute from history sync never reached the list

`Conversation` carries `Pinned` and `MuteEndTime`. The preview builder read the subject, the unread
count and the archived bit, and left those two on the floor. App-state can bring the same facts
later, but on a fresh link the history chunk is what we have — and a pinned chat whose tip had
already landed on the list was skipped entirely by the delta gate, so the icon never appeared even
in memory.

Both flags now travel on `HistoryChatPreview`, apply through the same `AppStateChatMutation` the
live path uses, and write into `ChatStore` so they survive the next launch. Mute deadlines that
arrive in milliseconds are converted to unix seconds before storage; without that conversion a
timed mute looked permanent.

The same hydrate path was also overwriting a resolved contact name with the bare phone number the
sync uses as a fallback, and replacing a group author strip `ChatAuthorProjection` had already
named with a bare LID. Both now refuse to downgrade.

---

## A toast for a poll that was nowhere in the app

Found by comparing `MessageRenderReader` against `BackgroundMessagePreviewEngine`, which cannot
reference Core and so carries its own reading of an envelope — and turned out to be the more
complete of the two.

Polls come in three proto fields, `PollCreationMessage` and `V2` and `V3`, and a poll sent by a
current WhatsApp arrives as V3. Core read only V1. So a poll received today fell off the end of the
cascade as an unknown type and was never drawn anywhere: not live, not after a sync. The background
task reads all three, so it still raised the notification — the user got a toast and then found
nothing in the conversation it pointed at.

Same shape, smaller blast radius, for `LiveLocationMessage` and `ContactsArrayMessage`: known to the
background reader, unknown to Core, so sharing live location or a batch of contact cards produced
the same silence.

One divergence is left on purpose. For an envelope neither side recognises, the background reader
falls back to `[Message]` and Core draws nothing; which of the two is right is a product call and
is not made here.

---

## Polls, shared contacts and locations disappeared from the conversation after a sync

Not blank — gone. The same short classification behind the quote bug turned out to sit in a much
worse place as well: `TryGetListableContent`, the gate that decides whether a message from a history
sync becomes a row in the conversation at all, and whether it can be the line the chat list shows.

It asked `ExtractContent`, which knows plain text and the four media kinds. A poll, a shared
contact, a location or a call log came back as empty text of kind `Text`, `HasRenderableContent`
said there was nothing to draw, and the message was dropped: no timeline row
(`HistoryMessageBuilder` returned null) and not even a candidate for the preview
(`FindNewestListable` skipped past it). So sending a location left the chat list still showing
whatever was said before it, and after a reinstall or a resync the location itself was not in the
conversation either. Live, all four showed normally — they were there until the next sync.

Both paths now classify through `MessageRenderReader`. The label these carry is still the raw
`[Poll] …` / `[Contact] …` / `[Location]` the live path has always shown, in English regardless of
app language; giving them proper `ChatPreviewKind` values with localized labels is worth doing and
is not done here.

The same comparison settled a document sent with a caption, where the two paths disagreed about
what to show: the sync used the caption, live used the file name. The caption is what the sender
wrote, so that is what both use now, falling back to the file name when nothing was written.

---

## Quoting a poll, a contact or a location came back blank after a sync

History sync read quotes through `HistorySyncContentFilter.ExtractContent`, which knows plain text
and the four media kinds and nothing else. A quoted poll, contact, location or call log fell through
it as empty text of kind `Text`, so the strip on the bubble drew nothing at all. The live path, on
the same quote, showed its label — which of the two you saw depended on whether the message arrived
while the app happened to be open.

Both paths now read through `QuotedContext`, so a quote means the same thing however it got here.

---

## Quotes arriving live were stored truncated at 50 characters

Reading the context info moved to `QuotedContext` in Core, and putting the live path beside the
history-sync one showed they did not agree.

The live path normalized the quote with `ChatPreviewNormalizer.Normalize`, which collapses to a
single line and caps at 50 characters — the helper says on that method not to use it on text that
gets persisted. But this text is persisted, as `HistoryMessage.QuotedBody`, and the strip that draws
it normalizes again anyway (`ChatMessageViewModel.QuotedStripText`). So the cap changed nothing on
screen and stored a shortened quote for good, while the same quote arriving through history sync
was stored whole.

It now uses `NormalizeBody`, like the sync path. The one-line cap stays where it belongs, in the
strip that draws it.

---

## Panels and overlays that kept listening after they left the screen

A sweep of the view code-behind for subscriptions with no matching release, since the views are
transient and most of what they subscribe to is not.

Five info controls (`ChatDetailInfoControl`, `ChatDetailUserInfoControl`,
`ChatDetailGroupInfoControl`, `ChatDetailGroupMemberInfoControl`,
`ChatDetailGroupMemberInfoPane`) hooked `ChatDetailInfoViewModel.PropertyChanged` and only
unhooked when the `DependencyProperty` swapped — never at unload. Closing the pane or leaving the
conversation left a handler pointing at a visual tree that went on laying itself out.

`ImageViewerView` unsubscribed at unload but kept the view model, and the full-screen bitmap it
holds, which is the app's memory peak. Its sibling `VideoViewerView` already released everything
through the setter; the image path now does the same, and picked up the `ReferenceEquals` guard it
was missing, so re-assigning the same view model no longer reloads the image and drops the zoom.

`ChatDetailView` also never released the `LayoutStates` visual state group it hooks on load, and
`ChatListView.ViewModel_OpenChatRequested` — raised by the view model rather than by XAML — waits up
to a quarter second before writing to the list, by which time the view can be gone.

---

## Every conversation with a voice note left a media player behind

`ChatDetailView` creates a `MediaPlayer` on the first voice note and subscribes to four of its
events. Leaving the conversation paused it and cleared the source, and that was all: no
unsubscribe, no `SetMediaPlayer(null)`, no `Dispose`, and the field kept pointing at it.

Its `CommandManager` and transport controls keep it registered with the system, and those four
handlers keep the page alive through it, so each player held a whole `ChatDetailView` — with its
message list — past navigation. On a phone this reads as the app getting heavier the more
conversations you open, until the OS kills it, with the lock-screen controls still driving the
oldest player.

Release is now separate from stop, because stopping also happens when a video takes over and the
next voice note reuses the instance. `VideoViewerView` already did this correctly; the audio path
now mirrors it.

The `MediaEnded` and `MediaFailed` handlers also ran unguarded, while their two siblings in the same
file were wrapped. These callbacks arrive on a Media Foundation thread where nothing above catches
what escapes, so an exception ended the process — on the failure path, precisely when something had
already gone wrong.

---

## Sending in groups could unlink the device

A `LocalSettings` value stops at 8192 bytes and throws past it, and `AuthStore` kept the whole
`AuthState` in one. The keys are about a kilobyte, but the same value carried `SenderKeyMemory` —
per group, every participant device that already holds our sender key. A 50-member group is around
2 KB, so a few active groups reached the ceiling.

The write that overflowed it was the group send: relaying emits `CredsUpdate`, which saves the
credentials. From the first throw they stopped being saved at all, and because a load that fails
returns null, the next cold start read that as "never paired" and built a fresh state over the top.
The account unlinked itself, and the only trace was a `Debug.WriteLine` that release builds do not
have.

The memory moved to its own file, written after the credentials and allowed to fail quietly — it is
a cache, and losing it costs one re-send of the sender key. Installs written before the split are
migrated on the next load.

The load path now separates "no account saved" from "an account is saved and I could not read it".
In the second case it refuses to write an unregistered state over the stored one, so a read that
fails costs a session rather than the device link. A pairing the user actually completes is
registered, and still replaces what is there.

---

## A failed connection attempt left its socket open behind it

`ConnectAsync` subscribes to the transport and then opens it, sends the client hello and waits for
the handshake. Any failure after that point — a handshake timeout, a rejected payload, a parse error
— propagated straight out, which is the one thing it could not do: the socket was already open and
those two handlers were still attached.

The host reads that exception as "connect failed" and builds a new session, so the abandoned one
stays behind holding a live connection that nobody will ever close, still receiving frames. On a
phone reconnecting across a patchy network this accumulates, and the symptom is not an error message
but the app getting slower and heavier the longer it stays on.

Every exit from the connect path now goes through the existing close, which unsubscribes, fails the
pending waiters and closes the transport. It was already idempotent, so the transport dropping
underneath us on the way out is not a second close.

---

## Deleting a conversation left it asking the server for its messages

A message that fails to decrypt is remembered so the app can ask the account to send it again. That
register was cleaned up in two places — deleting a chat, and merging a conversation onto its
canonical address — and both did it by removing the key inline, on the UI thread, while the incoming
pump reads and writes the same dictionary from a background thread under a lock those two did not
take. A plain dictionary mutated from two threads at once fails rarely and never in the same place
twice.

They also dropped the pending entries without cancelling the resends already scheduled for them, so
a timer stayed alive to ask the server for a message belonging to a conversation the user had just
deleted.

Both now go through one path that takes the lock, cancels the scheduled work, and forgets the
in-flight request ids along with it.

---

## A message that arrived with the app minimised was announced but never counted

The toast fired and the conversation showed nothing new. Dismiss the toast, or miss it, and the
message was gone as far as the list was concerned — no badge on the row, no count on the tile.

Two lines a few dozen apart decided this, and they were answering the same question differently.
The badge asked whether the conversation was the one open in the detail view. The toast asked
whether it was open *and* the window was visible. Nothing closes the open conversation when the app
goes to the background, so with a chat open and the app minimised the first said "the user is
looking at this, do not count it" while the second said "they cannot see it, tell them". Each line
is defensible on its own, which is why this survived: you have to read both together to see that a
message can fall through the gap between them.

It is one decision now — `IncomingAttention` (11 tests) — returning both answers from one reading of
"is the user actually looking at this". The test that matters is the invariant rather than the
cases: unless the message is already on screen, it is both counted and announced. Doing neither is
how one goes missing.

The same rule had two more copies in the offline replay path, with the same omission, and they are
worth more than they look: a replay runs when the app reconnects, which is precisely when it tends
to be in the background with a conversation still open behind it.

---

## Muting a chat from the info panel deleted its pin

Pinned and muted conversations came back from a sync with their icons gone. The preview table was
the obvious suspect and is innocent — it has no pin or mute columns at all. Those live in a separate
table, and the damage was in how it was written.

Every caller wrote the whole row: status, tile pin, chat pin and mute together. That means each one
needed a current copy of the three fields it was not changing, and the list view read them first
while the chat detail and info panel did not. So muting a conversation from the info panel stored
"not pinned" over a real pin. Nothing looked wrong at the time; the pin was gone from disk, and the
next read restored the absence exactly as it found it.

Writes now name one field each, through the read-modify-write that was already there. App-state
writes only what the mutation actually mentioned, which is what it already did in memory.

A second cause sat next to it: warming the store cleared the cache before refilling it from disk, and
the read path consults the cache only. Anything hydrated inside that window was told nothing was
stored — and since two different callers warm the store, the window opened more than once per launch,
including during a sync, which is the moment the list is being rebuilt. The cache is filled first now
and stale entries dropped afterwards.

The read rule moved to `ChatLocalStateApply` (10 tests) and pins the distinction the old code made by
accident: nothing stored says nothing about pin or mute, because either can arrive before a row
exists — but it does say "no tile", because a tile is on the Start screen or it is not.

---

## Searching for a contact with brackets in the number found nobody

The new-chat box takes whatever the user types and hands it, near enough untouched, to the contact
lookup: `'+'`, spaces and hyphens were stripped, and nothing else was. A number written the way most
people write one — `(11) 99999-9999` — therefore reached the server as `+(11)999999999`.

The failure is quiet in the worst way. The query is well formed, the server answers honestly that no
such account exists, and the user is told the number is not on WhatsApp. Nothing in the app is aware
that it asked the wrong question. The same digits pasted without brackets work, which makes it look
like the contact's problem rather than ours.

`PhoneNumberHelper` next door already read numbers properly, so this was a rule written twice where
only one copy was right. `ContactLookupNumber` (Core, 20 tests) is now the single answer to "what
number do we ask about", covering both callers — the search box and the background name refresh —
and returning *why* an address was skipped instead of a bare null, so the log says `SelfAccount` or
`NotDirectChat` rather than leaving the reason to be guessed.

One ordering detail is pinned by a test because it is easy to write backwards: the device suffix is
cut before the digits are read. Taken the other way round, `5511988887777:12` folds into
`551198888777712` — a well-formed query about nobody, i.e. the same silent failure in a new place.

Two behaviour changes fall out of the merge. Searching for your own number no longer goes to the
server (it still matches locally); and a number typed with a `00` international prefix now has it
dropped, which is what the rest of the app already did.

---

## A participant who deleted their photo went on showing it forever

`ChatAvatarOutcome` (phase 3.1c) records how a picture lookup ended, and the whole reason it exists is
that "has no photo" and "could not reach it" look identical on screen while meaning opposite things
about whether to ask again. Group participants had their own copy of those rules, and it differed on
exactly that outcome: a confirmed miss stamped the answer but kept the old url.

That is not cosmetic, because `GroupMember.NeedsAvatarLookup` returns false as soon as there is a url.
So the picture a participant deliberately deleted stayed on screen, and the one mechanism that would
have revisited it was switched off by the very field that should have been cleared. The model's own
documentation states the intended contract — *"Empty AvatarUrl plus this stamp means 'asked, nobody has
a picture'"* — which the applier never produced once a photo had been cached.

Rather than fix the copy, the two were merged. `IAvatarSubject` names the four fields as the group they
are, `ChatItem` and `GroupMember` both carry it, and `ChatAvatarOutcome` now serves both. The same
person seen from the chat list and from a group roster can no longer disagree about whether they have a
picture.

---

## `AliasPairPolicy` — the identity guard, which existed twice and did not agree

The alias table is what decides that two addresses are the same person, so a wrong entry there does not
produce a wrong label — it merges two conversations. The guard against the worst version of that (a pair
filing some contact under the user's own identity, after which every message from that contact lands in
the self chat) was written in two places: the live path in `TryRecordAliasMapping`, and
`IsSelfPoisoningAliasPair`, added later for the startup restore after a stored bad pair was found coming
back on every launch.

The two did not agree, and the difference is a false positive in the newer one. Both allow the one
legitimate pair that reaches the guard — the user's own LID and phone address pointing at each other —
by looking for the reverse entry already in the table. The live path reduces a dotted LID carried on the
phone domain (`123.45@s.whatsapp.net`) to the plain `123@lid` the table files it under before comparing.
The restore path compared the dotted form as it stood, so it never matched, and discarded the user's own
legitimate alias on every launch that had one stored that way.

Both now call `AliasPairPolicy`. The pair-shape check moved with it: a LID-like address sitting on the
phone domain is still a LID and cannot stand on the phone side, or the canonicalization that depends on
the phone address being canonical is inverted.

Testing the unified rule then found the same bug surviving on the other end of that comparison: only the
argument was being reduced, never the value read back from the table. Since the dotted form is accepted
on the LID side of a pair, it is also what can have been stored — so a legitimate self alias written
that way was still discarded on every launch. Both sides are reduced now.

**The guard became a gate.** Four places wrote straight into `JidAlias[...]` without consulting it — two
in the usync path and two in `WhatsAppService.cs` — which is the most likely route by which a poisoned
pair reached disk in the first place. Closing that is worth more than any refinement of the check that
runs afterwards, so it was closed first.

What kept those callers out of the policy was that none of them knows which side of the pair is the LID:
a usync answer, a contact record and two chat rows found to be the same person all arrive unordered.
Leaving each caller to work it out is how four of them ended up not doing it at all. `TryAcceptPair`
determines the orientation and answers in one call. Each caller keeps its own local condition — the row
merge still merges the rows and withholds only the alias; the mapped-LID path still only fires the first
time it sees an address.

### The same media forwarded five times was downloaded five times

Two halves, and only naming them both makes the fix true.

The cached file is named after the content hash — image, video and document already were; audio used
the message id, so five forwards of one voice note wrote five identical files to eMMC. That is now
uniform.

Naming alone changes nothing about the network, though, because the file name is chosen *after* the
download. The only cache check was `message.ImageUri` and its siblings — a per-row field, which a
forwarded copy has empty, being a different message describing byte-identical media. So every copy
was fetched again. There is now a lookup on disk before the download: named by content hash, the
answer is yes for every forward after the first.

Media the server does not address by content hash falls back to the message id, and the lookup
correctly finds nothing. For images the extension has to be guessed from the declared mime, since the
real one is read from bytes we have not fetched; a wrong guess misses the cache and downloads, which
is the safe direction for it to fail.

One guard came with it: `TryGetUriAsync` now rejects a zero-byte file. Existing is not the same as
usable, and a write interrupted by suspension — routine on Mobile — would otherwise be served forever.

The four `Ensure*AvailableAsync` routines each read the message's media fields by hand at the top,
which is how the copies drifted apart in the first place. That reading is now `MediaDownloadPlan` in
Core — url, direct path, key, expected hash, cache file base, mime — with 13 tests, including one that
pins the audio naming against exactly this regression.

What deliberately stayed behind is the part that genuinely differs per kind: whether a missing key is
fatal (a sticker marks itself failed and stays quiet; a video raises), what to do with the bytes, and
when to write the row.

### A second tap on the same video left the row without a thumbnail

`EnsureVideoAvailableAsync` checks the cache twice — once before taking the download lock and once
after waiting on it — and the two checks did not agree. The first built the poster if the row lacked
one; the second returned the URI bare. So of two taps on the same uncached video, whichever lost the
race came back with no thumbnail. Both now take the same path.

### Five error messages reached the user as garbled text

"A chave do áudio não está disponível" was stored in the source as "A chave do Ã¡udio nÃ£o estÃ¡
disponÃ­vel", and that is what the user read when a media download failed without a key. The same for
image, video, document, and "Falha ao guardar o vídeo".

The cause was a round trip: the files were written as UTF-8, read back as CP1252, and written as UTF-8
again. That is not the same as Latin-1, and the difference is exactly where punctuation lives — an em
dash is `E2 80 94`, and CP1252 reads `80` as a euro sign. So a repair through Latin-1 fixes the accents
and leaves every dash and arrow unrecoverable. Undone through CP1252 instead, repeated until it
converged, applied only to runs that decode as valid UTF-8 and never to a whole file.

Eighteen files were affected; most of the damage was in comments, where `—`, `→`, `↔` and the `──` rules
in `NewChatDialogViewModel` had turned into noise. The script is kept at `tools/fix-mojibake.ps1`.

### The connection dropped when a message and the keep-alive ping went out together

Each Noise frame carries the nonce it was encrypted with, and the counter advances per frame. The
send path encrypted *outside* the gate that serialises writes and only took the gate afterwards — the
comment right beneath it saying "Noise counters and framing are order-sensitive, so writes are
serialised" described an invariant the code did not keep. Two callers could encrypt as N and N+1 and
then cross the gate in the other order; the server fails to authenticate the frame it did not expect
and closes the socket. The keep-alive ping runs on a timer, so it meets a user's message eventually.
Encoding now happens inside the gate. `EncodeFrame` also takes the state lock that every other member
of `NoiseHandler` takes — without it, two callers could both prepend the intro header, or neither.

### A malformed length from the server could ask us to allocate two gigabytes

`BINARY_32` read a 32-bit length and cast it to `int` before checking it. Any length with the high bit
set became negative, and `CanRead` tested `position + length <= data.Length` — a sum that overflows to
negative for lengths near `int.MaxValue`. Both cases passed the guard and reached `new byte[length]`:
an overflow exception, or an attempt to allocate whatever the server named. On a 512 MB phone that is
the process being killed rather than a clean disconnect. The length now stays unsigned until it has
been checked, and the guard asks how much is left instead of where the read would end.

### A 255-digit attribute would have shifted the rest of the node

The packed-string length byte is seven bits of count and one of flag. The encoder accepted strings up
to 255 characters, whose packed length is 128 — the arithmetic set the flag bit that is supposed to
mean "odd length", the decoder read a count of zero, and 128 bytes were left orphaned in the stream.
The correct bound was already defined in this repo and never used: `PACKED_MAX`. Anything longer
encodes fine as a plain binary string.

### A self-test that tested nothing, on the critical send path

`VerifyDecryption` ran on every `pkmsg` send, hand-rolled a protobuf parser with no bounds checks, and
then never compared the plaintext it was handed against anything. It parsed, logged
"SELF-TEST COMPLETED", and returned. Deleted. The comment above the pkmsg serializer was worse than
useless: it claimed the generated proto had the field numbers scrambled and listed a numbering that is
neither what the generated code uses nor what the code below writes. Anyone "fixing" the serializer to
match that list would break every pkmsg. Replaced with the numbering actually in force.

### Padding drawn from the clock instead of the crypto RNG

`PadRandomMax16` built a fresh `System.Random` per call, seeded from a low-resolution clock, so two
messages encrypted in the same tick got the same padding length and the same bytes. It goes inside the
ciphertext and reveals nothing the message size does not, so this is hygiene rather than exposure —
but a non-cryptographic PRNG inside a crypto routine is a trap for whoever reads it next.

### Four background tasks reading the chat list that belongs to the UI thread

The chat list is an observable collection bound to the screen. Enumerating it while the UI thread
adds a row throws `InvalidOperationException`, and on a background task there is no caller to catch it.

`ChatAvatarPolicy` already knew this — it has a `SnapshotChatsAsync` whose comment says the list "must
not be enumerated from a background task" — and then reached for the live list anyway, from inside the
predicate that filters that very snapshot. The sibling-group lookup now takes its source as a
parameter, so each caller has to say where it reads from: the batch paths pass their snapshot, and the
one path that legitimately runs on the UI thread says so.

`ContactNameResolver` had the same rule written both ways in one file: `ResolveMissing` marshals to the
UI thread to copy the list, while `RefreshAsync` forty lines above walked it directly. Now both marshal.

### Two reconciles could each walk away holding the other's cancellation token

`ChatListViewModel` swapped its reconcile token source with a read and a write that were not a unit,
outside the gate the neighbouring queue uses. Two reconciles starting together could each end up with
the other's token: cancelling one stopped the wrong worker, and the one meant to stop carried on
writing previews over the fresher pass. The swap now happens under that gate and returns the token from
the local source rather than re-reading the field. The retire path also handles the source being
disposed underneath it, which is how a losing racer finds out it lost.

### A failed panel rebuild closed the app

`ChatDetailInfoViewModel.ScheduleRebuild` was `async void` without being an event handler. Nothing
awaited it, so a throw from the rebuild went to the synchronisation context, where there is no caller
to catch it — the app closed instead of logging a refresh that failed. Split into a scheduler and an
awaited half that reports.

### A cached answer about a contact's two addresses became permanent

`LidMappingStore` coalesces identical in-flight lookups so ten chats resolving at once cost one query.
The slot was published *after* the work started:

```
var task = RunAndReleaseAsync(...);   // finishes synchronously when the cache answers
inflight[key] = task;                 // and is filed here, after its own cleanup ran
```

A lookup served from cache never really awaits, so it completed — and ran the removal in its `finally`
— before that assignment put anything in the dictionary. The removal hit nothing, and the finished
task was then filed forever. Every later request for the same addresses got that one frozen answer:
not after the three-day life expired, not after a correction arrived on the wire, not after `Close()`.
The dictionary also gained a permanent entry per distinct set of addresses.

This is a hot path — session setup consults it on every encrypt — and from the second call per contact
onward the cache answers without awaiting, which is exactly the case that froze.

### The server told us our group list was stale and the refresh was thrown away

`GroupsUpdate` is emitted in three places. Two send `GroupUpdate`; the stale-list refresh sent the raw
`GroupMetadata` list. The batch reader casts with `as`, so the mismatch came back null, `TryGet`
reported "no such event", and the refresh vanished without a log or an exception. Sending still worked,
because the send cache was updated directly — but a group renamed while we were away only caught up on
the next history sync or a cold start.

### The offline queue kept draining against a dead socket

The queue checks a connection predicate between nodes, documented as: when the socket drops mid-burst,
abandon the rest rather than process against a dead connection. It was wired to `() => true`. So a drop
mid-replay meant the whole remaining backlog was handled anyway, each node trying to ack, each ack
throwing and being swallowed — a burst of wasted work during a reconnect, which is when there is least
to spare. The session exposes the real thing.

### Disposing a semaphore out from under the send that was holding it

The host gives a close three seconds before abandoning the session, so `Dispose` runs precisely when a
send is stuck on the send gate — that being why the close timed out. Disposing it under a waiter makes
that send's `Release` throw `ObjectDisposedException` on the way out, replacing the real error with a
lifecycle one. It is no longer disposed, and the transport handlers it left subscribed are now dropped.

### `GC.KeepAlive` does not watch a task

A fire-and-forget write of LID pairings ended in `GC.KeepAlive(stored)`, which keeps an object alive
and observes nothing. A failed write took the pairing with it in silence, and the contact went back to
showing a bare number. Same shape in the offline buffer's safety release, where a `ContinueWith` was
never unwrapped.

### The alias table was stricter in memory than on disk, and the conversion between them could throw

`JidAliasTable` holds the pairing between a contact's two addresses. It is saved to a file and read
back, and both ends of that file use case-insensitive dictionaries — but the table in memory was
ordinal. So two addresses differing only in case were two aliases in memory and one on disk, and one
of them disappeared on the next start without a word.

The sharper edge: `Snapshot()` copies into a case-insensitive dictionary, and that constructor throws
outright when both keys are present. `Snapshot()` runs inside the suspend write, where the throw would
take the chat catalogue down with it — losing a save at the one moment the system gives no second
chance.

The table is now case-insensitive too, which is what the file always was. The same mismatch was
dropping contact names on the way out: the filter deciding which names belong to a loaded conversation
built an ordinal set, while the alias save right below it built a case-insensitive one.

### A one-row save was reading the whole catalogue twice

`PersistChatCatalogSliceAsync` exists so clearing a badge does not rewrite everything — and then the
store it writes to ran two unfiltered `SELECT`s over the whole table before every write, however small.
On a few hundred conversations, each mark-as-read paid two full scans. Those reads are now scoped to
the addresses in the batch when the batch is small, and left as scans for a sync chunk, where the
address list would exceed what SQLite takes as bound parameters and scanning is cheaper anyway.

They also moved inside the write lock. They decide insert vs. update vs. skip, so reading them outside
let two concurrent writers judge against the same stale picture and one of them conclude "nothing
changed" about a row the other had already moved.

### Two catalogue saves enumerated the chat list from a background thread

Both were several awaits deep on a pool thread calling `Chats.ToList()`. That collection belongs to the
UI thread; enumerating it while the UI inserts a row throws, and in both cases the `catch` around it
would have turned that into a save that silently did not happen. They snapshot on the UI thread now,
like every other catalogue write in the file.

### The unread badge came back every time the app started

The list row is written to disk through a gate that asks whether anything changed. The gate asked
only about the tip — the newest message — and there was a second clause meant to cover the unread
count that read `tipNewer && prior.UnreadCount != model.UnreadCount`, which can never be true unless
the tip already moved. So it decided nothing.

Reading a conversation does not add a message to it. The tip stays exactly where it was, the row was
judged unchanged, and the badge on disk kept the old number — which is what the list hydrates from on
the next start. The same gate was swallowing the delivery tick advancing over an unchanged message
(Pending → Sent → Delivered → Read, all on the same tip, by definition) and a name resolving on a
quiet conversation.

The gate now asks about the strip around the tip as well, and the same-tip branch writes those
columns instead of only the lifecycle flags.

### A contact came back as two rows after a restart

`InsertOrReplace` rewrites the whole row, and the live catalog writer had no value for `LidJid` and
`PnJid` — only the history sync learns which phone number goes with which LID. It wrote them anyway,
as null. So the first ordinary write after a sync erased the pairing, and the hydrate that uses those
two columns to fold a contact's two addresses into one row had nothing left to match on.

They are now carried from the stored row when the incoming one cannot know them.

### Marking a conversation read could quietly send nothing

The tail of a conversation is filtered to messages that have an id, because a receipt names a range of
ids and one without an id cannot go in it. The count used to size the tail was taken from the list
*before* that filter and then skipped over the list *after* it, so every dropped message overshot the
end by one. With enough of them the tail came back empty — and both callers read an empty tail as
"nothing to do" and returned without sending anything. The user read the conversation and the other
side never got the blue ticks.

Now in `MessageTail`, with tests, including the case that used to come back empty.

### Two ViewModels held on to singletons they never let go of

`SettingsViewModel` and `DebugViewModel` are transient; the shell and the diagnostics console they
subscribe to are singletons. Neither dropped its subscription, so every visit left another instance
alive, raising property changes for pages that no longer exist. The debug one is the visible case: one
of the two events it never released opens a fullscreen QR dialog, so running a socket slice after a few
visits opened one dialog per abandoned instance.

### A group message could break its own run in half

Whether two messages belong to the same run is decided by sender name when the participant ids differ,
which is the ordinary case for a contact appearing under both a phone number and a LID. Names were
resolved inside the layout loop, so when a message asked "does the run continue past me?", the next
message had not been named yet and the answer was no — while that next message, once named, decided
the run did continue. The two flags contradicted each other across the same pair: a tail on a bubble
mid-run, and the one below it stuck on with no avatar and no name.

Names are now resolved for the whole batch before any run is measured.

### "Is this name just a stand-in for me?" knew only English in three of four places

The canonical list in `SelfChatNaming.KnownFallbacks` carries the localized ones — "Você", "Anda",
"Tu". Three of the four decisions that ask this question compared against the literals "Me" and "You",
and one of those three is the guard that decides what gets cached as a participant's name. On a device
running in any other language the localized stand-in walked past it as though it were a real name.

Now one predicate, `SelfChatNaming.IsKnownFallback`, used by all four.

### A failed save was forgotten instead of retried

`TryBeginPersist` clears the pending flag before the write runs, so a write that failed consumed the
debt: the change stayed unsaved until something unrelated dirtied the catalogue again. The message
queue already restores its drain on failure; the catalogue now does the same.

### The Status cap kept whichever items arrived first

Fifty per author, applied in the order the sync chunk delivered them. The equivalent cap one level up,
in `HistoryMessageBuilder`, sorts newest-first before cutting. For an author who posts a lot, the quota
could fill with old posts and drop the recent ones.

### Reading on the phone left the pinned tile showing the old count

The same event — a conversation became read — is handled twice, once for a local read and once for the
phone telling us. The local one moved off `SchedulePersist` a while back, with a comment explaining why:
rewriting every chat preview plus three JSON maps is fine on an SSD and costs several seconds on Mobile
eMMC. It also tells `IShortcutService` so a pinned tile follows along. The app-state copy was left on the
old shape, so reading on the phone paid the expensive persist and left the tile stale.

It now tracks which rows actually changed and writes only those, the same way, and reports the resolved
count to the shortcut service. Not a straight call into the local path: this one also raises the count
back up when the phone marks a chat unread.

### One more group-name rule written three ways

"Do we already hold a usable name for this group?" existed in three copies and only one of them looked at
the label on the row. A name reaches the row before it reaches the cache, so through the other two a
synced subject the invite blacklist would normally hold back could overwrite a good name — and whether it
did depended on which path saw the group first.

### A group's name could come from a different group

`GroupMetadataReader` asked "is this node the group I asked about?" in two places and completed the id
differently. The server writes it bare, without the `@g.us`, and `FindGroupNode` adds the suffix before
comparing while `ExtractSubject` used a plain normalize, which does not. So `ExtractSubject` never
matched a node that had an id, fell through to the first `group` node in the response, and returned its
subject. On a single-group answer that is the right node by luck. On a community reply it is a different
group's name. Both now go through one `MatchesGroup`.

### Every direct chat was fetching a profile picture nothing would read

`IWhatsAppService` and `IGroupService` both declare `EnsureHighQualityGroupAvatarAsync` a no-op for 1:1
chats. The implementation had no such guard, and the avatar policy calls it for every visible row. So
each direct chat spent a second CDN round trip on the full-size file — and the cache hydration that
restores `AvatarHighUrl` between sessions is itself group-only, so the file was fetched and then
forgotten. On metered mobile data that is the cost the comment above the policy says it is avoiding.

### A captured name reached only one of a contact's two rows

The `notify` handler matched rows on the normalized address and stopped at the first hit. A contact is
listed under both PN and LID, so a name arriving by one address never reached the row filed under the
other, which went on showing the phone number with the name already in hand. It now walks the canonical
rows like the rest of the service.

### The shutdown branch in the message flush was dead, and that is correct

Left over from an earlier design: `FlushOfflineReplayMessagesAsync` skipped its scheduled persist for a
"shutdown" reason no caller passes. Worth chasing down rather than deleting on sight, because the
alternative explanation was that suspension had stopped calling the flush and messages were being lost.

It is not. Suspension deliberately does not come through here: `PrepareForSuspendAsync` flushes the
append-only journal, which is what actually keeps these messages, and skips the per-chat rewrite that
would blow the Windows Phone suspend deadline. Recovery is `incoming-journal-recovery` on the way back
in. The branch is gone and the reasoning is now in the code, where the next reader will find it.

### A message deleted on the phone came back

`ApplyAppStateDeleteMessageAsync` dropped the message from memory and from the id index, fixed up the
preview, and stopped there. It never told `MessageStore`. SQLite is what a conversation is rebuilt from,
so the message returned on the next load of that chat — next launch, or just switching away and back.

The sibling routine for deleting a whole chat documents this exact trap in its own XML comment and does
both halves; the revoke path already calls `DeleteMessageAsync`. Only this one was missing it.

Two more in the same pair of routines: both picked the row to update with `FirstOrDefault`, while every
other app-state mutation in the file uses `GetChatRowsForCanonicalJid`, because a conversation is listed
under both its PN and its LID. Deleting a chat left the second row behind as an empty entry, and
deleting a message corrected the preview on one row while the other went on showing the message that had
just been deleted.

### The avatar queue could spin forever on a group in two places

Three faults compounding. The sibling fallback — copy the picture from the other row for the same group
— was only reached after trying parent and community candidates, so for any group without a community
above it, which is most of them, it was unreachable. Failing stamped a reason meaning "sibling tried and
failed", and the retry policy reads that reason to decide the row deserves another pass. Meanwhile the
two copies of "does this sibling have a picture" disagreed: the policy accepted a row holding only the
high-resolution file, the fetch copies `AvatarUrl` and would have copied nothing.

So the policy had proof a retry was worthwhile, the fetch could never act on it, and the row went back
in the queue on every pass at two IQs a round. On a phone on mobile data that is a battery bug.

`SiblingGroupAvatar` is now the single answer, and it is the restrictive one, because the caller that
acts on it can only copy what it can read. The sibling attempt now also runs when there are no community
candidates, and it carries the high-resolution file across — same group, so it is this row's picture
too, and leaving it behind sent the row straight back out to fetch a file already on disk.

### A session wipe during connect could take the connection down

`ConnectAsync` read `_authState.Sessions.Count` for a diagnostics line, three lines below the code that
had already captured the same state into a local precisely because a wipe running alongside nulls the
field — and with an `await` in between. `ClearSessionAsync` does not take the connect lock. The
exception unwound into the outer handler and tore down the socket that had just been created.

### "Is this label still a stand-in?" was answered five different ways

Five copies across `WhatsAppService` and its partials, no two alike. Two omitted the self-marker check,
so a row reading "(You)" counted as named and was never sent for resolution — it stayed that way for the
life of the row. Two read the bare number by stripping known domains with chained `Replace` calls, which
covers `@s.whatsapp.net` and `@lid` and silently passes a group id through whole. Three called
`Contains("@")` on a label they had not tested for null first.

`PlaceholderChatLabel` is the version `ContactNameResolver` already had right, which is the only one
that tested for null first. It cuts the address at the separator instead of stripping a domain list, so
an address nobody anticipated still reduces. It takes the self-marker answer as a boolean for the same
reason `ChatNameReplacement` does — recognising "(You)" needs the localized resources, which are UWP.

### Two more in the preview, from the same sweep

**Every recovered video, sticker and voice note was labelled "[Message]".** The journal recovery path
decided the placeholder text from `IsImage` alone, even though it computes the message's actual kind on
the next line to pass along. `MediaPreviewTag.ForKind` answers from the kind, and returns null rather
than a marker for something that should have carried text, so the caller decides instead of being handed
a label for media that never arrived.

**`ResolvePreviewKind` was computed and then ignored on the live path.** It exists because render info
resolving to `Text` is not the last word — the message itself can still say otherwise, and it falls back
to inferring from the message. Both live call sites passed the raw `renderInfo?.PreviewKind` instead, so
a message appeared as text while the app was open and as media after a restart.

### Four defects in the outgoing path, found by mapping it before touching it

**A receipt could pull a double tick back to a single one.** `ApplyListPreviewSendState` worked out
which message the list strip was showing by comparing clocks with a two-second tolerance, ignoring the
`LastMessageId` sitting right there. Two messages sent to the same chat seconds apart — ordinary — are
indistinguishable that way, so the older one's receipt landed on the newer one's strip. The rule is now
`ChatPreviewTip.ShowsOutgoingMessage`: the id answers it whenever the row has one, and the clock stays
only as a fallback for rows written before ids were stored, where refusing outright would freeze the
tick forever.

**The offline replay fix from earlier was being undone one line away.** `OfflineReplayChatSummary`
gained a `Status` field so the list would show the ticks a replayed message actually has instead of
assuming "sent" — but the snapshot that hands those summaries to the UI never copied it, so the mapper
received `null` every time. The corrected copy in the `catch` block had been right all along, which is
what made it look done.

**A sent photo showed a clock in the list and a tick in the bubble, at the same time.** The strip for a
local send was hardcoded to `Pending`. That is true for text, which starts pending, but media is already
sent by the time it gets there, and in a chat with yourself it is read on arrival — with no receipt ever
coming to correct the wrong guess, so it stayed wrong.

**A pair could be sorted with the same address on both sides.** Three alias registrations and the merge
scan tested JID suffixes case-sensitively, sitting a few lines from a block that normalizes and compares
case-insensitively. When the server varied the case, `lid` and `pn` both fell through to the alias and
the merge scan compared a chat with itself. `JidHelper` gained `IsLidJid` and `IsPhoneJid` next to
`IsGroupJid`; they are asked together to sort a pair, so they have to agree on casing.

### The restore path is now stricter than the live one, and the reason is authority

Testing the gate turned up the mirrored direction: our own LID paired with a *contact's* number. It is
accepted, and once filed it spreads — that contact's number then reads as ours, so their own legitimate
pair is refused as poison and they are left with no alias at all.

The obvious move is to refuse it. That would have been a regression: live, this pair is how identity
healing works. The server reports which number our LID belongs to, `Me.Id` is corrected to match, and
refusing it would break that repair at the only moment it ever runs — when `Me.Id` is already wrong.

So the pair is not what distinguishes the two cases; where it came from is. A usync answer is the server
telling us something. A row read back from our own file is only telling us what we believed last time,
and a wrong belief there has no way to correct itself. `IsUnsafeToRestore` is the stricter check the
restore path uses, and it is order-agnostic because a pair is written both ways and either entry can be
the one the loop reaches first.

It deliberately ignores shape, unlike the live check. The restore path lets malformed rows through — the
file predates that validation, and dropping merely unusual entries would cost real identities — so a
pair is no less wrong for being malformed if it hangs our address off someone else's.

**One weakness left standing.** The mirrored half of a poisoned pair vouches for it. Pairs are filed both ways, so a poisoned pair comes
back from disk as two entries, and the mirrored one (`selfPn -> contactLid`) is not refused by this
policy — its phone side is not self-linked, so the guard exits immediately. Restored first, it is
indistinguishable from the reverse entry that proves the user's own identity, and it validates the
poisoned half. Which entry the restore loop reaches first is dictionary order over a file. The clean fix
is to anchor on `_authState.Me.Lid` instead of on whatever the table happens to hold, but that trades a
forgeable proof for one that is unavailable exactly when the LID is not yet known — where it would
discard legitimate self aliases instead. Characterized in `AliasPairPolicyTests` as
`The_other_half_of_a_poisoned_pair_vouches_for_it`.

---

## `TransientChatMerge` — what survives when one contact turns out to be two rows

A conversation can be opened against a LID before we know who is behind it. A usync or an app-state
alias later reveals it is a contact already in the list under their phone number, and the two rows have
to collapse into one. `MergeTransientDirectChatIntoCanonicalAsync` did the deciding inline, mixed with
the UI-thread work and the SQLite writes.

The rule is not "the canonical row wins", which is why it is worth stating on its own. The transient row
is usually the one the user has actually been reading, so its preview and unread count are the newer
facts; but it also has the weaker identity, so it must not overwrite what the canonical row already
knows. Each field resolves that differently: the preview moves when it is newer (all of its fields
together — half a preview renders a message that was never sent), the unread count takes the higher of
the two rather than the sum (both rows were counting the same conversation), the avatar only fills a gap
because a newer picture is not a better one, and the name moves only when the canonical row is not
really named.

The message lists merge through `AppendMissingMessages`. The overlap between the two conversations is
the normal case rather than the exception, since whatever arrived before the alias was known was written
to whichever address the sender happened to use.

### Four behaviour changes, all pre-existing gaps the extraction exposed

Writing the rule down separately, and then testing it against its own stated terms rather than against
its implementation, turned up four things the inline version got wrong. None is a regression from this
refactor; all four were in the old merge.

**A contact could spoof their way onto the canonical row.** The old code checked the canonical side for
a self-marker but checked the transient side only for blank and number-as-name. So a contact whose push
name is "(You)" could not take over a row by the normal path, but *could* be copied onto one during a
merge — the exact spoof `ContactLabelSanitizer` exists to stop, through a door it did not cover. Both
sides go through the same test now.

**The preview and its message id came apart.** Everywhere else in Core the id travels with the preview:
`ChatStateStore.CopyInto` copies it alongside, `ChatPreviewTip.Clear` clears it alongside, and
`HistoryChatPreviewApplier` compares it alongside when timestamps tie. The merge left it behind, so a
row that took the transient preview ended up showing one message and claiming the id of another, and
being persisted that way. Nothing downstream repairs it: `ShouldStampMissingMessageId` fills the id in
only when it is *missing*, never when it is wrong.

**A row could end up wearing two different faces.** The avatar gap was tested on `AvatarUrl` alone while
`AvatarHighUrl` was neither tested nor copied. A canonical row holding only the full-size picture would
therefore accept the transient row's preview, leaving one identity's face in the list and another's in
the info pane — `GetAvatarUrl` falls back between the two resolutions, so which one appears depends on
the surface asking. The two urls are one fact and now move together.

**A name that was really a number passed as a name.** Each row was measured for namelessness against its
own address, which is right on its own terms but not across a merge: a LID row is frequently labelled
with the very number the canonical row is addressed by, so that label read as a name on one side and as
no name at all once it landed on the other. Both rows are measured against both addresses now — the
first correction here was asymmetric, and the asymmetry had the same bug on the other side, where a
canonical row wearing the LID's digits counted as named and refused the real name being offered to it.

The echo test itself also borrows `ContactLabelSanitizer.IsPhoneEcho` rather than comparing the label to
the address verbatim, so a number is recognised as a number after being formatted. The plain comparison
stays alongside it: `IsPhoneEcho` ignores anything shorter than a phone number, on the grounds that
short numeric nicknames are legitimate, and a LID is frequently shorter than that.

A fifth finding — that a row with nothing to show accepts an older preview and moves down the list — was
left alone. Showing something old beats showing nothing, which is what the rule already says.

---

## Batch: five duplicated rules from the media and send paths

One pass over the remaining audit findings that were confirmed pure and testable. The large ones
(`ExtractMessageRenderInfo`, the two parallel usync pipelines) are deliberately not here — those change
control flow and belong with a device pass.

**`MediaCacheNaming`** — the name a cached media file gets on disk, previously written by hand in six
places in two variants that had drifted in their fallbacks. The name derives from the message's
encrypted-content hash rather than its id, so the same photo forwarded into two conversations is one
file instead of two, and base64 is rewritten into the URL-safe alphabet because `/` would otherwise read
as a directory separator. The tests cover what fails silently: stability (an unstable name re-downloads
on every open), uniqueness (a shared name serves the wrong file), and that a path traversal cannot
survive sanitizing, since these names partly derive from server-supplied values.

**`MediaFileExtensions.NeedsAudioTranscode`** — whether a voice note has to be converted before it can
play. The order of the two checks is load-bearing and now has a test saying why: a file already
converted keeps its original Ogg mime while sitting in a playable container, so testing the mime alone
would re-transcode it on every replay.

**`SelfChatStatusPolicy`** — in the conversation a user has with themselves there is no second party to
deliver to, so anything that reached the server shows as read rather than waiting forever on a receipt
that will never arrive. Pending and failed pass through, because whether it got out at all is still a
real question.

**`OutgoingFailureClassification.IsTransportFailure`** — whether a failed send condemns the connection
or just the message. Both directions are expensive: tearing down a healthy socket over one refused
message makes every other conversation pay for it, while calling a dead connection a message problem
leaves every later send failing the same way.

**`GetContextInfo`** — a fourteen-branch chain duplicated verbatim in `IncomingPump` and
`HistorySyncContentFilter`. Deleted the local copy; the live path now calls Core, as `UnwrapMessage`
directly above it already did.

---

## Media preview markers — one source, and a reported bug that was not one

The `[Image]` / `[Voice Message]` markers were being assembled by hand in six places across
`IncomingPump`, `WhatsAppService` and `ChatPreviewMessageFactory`. They are now `MediaPreviewTag` in
`Unison.Core/Helpers`.

These look like display strings but behave like a wire format: `BackgroundNotification` matches them —
including their legacy Portuguese spellings — to choose an icon and a localized label, and
`HistoryMessageMapper` strips them when reading old rows so they never resurface as a caption.
Rewording one does not change what the user sees; it silently stops the marker being recognised and
leaks the raw text into a notification. The tests assert the exact spellings for that reason.
`Unison.Background` keeps its own copy because it cannot reference `Unison.Core`; the two lists have to
move together, and that is now written down in both.

**The audio/voice bug that prompted this does not exist.** The audit reported that
`ChatPreviewMessageFactory` mapped both `Voice` and `Audio` to `[Voice Message]`, so a shared music file
would be announced as a voice note. Following it through: `ChatPreviewKind` has no `Audio` member at
all — both land on `Voice` deliberately, because that enum drives the list icon and template, where the
two are presented identically. The distinction is carried alongside in `IsVoiceNote`, which
`HistoryMessageMapper` reads to recover the real kind. The `Audio` branch is unreachable through that
factory, and the behaviour is by design. Recorded as a test so the next reader does not re-open it.

---

## Send status — the ticks rule, and two defects in the replay path

`ShouldApplyMessageStatus` and `GetMessageStatusRank` are now `MessageStatusProgression` in
`Unison.Core/Helpers`, with 20 tests. They decide the ticks on every message the user sends and were
consulted from four places without a single test.

The rule is a ratchet, not an assignment, and the tests are written as the sequences that actually
arrive: receipts are not ordered, so a delivery receipt can land after the read receipt it preceded,
and taking the latest would flicker the ticks backwards in front of the user. The asymmetry worth
knowing is failure — a late error cannot undo proof that the message arrived, so it is believed while
the message might still be in flight and ignored once delivered or read. A failed message can still
recover, because failure sits below the ladder rather than on it.

**Ticks were wrong after an offline replay.** `ApplyOfflineReplayUiSummariesAsync` hardcoded
`MessageSendState.Sent` for anything the user had sent, ignoring the status the message actually
carried — so after reconnecting, a message already read showed one tick, and a failed one showed as
sent. The replay summary did not carry the status at all; it does now, and the list asks
`HistoryLiveMessageMapper.FromStatus` like every other path does.

**The replay rollback merge moved half a preview.** When two summaries for the same conversation were
reconciled, the newer one's text and timestamp were copied over but its authorship and kind were left
behind — pairing one message's text with another message's ticks. All the fields describing the preview
now move together.

---

## Seven defects found by auditing the incoming path

An audit of `IncomingPump`, `Media`/send and `Groups`/usync turned up more defects than extraction
candidates, so the defects were fixed first.

**Recovered messages were timestamped in local time.** `UpsertRecoveredWebMessageInfoAsync` built its
timestamp with `DateTimeOffset.FromUnixTimeSeconds(...).LocalDateTime` while the entire pipeline treats
message times as UTC. The value is persisted and read back from SQLite as `DateTimeKind.Unspecified`,
which `ToComparableUtc` correctly interprets as UTC wall-clock — so a message recovered through
placeholder resend was permanently displaced by the machine's offset. At UTC-3 it sorted three hours
into the past, taking the conversation's ordering and preview with it. Now `.UtcDateTime`.

**Group messages could be routed as direct messages.** Four places decided "is this a group?" with
`EndsWith("@g.us")`, case-sensitive, including the live routing decision in `HandleDecryptedMessageAsync`.
`JidHelper.Normalize` deliberately does not lowercase group addresses — the asymmetry recorded when it
was covered with tests — so a mixed-case `@g.us` would take the direct-message path: wrong routing,
wrong participant handling, wrong preview. All four now call `JidHelper.IsGroupJid`, which compares
case-insensitively.

**Three more timestamp comparisons made without normalizing** — the offline replay rollback merge, the
placeholder resend priority ordering, and the pending journal recovery ordering. Same recurring defect
as before: a list holding both live (`Utc`) and stored (`Unspecified`) values compares off by the local
offset.

**A chat lookup that disagreed with its own live path.** `ReconcileChatListFromStoredMessagesAsync`
matched a canonical JID with `==` while the live path used `OrdinalIgnoreCase`, so reconciliation could
fail to find a row the live path had just created, and create a duplicate.

**`IsValidMessageTimestamp` is now `MessageTimestampValidity` in Core**, with 13 tests. It read
`DateTime.UtcNow` internally, which made its boundaries untestable, and compared a raw timestamp to that
clock — so near the future cut-off the verdict depended on the machine's time zone. The tests pin what
matters: a rejected timestamp becomes `DateTime.MinValue` and never `UtcNow`, because substituting the
current time would promote a replayed old event to the newest message in the conversation.

The remaining findings are extraction candidates rather than defects and are listed in
`WhatsAppService-Extraction.md`.

---

## Connection health — one rule, two named profiles

Deciding when to tear down a live socket was spread across `WhatsAppService.Connection.cs` in two
places — the background health monitor and `IsCurrentSocketHealthyAsync` — plus five thresholds, two of
which were bare literals sitting inline (`TimeSpan.FromSeconds(18)`, `ProbeConnectionAsync(9000)`). Now
in `ConnectionHealthPolicy` (`Unison.Core/Helpers`). Policy only: performing the reconnect stays in the
host, per the architecture rule.

The two call sites used **different numbers** for the same question — 55s vs 45s of staleness, 9000ms
vs 10000ms of probe. That looks like drift, and on the evidence it is not: the background monitor runs
unattended every 25s on a phone battery, while the on-demand check runs with the user waiting on the
answer, where acting on a dead socket costs more than a probe does. So they are now `ConnectionHealthProfile.Background`
and `.OnDemand`, with the trade written down, rather than two accidental constants.

The rule itself is worth stating because it is counterintuitive: **a stalled node queue is never
probed.** A socket whose ordered queue has stopped making progress still answers probes, so probing it
returns "healthy" and the stall survives the health check while user messages never reach the app. It
goes straight to reconnect, and freshness does not override it.

One latent crash fixed on the way: the backoff ladder was indexed with `ReconnectBackoff[Math.Min(attempt, Length - 1)]`,
which clamps the top but not the bottom — a negative attempt number would index out of bounds.
`ReconnectDelay` clamps both ends.

14 tests. The interesting half assert *relationships* rather than values, since restating a constant
proves nothing: the monitor must look more often than a connection takes to go stale (otherwise every
cycle probes, turning a health check into a keep-alive), a connection must be called stale well before
its queue is called stalled (so the cheap diagnosis gets its chance before the expensive one), the
message pump must be given up on sooner than the socket (the cheap recovery cannot fix the expensive
failure, so it has to be tried first), and a probe must fit inside one monitor cycle.

---

## Unread counts — one rule instead of two copies

`WhatsAppService.IncomingPump` incremented unread counts in two places: once for a single arriving
message, once for the batch replayed after a reconnect. Same logic, written twice, differing only in
whether it added one or a delta — the exact shape that had already produced a real behaviour drift
earlier in this refactor. Both now call `ChatUnreadTally.Bump` in `Unison.Core/Helpers`.

The rule is worth a name because it is not obvious. A conversation's unread count is not stored once:
the same conversation can be listed under both its PN and its LID form, so the number lives mirrored
across several rows and the badge the user sees is whichever row the list renders. So a count is never
read from a single row and never incremented in place. Every write takes the **highest** value among
the sibling rows and stamps that one result onto all of them. The highest wins rather than the newest
because rows are not updated in lockstep — a row that missed a mutation is stale, not authoritative,
and taking its lower value would silently drop unread messages.

`AppStateChatMutation.ResolveUnreadCount` was reading that same maximum with its own loop, so it now
calls `ChatUnreadTally.HighestAmong` instead. Its existing tests passed untouched, which is the proof
the two readings really were the same.

13 tests. The ones carrying the weight: every row of a conversation ends up showing the same number, a
stale sibling cannot drag the count backwards, and a count that had somehow gone negative is repaired
on the next message rather than needing to climb back through zero.

---

## Chat identity — JidHelper.Normalize covered, and a seam mismatch found

`JidHelper.Normalize` decides whether two addresses are the same conversation. Which row a message
lands in, whether the list shows one chat or two, which history keys are queried — all of it inherits
its answer, and it had no tests. Now 26, written as characterization: they record today's behaviour so
that a later change to chat identity has to be deliberate.

What they pin, beyond the obvious: a device suffix is dropped so one contact writing from phone and
desktop stays one chat; a LID loses its instance suffix; a `.0` alias on `@s.whatsapp.net` collapses
while a `.5` is kept whole, because that one is a different identity rather than an instance. And
normalizing is idempotent — load-bearing, since the same address is normalized repeatedly as it moves
between socket, store and list, and a second pass that altered it would make identity depend on how
many times a value had been handled.

**The finding, recorded and not acted on.** Group addresses take an early return, before the line that
lowercases the server part. So `@G.US` and `@g.us` normalize to two different strings, which is
harmless only while every consumer compares group addresses case-insensitively. `WhatsAppService` does.
`ChatStateStore` does not — it keys `_messagesByChat`, `_pushNames` and `_addressBookNames` with
`StringComparer.Ordinal` and `FindChat` compares with `StringComparison.Ordinal`. `FindChat` is what
`UpsertChats` asks before deciding whether a chat is new, so a mixed-case `@g.us` reaching the store
becomes two rows for one group, while the client still sees one.

The store is internally consistent, so this is a mismatch across the Core/UWP seam rather than a bug
inside either side, and whether it fires depends on whether the server ever varies that case — which
cannot be established from the code. Not changed: making chat identity case-insensitive is a one-line
edit with the blast radius of merging or splitting conversations, and it belongs with the device pass.
The test says so at the assertion.

---

## Chat preview staleness gate

- New `ChatPreviewStaleness.ShouldAccept` in `Unison.Core/Helpers`: the time check every preview write in `ApplyChatPreviewIfNewer` passes through, and it had no test
- It matters because previews arrive from four directions — live messages, history catch-up, offline replay, SQLite reconciliation — and not in order. Without it, a history chunk delivered after a live message rewrites the list with something older, which reads as the conversation going backwards
- Three behaviours were load-bearing and undeclared: an equal instant is *accepted*, because the same message often arrives again carrying a receipt or a caption it did not have the first time; a message with no usable instant is refused even on an empty row, since accepting it would also move the chat to the top on no evidence; and `force` skips everything, because a row whose stored instant is wrong would otherwise refuse the correction meant to fix it
- 14 tests, including the pair that differs only by the `force` flag, and the store-vs-live kind cases

**Found and deliberately not changed.** The no-op check below the gate compares the row's text against
`Normalize(preview)`, while the write a few lines later sets it from `Normalize(raw)` — where `raw` has
had an author prefix peeled off when no explicit `authorPrefix` was passed. When a group preview carries
its author inline, those two are different strings, so the check cannot match and the row is rewritten
with identical content. That is a wasted change notification and a repaint, not wrong output. Left alone:
it needs the device pass to confirm the repaint is real before restructuring a normalization path that
four callers depend on.

---

## Audit — raw DateTime comparisons in the chat list

Swept the client for the defect found while extracting `ChatPreviewTip.PickLatest`, on the rule now
in `WhatsAppService-Extraction.md`: comparing `ChatMessage.Timestamp` values directly is wrong
wherever the list can hold both live messages and rows read back from SQLite. Live rows are
`DateTimeKind.Utc`; stored rows are `Unspecified` and already UTC wall-clock. Compared raw, a stored
row looks a local offset newer than it is — three hours in Brazil.

Four more sites, all deciding which message a chat row displays:

- **Chat deduplication** (`DeduplicateChatsAsync`) took `Max(m => m.Timestamp)` raw while, three lines
  below in the same comparison, the `LastMessageTimestampUtc` branch went through `ToComparableUtc`. One
  expression normalising one side and not the other. This decides which of two duplicate rows' preview
  survives the merge
- **Replay preview refresh** and **two catch-up sweeps** in `.IncomingPump.cs` picked the newest message
  with `OrderBy`/`OrderByDescending` on the raw value

New `ChatMessageOrder.NewestComparableUtc` for the timestamp, `ChatPreviewTip.PickLatest` for the
message; the two are tested against each other so they cannot disagree about which message is newest.
10 tests, written around the defect rather than the method — including that the fix does not overshoot
into always preferring live messages.

Left alone deliberately: the offline-replay UI summaries in `.IncomingPump.cs` compare timestamps raw
too, but those are built on one path that already normalises upstream, and there was no evidence of
mixed kinds. Not changed without it.

---

## WhatsAppService extraction — 3.9b closed, 3.5b and 3.1c done

- **3.9b closed.** `ChatPreviewTip` gained `PickLatest` and `Clear`, the two rules inside the delete appliers. What stays in `.AppState.cs` is the tombstone write and the SQLite delete, whose rule and I/O are not separable
- **Fixed on the way through:** deleting the top message picked its replacement with `OrderByDescending` on the raw `DateTime`, while `ChatDisplayOrder` and `ChatPreviewTip.PickNewer` both normalise through `ToComparableUtc` first. Rows read back from SQLite arrive `Unspecified`, so a stored message could look a local offset newer than it was and be promoted over a genuinely newer one — the same three-hour drift this project has hit before
- **3.5b done.** `GroupReceiptTally` (`Unison.Core/State`) owns the per-message tally of who received and who read, completing 3.5 alongside the `ReceiptReader` from 3.5a. It takes its own lock rather than sharing `_messageStateLock`, which guarded several unrelated dictionaries; the state it replaces was touched nowhere else
- Check marks were previously only observable by sending to a real group from a second phone. Now pinned: that reading implies receiving, so a group where one member reads and another only receives still reaches delivered; that a repeated receipt from one participant does not count twice; that read is terminal and stops being tracked; and that the eviction sweep spares messages still being reported on
- **3.1c done.** `ChatAvatarOutcome` (`Unison.Core/Helpers`) records how an avatar lookup ended — four fields, three outcomes, written four different ways across `ApplyAvatarResultAsync`
- The distinction it exists to protect: *no photo* is an answer and is stamped as one, so the row stops being asked; *could not reach it* is not, and deliberately leaves the fetch time and any existing image alone. Collapsing them either way is a bug with no error attached — one direction is a blank circle forever, the other is re-asking the server on every sweep
- 45 tests across the three. Suite at 268

---

## WhatsAppService extraction — phase 3.9b (app-state chat mutations)

- New `AppStateChatMutation` in `Unison.Core/Helpers`: what a mutation arriving from the account does to a chat row — the unread count on mark read/unread, and the archive / pin / mute flags. First slice of the appliers folded in from 3.8
- These land on *every* row sharing a canonical identity, because one conversation can be listed under both its PN and its LID form. That is the whole reason the rules are non-obvious, and it is now stated rather than implied
- Two of them would be easy to get wrong in a way nobody reports. "Mark as unread" carries no number, so the highest count among the alias rows is kept and only falls back to 1 — otherwise a chat that really had seven waiting would come back showing one. And an unpin writes `0` rather than null, so an alias row that has not received the mutation yet cannot resurrect the pin through dedupe
- `ChatFlagChange` replaces five optional parameters, and `AppliesMute` earns its place: `null` is a *value* for `MutedUntil`, meaning unmuted, so absence had to be spelled separately. It also removed a duplicated `archived.HasValue || pinned.HasValue || applyMute` that decided whether the store write was worth doing
- 20 tests. The client keeps creating the placeholder row, the UI thread, the badge, the store write and the sort

---

## Startup crash — MediaDerivationService could not be constructed

- `MediaDerivationService` was registered with `AddSingleton<MediaDerivationService>()`, but its constructor is `internal`. Type activation only considers public constructors, and a declared constructor suppresses the implicit parameterless one, so the container had nothing to call
- Thrown as `InvalidOperationException` from the `IWhatsAppService` factory, because that is the first thing to ask for it. `BuildServiceProvider` is called without `validateOnBuild`, so a registration this broken survives until the first resolution — which is the launch after the one that introduced it
- Registered by hand instead, matching `AvatarFetcher` and `BridgeSessionProvider` in the same file. The type and its constructor stay `internal`: it is an implementation detail of `Unison.Uwp`, and widening them to satisfy the container would be the wrong direction
- Regression from 3.3b. Audited the other registrations added during phase 3: `MediaCacheService`, `AvatarCacheService` and `UsyncGate` declare no constructor at all, so the implicit public one activates fine, and `AvatarFetcher`, `GroupMetadataReader` and `ReceiptReader` are all built by hand. This was the only one

---

## WhatsAppService extraction — phase 3.9b (chat preview tip)

- New `ChatPreviewTip` in `Unison.Core/Helpers`: which message the one-line preview in the chat list should show, and whether the row already shows it
- Three decisions pulled out of `ReconcileChatPreviewsFromSqliteAsync`, which is otherwise SQLite reads, alias key expansion and diagnostics — none of which can be tested without a database and a UI thread
- `PickNewer` moved wholesale from `PickNewerPreviewSource`. `IsAlreadyShowing` and `ShouldStampMissingMessageId` were inline conditions in the apply loop; the second is a schema-v4 migration that stamps a missing `LastMessageId` from the store rather than forcing a full history resync to recover it
- Worth testing because wrong here is wrong where the user only glances: the last-message line. The tie-break that prefers our own message on the same wall-clock second exists for cross-device echoes, and must never beat a strictly newer one — that is now pinned, as is reading a kind-less timestamp as UTC rather than letting it drift three hours
- 20 tests. The client keeps the querying, the key expansion and the write

---

## WhatsAppService extraction — phase 3.9b (background display-name table)

- New `BackgroundDisplayNameTable.Build` in `Unison.Core/Helpers`: the address-to-name map handed to the background task, out of `PersistBackgroundDisplayNamesAsync` — 57 lines down to 6
- This is what a toast shows while the app is not running, so a mistake here reads as a notification from `+55 11 98888-8888` instead of from Ana. Nowhere near a log
- The precedence between its four sources used to be implied by the order of four loops and by which of them guarded with `ContainsKey`. Now stated: chat labels are the baseline, WhatsApp-learned names fill gaps only, the device address book overrides both, and PN/LID aliases mirror a name onto the identity form that lacks one without ever overwriting
- Named `Table`, not `Snapshot`: `Unison.Background.BackgroundDisplayNameSnapshot` already exists and is the serialized envelope. This builds the `Names` map inside it
- 18 tests, including that mirroring carries whichever name won the earlier rounds, and that an alias between two unknown addresses invents nothing
- The client keeps what is genuinely its own: copying the live UI-thread collections before handing them over, and the write

---

## WhatsAppService extraction — phase 3.9b (chat name replacement rule)

- New `ChatNameReplacement.ShouldReplace` in `Unison.Core/Helpers`: whether a freshly resolved name should be written over the label a chat row is showing
- **The rule was written out twice**, in `ApplyResolvedNamesToChatsAsync` and in `NormalizePersistedChatNamesAsync` — eleven near-identical lines in each
- **The two copies had already drifted**, and this changes behaviour on one of them. `ApplyResolvedNamesToChatsAsync` guarded with `IsNullOrWhiteSpace`; `NormalizePersistedChatNamesAsync` used `IsNullOrEmpty`, so on that path a whitespace-only resolved name could be written over a placeholder label — `IsMeaningfulChatLabel` rejects whitespace, which made `resolvedMeaningful` false, but the `!existingMeaningful` branch still let it through. Unified on the stricter check
- Takes the "is this label meaningful" answers as booleans rather than working them out, since that needs the contact directory and the session's own address. Same split `GroupNameSyncBlacklist` already uses, so `ResolveDisplayName` and `IsMeaningfulChatLabel` stay in the client for 3.6
- 14 tests, including that the invite-link blacklist applies to group subjects only — a contact is entitled to a name containing one of its tokens — and that group and contact behave identically for every other input

---

## WhatsAppService extraction — phase 3.9b (persist scheduler)

- New `PersistScheduler` in `Unison.Core/State`: whether the catalogue owes a save, whether startup is still warming up, and which of two elapsed timers actually runs the write
- Out of the client: `_persistPending`, `_suppressStartupScheduledPersist` and the check-then-act inside `SchedulePersist` / `EnableScheduledPersist`. The `Timer` stays, same seam as the message queue — `Request` answers with a `PersistScheduleAction` and the host arms the debounce
- **Fixes a real race, not just a move.** `_suppressStartupScheduledPersist` was read inside `_persistLock` in `SchedulePersist` but read *and written outside it* in `EnableScheduledPersist`, next to a `_persistPending` read that was inside. Two callers lifting suppression at once could both conclude they owed the deferred save. Lifting is now one atomic step
- `EnableAfterStartup` returns `PersistEnableResult` rather than a bool so both startup log lines survive: suppression lifted, and separately, a deferred save being settled
- 13 tests: startup deferral, collapsing many requests into one save, the second elapsed timer becoming a no-op, a request arriving mid-write not being swallowed, and shutdown not re-arming startup suppression

---

## WhatsAppService extraction — phase 3.9b, first slice (pending message queue)

- New `PendingMessageQueue` in `Unison.Core/State`: the messages accepted but not yet written to SQLite, plus the rule for when to write them. 143 lines out of the client against 42 back in
- Replaces a cluster of seven fields, three constants and one lock spread across `WhatsAppService.cs`, `.Persistence.cs` and `.IncomingPump.cs` — `_offlineReplayPendingMessagesByChat`, `_offlineReplayDirtyChats`, `_offlineReplayPendingMessageCount`, `_offlineReplayFlushRequested`, `_lastOfflineReplayFlushUtc` and `_offlineReplayPersistLock`
- **The dedupe rule was written twice**, once when queueing and once when putting a failed batch back. Now `MergeIntoChat_NoLock`, in one place
- The queue decides what is pending and whether someone should write; it does not own the timer or the database. `Add` returns a `PendingFlushAction` and the host acts on it, so the flush decision stays atomic under one lock while the platform work happens outside it
- Takes the clock as a parameter rather than reading `DateTime.UtcNow`, which is what makes the 750ms interval rule testable
- 30 tests. The threshold rule, the interval starting at the first message rather than at construction, single-claim on the flush, drain, requeue and the per-chat batch cap
- **Recorded, not endorsed:** a restored message overwrites a newer one queued while the write was in flight. Carried over from the original requeue; the loss is bounded, since the older copy stays queued and the next flush writes it
- `ScheduleOfflineReplayFlushTimer` gained its own lock. The queue lock no longer covers the timer swap, and two threads replacing that field could otherwise dispose a timer mid-callback
- This is the slice of 3.9b the new test project made safe to take: it is the message persistence path, where a mistake compiles cleanly and shows up as messages that silently never land

---

## JidAliasTable under test — and a self-aliasing finding

- 32 more tests (120 total): canonicalization, `IsSelfLinked`, `IsLidLike`, `GetCanonicalSelfPnJid`, and the `Changed` contract including the silence on a restated pair
- **Finding, pre-existing, not fixed here.** The guard in `GetCanonicalJid` is commented "never canonicalize a non-self contact to our own JID". It cannot fire when a contact's LID is aliased straight to our id: the guard's own `IsSelfLinked(normalized)` consults the alias being validated, reports true, and switches the guard off. Confirmed by probe — `GetCanonicalJid` returns our own address for that contact
- The effective protection is upstream, in `WhatsAppService.TryRecordAliasMapping`, which refuses to write such a pair. The guard in the table is narrower than it reads: it only catches an alias that is self-*linked* without being self-*jid*, e.g. a device-suffixed form of our own number. That case is tested and does hold
- **The gap that mattered, now closed:** the startup restore in `WhatsAppService.Connection.cs` wrote persisted aliases into the table directly, normalizing but skipping `TryRecordAliasMapping`. A poisoned pair that ever reached disk came back unvalidated on every launch and merged the contact's chat into the self chat. The restore now drops such an entry through a new `IsSelfPoisoningAliasPair` and logs the count
- Deliberately **not** reusing `RegisterAliasMappings` for the restore. On an empty table every pair counts as new, so it would raise `OnJidAliasResolved` per pair and queue every restored address for an avatar pass — the startup storm the remarks on `RegisterAliasMapping` describe having engineered away
- Deliberately **not** applying the full live validation either. The table is also written by paths that predate it, and rejecting their entries would drop identities that are unusual rather than wrong. Only the self-poisoning case is refused, and that case is already corrupt
- Why the fix works where the in-table guard cannot: it is asked before the entry is inserted, so the table cannot yet offer the alias as evidence for itself
- Both behaviours are pinned by tests that say they are recorded rather than endorsed, so a fix flips a red test instead of silently changing canonical keys
- Separately noted: `_inner` uses the default case-sensitive comparer while `Snapshot()` rebuilds with `OrdinalIgnoreCase`. Writers normalize, and normalization lowercases the server, so it does not bite today — but `Snapshot()` would throw rather than degrade if two keys ever differed only by case

---

## Test project for Unison.Core

- New `tests/Unison.Core.Tests` (net9.0, xUnit). 88 characterization tests, ~30ms. Run with `dotnet test tests/Unison.Core.Tests/Unison.Core.Tests.csproj`
- Covers what phases 3.x moved into Core and left unguarded: `ChatDisplayOrder` (pin/recency/name order, `Reposition`, `SortInPlace`), `GroupNameSyncBlacklist`, `MediaFileExtensions`, `WhatsAppMapper.ToUtc`
- **Characterization, not specification.** They record what the code does today so that 3.9b fails loudly instead of silently. Where current behaviour is arguably wrong it is pinned down and labelled as such — see the substring match in `GroupNameSyncBlacklistTests`
- Two regressions are pinned explicitly: `ToUtc` must not treat `Unspecified` as local (the Brazil UTC−3 +3h strip shift), and `SortInPlace` must raise no `CollectionChanged` when the list is already ordered
- **Deliberately not in `Unison.slnx`.** The solution carries ARM/ARM64/x86 platform configs for the UWP head; adding a net9.0 project to it risks the existing build and deploy flow for no gain. `dotnet test` finds it directly
- Reaches `Unison.Core` only. `ReceiptReader` and `GroupMetadataReader` live in the UWP head and stay uncovered until something moves or the head grows a test story

---

## WhatsAppService extraction — phase 3.3b (derived media renditions)

- New `MediaDerivationService`: WebP to PNG display sibling, platform PNG re-encode, Ogg/Opus to M4A transcode, first-frame video poster — 216 lines out of `.Media.cs`
- Grouped because they share one cause: Windows 10 Mobile ships fewer codecs than the desktop and WhatsApp sends for the desktop. The original payload always stays on disk; these sit next to it
- Takes the concrete `MediaCacheService`, closing the gap 3.3a left open — `MediaTranscoder` encodes into a `StorageFile` it is handed, which a Core interface cannot produce. Both sides are UWP, so nothing is being abstracted away
- DI now registers `MediaCacheService` concretely and maps `IMediaCache` onto the same instance
- Still in the client (3.3c): `Ensure*AvailableAsync`, `EnsureWebPDisplayUriAsync`, `EnsurePlayableAudioUriAsync` — they read, write and persist `ChatMessage`

---

## WhatsAppService extraction — phase 3.9a (chat list order)

- New `ChatDisplayOrder` in `Unison.Core/Helpers`: `Compare`, `Reposition`, `SortInPlace`. Sibling of `ChatMessageOrder`, which already owned the same job for messages
- Out of `WhatsAppService`: `CompareChatsForDisplay`, `RepositionChatForDisplay`, `SortChatsForDisplay` — 122 lines. The client keeps one-line forwards, so no caller changed
- Order rule unchanged: pinned first and by pin time, then last message, then name as tie-break
- `SortInPlace` keeps its first-out-of-place scan; the list is usually already ordered and every `Move` is a collection-changed notification the `ListView` acts on
- Picked as the first slice of 3.9 because it is the half the compiler can vouch for. Persistence, preview reconciliation and the 3.8 appliers all write chat state under the client's locks — that is 3.9b

---

## WhatsAppService extraction — phase 3.5a (receipt reading)

- New `ReceiptReader` + `ReceiptFacts`: parses a `<receipt>` node into status, message ids, chat, participant and group flag, and counts group recipients. Takes `IJidResolver`
- Out of `WhatsAppService.Receipts`: the receipt-type mapping, id collection, chat/participant extraction and the recipient count — `HandleMessageReceiptAsync` went from 74 lines to 33
- Unknown receipt types are still dropped rather than promoted to delivered, now in one named place
- Recipient counting is deliberately **not** `GroupMetadataReader.CountMembers`: that counts the roster including the account itself, which would set a target receipts can never meet and groups would never show as read
- `CountRecipients` returns `int?` so "no group in the response" stays distinct from "a group of nobody" — the client caches the second and retries the first, as before
- Still in the client: `RegisterGroupReceipt` and the recipient-count cache, both under `_messageStateLock`. Moving them is 3.9

---

## WhatsAppService extraction — phase 3.7a (JID alias table)

- New `JidAliasTable` in `Unison.Core/State`: the LID/PN map plus the rules that read it — `GetCanonicalJid`, `IsSelfLinked`, `IsSelfJid`, `IsLidLike`, `GetCanonicalSelfPnJid`, all moved verbatim
- Out of `WhatsAppService`: the nested `NotifyingJidAliasMap`, `IsSelfLinkedJid`, `IsSelfJid`, `IsLidLikeJid`, `GetBaseUserPart`, `GetCanonicalSelfPnJid`, `GetCanonicalForLidLikeSWhatsappJid` — 469 lines. The client keeps one-line forwards, so no call site changed
- `JidResolver` reads the table directly instead of wrapping the client; only `Self` still goes to the session, and through `IWhatsAppService` rather than the concrete class
- `IJidResolver` gained `IsSelfLinked`; `GroupMetadataReader` drops the two delegates from 3.2a and takes the resolver
- The table learns the account via `BindSelf(Func, Func)` — the own LID is written in place on the auth state after pairing, so a snapshot would miss it and the self-poisoning guards would stop firing
- **Not** folded into `LidMappingStore` as originally planned: that store is async while canonicalization is synchronous and sits behind XAML bindings, and the two disagree on key shape (user part vs. whole JID). Reconciling is 3.7b, now a storage swap behind this seam

---

## WhatsAppService extraction — phase 3.3a (media cache)

- New `IMediaCache` / `MediaCacheService` over `LocalFolder/MediaCache/{Images,Audio,Documents,Video,VideoPosters}`: `SaveAsync`, `TryGetUriAsync`, `TryReadAsync`, `SanitizeFileBase`
- New `MediaFileExtensions` (Core, pure) owns MIME to file extension for image / audio / video / document, plus the Ogg-Opus predicates
- Out of `WhatsAppService.Media`: `SaveImageBytesToCacheAsync`, `SaveAudioBytesToCacheAsync`, `SaveVideoBytesToCacheAsync`, `SaveDocumentBytesToCacheAsync`, `TryGetCachedImageUriAsync`, `TryReadCachedImageBytesAsync`, `SanitizeCacheFileBase` and the four `Get*FileExtension` helpers — 217 lines
- `SaveAsync` takes `reuseExisting`, preserving a difference the old call sites had on purpose: images and videos keyed by message id skip the rewrite, documents / posters / transcodes do not
- Still in the client: download orchestration (`Ensure*AvailableAsync`), WebP display conversion, the Ogg-Opus transcode and the video poster. The transcode keeps its own folder handling because `MediaTranscoder` encodes into a `StorageFile`, which a Core interface cannot express
- Known duplication left alone on purpose: `OggOpusToWavConverter`, `OggOpusHandlerService` and `HistoryThumbnailMaterializer` still build the same folders by hand

---

## WhatsAppService extraction — phase 3.2a (group protocol reading)

- New `GroupMetadataReader` turns a `w:g2` response into plain objects: subject, announce-only, member count, participant drafts, my participant role, and the picture-lookup candidate order
- It also took the roster list algebra (`RosterJidSetsEqual`, `MergeInPlace`) and the group-id placeholder test. `GroupListingEntry` and `GroupMemberDraft` moved out of the client with it
- Holds no socket, no chat state, no dispatcher — the first part of the group cluster that can be exercised without the UI thread
- Out of `WhatsAppService`: `ReadGroupMemberDrafts`, `CountGroupMembers`, `FindGroupNode`, `ExtractGroupSubject`, `ResolveMyGroupRole`, `ParseParticipantAdminRole`, `NormalizeGroupJidCandidate`, `GetGroupMemberPictureCandidates`, `IsGroupIdPlaceholder`, `RosterJidSetsEqual`, `MergeGroupMembersInPlace` — 383 lines net
- The reader takes canonical-JID and is-self as functions instead of `IJidResolver`, because self-recognition reads the PN/LID alias table the client still owns until 3.7. Reimplementing it would have silently changed the role the composer trusts in announce-only groups
- Applying metadata to chat rows stays in the client: it is blocked on 3.6 (`ContactNames`), 3.7 (alias table) and 3.9 (`Chats` + persist), not on itself

---

## WhatsAppService extraction — phase 3.1b (avatar fetch)

- New `IUsyncGate` / `UsyncGate` replaces the client's private `_usyncLock`. Contact name resolution and profile picture lookups share one rate-limited directory surface, so they keep sharing one gate now that they are moving to different owners
- The gate hands out a disposable lease, collapsing the `WaitAsync` / `lockTaken` / `Release` triple at all five call sites — two of which swallowed `ObjectDisposedException` and `SemaphoreFullException` by hand
- New `AvatarFetcher` owns wire-and-disk: candidate sweep, high-resolution fetch, download. It reaches the socket via `IWhatsAppSessionProvider` and touches no chat state
- Out of `WhatsAppService`: `FetchBestProfilePictureResultAsync`, `GetProfilePictureAsync`, the high-resolution group loop. `GetProfilePictureUrlAsync` is now a one-line forward
- Candidate resolution stays in the client: the PN/LID table is 3.7's, and injecting `IJidResolver` into the fetcher would close a DI cycle
- Still in the client: applying a result to a `ChatItem` (3.9), the group-metadata avatar fallback (3.2), and `ShouldDeferAvatarFetch`, which is history gating rather than avatar policy

---

## WhatsAppService extraction — phase 3.1a (avatar cache)

- New `IAvatarCache` / `AvatarCacheService`: `TryGet`, `SaveAsync`, `DeleteIfCached` over `LocalFolder/MediaCache/Avatars`
- Out of `WhatsAppService`: `BuildSafeAvatarFileName`, `TryGetCachedAvatarUri`, `DownloadAndCacheAvatarAsync`, the static `AvatarHttpClient`, and the file delete inlined in `MarkAvatarImageLoadFailed`
- Callers pass an `AvatarVariant` (`Preview` / `HighResolution`) instead of a `"_high"` filename suffix
- `ProfileFacade` takes the cache directly, so `CacheRemoteAvatarAsync` left `IWhatsAppService`
- Avatar **fetch** policy is unchanged and still in the client; only the storage moved

---

## WhatsAppService extraction — phase 2 (invert `Attach*`)

- `WhatsAppService` reports instead of calling up: new `OnStreamError`, `OnInvalidSessionSuspected`, `OnLiveStatusReceived`, `OnBackgroundHistorySyncBounced`, `OnAvatarCached` and `OnJidAliasResolved` on `IWhatsAppService`, each subscribed by the façade that owns the subject
- `AttachConnectionService`, `AttachStatusService` and `AttachHistoryService` removed; `AttachContactService` reduced from nine call sites to the two deferred-startup-maintenance ones
- Contracts lost the notify-in doors whose only caller was the client: `IConnectionService.NotifyStreamError` / `NotifySuspectedInvalidSession`, `IStatusService.TryIngestLiveAsync`, `IHistoryService.NoteBackgroundHistorySyncBounce`, `IContactService.ClearAvatarAttempted`
- `StatusFacade` now takes `IWhatsAppService` so it has something to subscribe to
- Dead branch removed: `ApplyGroupMetadataFromResponseAsync` had a `hydrateAvatars` parameter both call sites passed as `false`
- `AttachMessageService` and the three store attaches stay — those calls return values or interleave with client state, so they move with phases 3.2 / 3.4 / 3.8 / 3.9 / 3.10
- No behaviour change: the reports were already fire-and-forget with their failures swallowed

---

## WhatsAppService extraction — phase 1 (UI frontier)

- ViewModels and views no longer take `IWhatsAppService`: `ShellViewModel`, `ChatListViewModel`, `ChatDetailViewModel`, `ChatDetailInfoViewModel`, `DebugViewModel`, `ChatDetailInfoViewModelFactory`, both `ChatDetailView` code-behinds, `ChatAvatarControl`
- New `IGroupService` / `GroupFacade`: send permissions, roster hydrate, high-quality group avatar (forwards to the client until phase 3.2)
- `IChatService` gains active chat, unread total, list-row persist and SQLite preview reconcile; `IHistoryService` gains the initial-sync counters and `PreferFrugalSyncBudget`; `IConnectionService` gains the startup order and `IsConnected`; `IContactService` gains `PhoneContactNamesByJid` and `MarkAvatarImageLoadFailed`
- Verbose logging toggle moved to `IDiagnosticsConsole` → `IRuntimeDiagnostics` (not `IDebugSendService`, which is `#if DEBUG`-only)
- `WhatsAppService.Instance` fallback removed from `ChatAvatarControl`; `AttachUiDispatcher` moved out of `BootView` / `MainView` into `App.ConfigureServices`
- No behaviour change: every member still runs where it did, only the caller's address changed

---

## Frugal sync budget (universal)

- Removed `ForceDesktopSyncBehaviorOnMobile`; timings follow `PreferFrugalSyncBudget` (memory ≠ Low, or Mobile while catalog/sync is heavy)
- Chat list: longer refresh debounce + capped Moves per turn under frugal (continue on next tick)
- Automatic FULL_HISTORY catch-up: short ~1.5s quiet floor for both frugal and generous (not a 10s frugal-only delay); manual wipe unchanged
- Avatar batches: 4 + viewport-priority ordering when frugal; generous keeps larger batches
- **Disk avatar hydrate** runs right after catalog load / at the start of deferred maintenance (before quiet, memory gate, and history catch-up); network fetches stay behind history
- Background history toast: bounce counter in `HistoryFacade` (no mid-session reset); toast once when bounce &gt; 2 and the window is not visible
- FULL_HISTORY continue: idle **35s** (frugal **45s**), poll **8s**, reconnect delay **12s**, cooldown **15s**
- Catch-up pagination insists while receiving: after each quiet lot, adjacent FULL_HISTORY on the live socket (soft-reconnect only as fallback); offline-drain re-evaluates on every release while catch-up is active; empty tip-fresh drains still retry until stagnant

---

## Group author names on first open

- Bubbles: do not cache short-JID placeholders; drop bad cache/hints so roster/Person can win; re-run layout on `DisplayNamesUpdated` and on `MentionLookup` (in-place roster merge)
- Strip: push-name bare keys only for PN (`@s.whatsapp.net`); `ChatAuthorProjection` only replaces unusable strip labels (not a random other name)
- **Phone-as-name:** digit-only labels (≥7) are not usable display names — stops LID participants sticking on the phone number until leave/reenter, and lets the strip upgrade when a real name arrives

---

## Shell apply on toast / resume (Mobile Settings)

- Toast activation skips `OnLaunched`; now calls `ApplyFromSettings` after DI so strategy/Theme.xaml and the pending “Shell applied” toast run when reopening via notification
- Same apply on `OnResuming` (process often survives shell-change `Exit` on W10M)

---

## Phone call from chat info (tel:)

- `CallPhoneCommand` on `ChatDetailViewModel` / `ChatDetailInfoViewModel` (1:1 + member): confirm dialog, then `tel:+digits` via `IUriLauncher`
- Info phone row: phone icon + accent hyperlink number (same command)
- Strings: `ChatDetail_CallPhoneTitle` / `Body` / `Confirm` in all locales

## Chat-list pins on cold load

- `RefreshVisibleChats` applies ChatStore pin/mute before sort (was missing → pins appeared only after opening a chat)
- Attach awaits `ChatStore.WarmAsync`, then re-applies + re-sorts; canonical-JID fallback when the pin row key differs from the list JID

---

## Unison ChatDetail / Chats pages (W10M-safe split)

- Separate Unison shell pages under `Shell/Unison/Views/` (`ChatsView`, `ArchivedChatsView`, `ChatDetailView`) — own visual trees, shared `ChatDetailViewModel`
- `UnisonThemeStrategy` navigates to Unison Chats/Archived; WhatsApp keeps `UI/Views`
- Unison detail: header `ShadowOpacity=0`; full-height left `DropShadowPanel` cast (same blur/opacity as former top shadow)
- `IChatDetailSurface` / `IConversationShellPage` so templates and MainView resolve either shell without wrapping views

---

## Status checkmarks via UnisonIcons font

- Added `EA03` (single check) and `EA04` (double check) to `UnisonIcons.ttf`; regen: `scripts/icons/generate-unison-icons.ps1`
- Message footer + chat-list preview use `FontIcon` with theme brushes (`ChatDetailStatusCheck*`, `ChatListStatusCheck*`) so Unison read ticks stay white on green (no blue PNG washout)

---

## Unison chat list: edge-to-edge rows

- `WhatsAppChatListItemStyle` in Unison theme: `CornerRadius 0`, horizontal margin `0` (keeps `0,2` vertical) for future swipe

---

## Unison light sent bubble `#79DB8B`

- Light theme sent bubble (and matching received media-circle fill / sent reaction chip) use `#79DB8B`

---

## Unison sent media button glyph `#00B090`

- Sent-bubble media circle glyph `#00B090`; background is a lighter gray (`#4A4A4A` dark / `#E8E8E8` light) for contrast

---

## Unison media circle buttons (audio + image/video/doc)

- Renamed `UnisonAudioCircleButtonStyle` / audio brushes → `UnisonMediaCircleButtonStyle` / `ChatDetail*MediaButton*Brush`
- `ChatMediaCircleButtonHost` + `UnisonMediaCircleButton` shared by audio, image, video, and document download
- WhatsApp image/video keep dark ellipse via `UseOverlayChrome`; Unison always uses the brand 30×30 circle

---

## Unison sent bubble `#007862`

- Sent bubble (and matching audio/reaction tokens) use `#007862` across Unison light/dark
- Audio buttons keep swap pattern: sent glyph / received circle fill track the sent bubble color

---

## Unison dark audio / sent bubble colors

- Unison round audio buttons **30×30**
- Dark normal: sent circle = received bubble + **glyph = sent bubble** (`#005C4B`); received circle = sent bubble + white glyph
- Keeps Unison round button size **30×30**
- PointerOver/Pressed: Unison green fill + white glyph

---

## Unison sent reactions: left-aligned

- Sent reaction chips use `ChatDetailSentReactionChipButtonStyle`: Unison **Left** (clears bottom-right tip); WhatsApp stays **Right**. Received chips unchanged (right of gutter / under bubble).

---

## Shell split: Unison vs WhatsApp audio chrome

- Dedicated Unison controls (`UnisonChatAudioBubbleBar`, `UnisonChatAudioActionButton`, `UnisonAudioCircleButtonStyle` + audio brushes only in Unison theme)
- WhatsApp keeps icon-only `ChatAudioBubbleBar` / `WhatsAppIconButtonStyle`
- Shared templates use hosts that **create** the active shell control (no Transparent brush stubs, no shared morph style)
- `ShellUi` + `ChatAudioTransportPresenter` shared helpers; bubble chrome host uses `ShellUi` too

---

## Unison audio buttons: round brand colors

- Play / download audio buttons are round (`UnisonAudioCircleButtonStyle`)
- Light + dark (for now): received = Unison green fill + white glyph; sent = white fill + green glyph

---

## Unison tips: first received, last sent

- Received (1:1 + group): tip on **first** of run — 1:1 up, group left toward avatar
- Sent (1:1 + group): tip on **last** of run, **below** (group no longer uses top-right side tip)

---

## Unison group tips: right triangle

- Group side tips were isosceles (`L0,6` mid-point); now right-triangle Paths like 1:1 (received left / sent right)

---

## Message runs: no mid-sequence Unison tips

- 1:1 sequences no longer split when `ParticipantJid` is empty vs LID vs PN — only the **last** bubble keeps the tip
- Group runs still match on normalized participant / sender name; default `IsRunEnd` is false until layout runs

---

## Chat list pins stay on top during sync

- Batch release applies ChatStore pin/mute **before** SortForDisplay (was sorting unpinned, then ApplyTo too late)
- While the list is already full mid-sync, VisibleChats is re-ordered in place so tip updates cannot bury pinned chats until you open one
- PN/LID dedupe carries `IsChatPinned` / `PinnedTimestamp` onto the surviving row

---

## Unison bubbles: tip on last of run, flush edges

- Unison tip only on **last** bubble of a consecutive run (`IsRunEnd`); WhatsApp still uses first (`IsRunStart`)
- Path tips flush to the bubble edge (no left/right/top inset)

---

## Unison bubbles: group vs 1:1 tails + preview reconcile crash

- Unison tails: **1:1** received tip up (top-left), sent tip **below** pointing down (right); **group** received tip left toward avatar, sent tip right at top
- `FindNewestInMemoryForChat` snapshots `MessagesByChat` / message lists so concurrent unload no longer throws mid-enumerate during SQLite preview reconcile

---

## Unison shell: square message bubbles

- New `UnisonMessageBubbleChrome`: **CornerRadius 0**, Path tails (received **top-left up**, sent **bottom-right down**); WhatsApp keeps rounded `MessageBubbleChrome`
- `MessageBubbleChromeHost` picks chrome from `SelectedShell` so templates stay shared

---

## Settings: Notifications section + toast sounds

- New **Notifications** settings section (glyph `E91C`) in Unison and WhatsApp shells; system notifications toggle moved out of General
- **Message notifications** / **Group notifications** ComboBoxes persist `NotificationSound` (`SystemDefault` for now); toast audio reads those keys (`Notification.Default`)
- Catch-up continue idle shortened to **15s** (poll 5s, reconnect delay 6s) for faster next-lot soft-reconnects

---

## FULL_HISTORY catch-up: faster continue cycles

- Idle quiet before continue: **35s** (was 90); poll **8s**; soft-reconnect delay **12s** (was 45); cooldown **15s**
- Max continue rounds raised to **60** so deeper backlogs can finish under the shorter cycle (~47s wait vs ~135s)
- Same path helps reconnect catch-up and long initial/history catch-up while the tip is still advancing

---

## FULL_HISTORY catch-up: continue soft-reconnect

- After a quiet FULL_HISTORY lot, compare the newest tip watermark: if still stale and the tip is advancing, **soft-reconnect** for the next offline batch while keeping **Synchronizing history…**
- Stop automatically after **2** stagnant cycles (tip did not move) or max continue rounds; enrichment then runs normally
- Replaces idle-abort → failure reconnect (20 min cooldown) as the primary deep-catch-up path

---

## FULL_HISTORY catch-up: progress-aware idle abort

- Replaced the fixed **2-minute** post-ack `full-history-no-payload` abort with an idle watchdog: abort only after **5 minutes without progress** (tips / SQLite chunks / offline apply / ack), polled every 20s; absolute hard timeout raised to **15 minutes**
- Progress stamps reset the idle clock; diagnostics journal adds `catch-up-watchdog-*`, `catch-up-progress`, `catch-up-idle-abort`, `catch-up-hard-timeout`
- Snapshot now shows FULL_HISTORY ack + last progress reason/time/signal count

---

## FULL_HISTORY catch-up banner + mobile diagnostics dialog

- After a freshness `FULL_HISTORY_SYNC_ON_DEMAND` request, the chat-list banner sticks on **Synchronizing history…** (`phase:historycatchup`) and ignores enrichment clears until SQLite quiet-finalize / idle abort / hard timeout / reject
- Hold or right-click the **Chats** header (same gesture on the login QR) opens a runtime diagnostics ContentDialog: snapshot + recent journal, **Save to disk** writes under `LocalState/Diagnostics` (picker fallback still available via Debug page export)
- Snapshot fields now include FULL_HISTORY pending id/trigger, catch-up banner latch, last history sync type/time, and SQLite chunk accumulation

---

## History SQLite delta apply

- History sync chunks no longer blindly rewrite every chat/message already in SQLite
- **Chats (`history_chat_preview`):** preload light lifecycle/tip columns; insert new JIDs fully; existing rows only update archived/deleted flags and tip when the incoming last message is newer
- **Messages (`history_message`):** `PreferDeltaSkipExistingBodies` preloads MessageIds for touched chats and skips existing bodies; pins / reactions / revokes still apply
- UI reload (`MessageChatJids`) only covers chats that actually got a new body or a side effect

---

## Reconnect: messages before names/groups

- After offline drain, post-replay work is **message-only** (SQLite Last Message reconcile); USync / groups / avatars no longer run on that path
- If freshness is still stale, reconnect requests `FULL_HISTORY_SYNC_ON_DEMAND` and **holds** name/group enrichment until that heavy sync (or until idle/hard abort)
- When already fresh, enrichment runs once after messages settle; freshness also reads `ChatItem.LastMessageTimestampUtc` so cold start is not stuck on empty `MessagesByChat`

---

## IJidResolver (WhatsAppService extraction, phase A)

- New `IJidResolver` in Core (`GetCanonicalJid`, `TryGetAlias`, `Self`); UWP `JidResolver` wraps the live client table
- Core helpers (`SelfIdentity`, `GroupParticipantLookup` / `GroupParticipantResolver` + `ParticipantResolutionContext`), ViewModels, UI (`ChatDetailView`, `ChatsView`, `ArchivedChatsView`, `CommentRichService`), and façades/helpers under `Contacts/` / `ChatFacade` / `MessageFacade` ask the resolver instead of `IWhatsAppService`
- `IContactService.ResolveDisplayName` added so mention/participant name lookup does not need the client
- `GetCanonicalJid` and `JidAlias` removed from `IWhatsAppService` (table stays on the concrete client until a later phase)

---

## Archived chats + persisted lifecycle

- `history_chat_preview` schema v6 persists `ChatStatus` (`Active`, `Deleted`, `Archived`) while retaining `DeletedAtUtc` for delete/revival ordering
- History bootstrap maps `Conversation.Archived`; inbound `ArchiveChatAction` persists archive/unarchive immediately
- New `archived` shell route uses standalone `ArchivedChatsView` (own XAML + master-detail layout, `ChatListScope.Archived`); shares `ChatListView` / `ChatDetailView`; active and archived lists update when status changes

---

## Shell strategy navigation (`feature/shell-strategy`)

- `NavigationDestination` enum in Core; `INavigator` takes destinations (not raw strings) for root/shell
- **Settings:** `OpenSettings()` — Unison page; WhatsApp `SettingsDialog`. Phone handset (`IsMobile && !Continuum`): `FullSizeDesired` + no `BackgroundElement` sizing (Imgur); desktop keeps 600/800 chrome + Overlay/Inline
- Other shell sections still use the strategy page map (`Chats` / `Status` / `Debug` stay under shared `UI/Views`)
- `IShellNavigationStrategy` + `ShellThemeService` own the Unison vs WhatsApp maps alongside chrome

---

## Delete chat (app state + local tombstone)

- Outgoing **`DeleteChatAsync`** on `IWhatsAppSocket` / `SocketBridge` → `AppStatePatchFactory.DeleteChat` (RC14 `chatModify({ delete })`)
- **`IChatService.DeleteChatAsync`** / `ChatFacade`: patch first (with message range), then local wipe; offline or empty timeline stays local-only
- Incoming / local wipe: `ApplyAppStateDeleteChatAsync` writes `ChatStatus.Deleted` plus `history_chat_preview.DeletedAtUtc` (schema v6) and deletes `history_message` for PN/LID keys so a restart does not resurrect the row
- Upsert of previews **keeps** the tombstone unless the incoming tip is newer than the deletion (new message brings the chat back)
- UI: list context menu, chat overflow (1:1 + group), and chat-info green bar (**Apagar conversa** after the two pin actions, 1:1 + group) — all confirm via `ChatDeletionPrompt` (strings in every shipped locale)

---

## Static UI copy: View → `x:Uid` (not ViewModel Loc)

- Pin/unpin and mute menus: two `MenuFlyoutItem`s with `x:Uid`; Opening only toggles Visibility (UWP MenuFlyout bindings are unreliable)
- Chat info pane: section labels, pivot headers, empties, ToggleSwitch On/Off, app-bar pin labels via `x:Uid` + Visibility on bools (`IsWidgetPinned` / `IsChatPinned`)
- Login Show/Hide log and Enable/Disable log: paired buttons + Visibility
- About description/branch and image/video download/share tooltips: `x:Uid`
- Left in ViewModels: presence, sync progress, dialogs, formatted counts, bubble copy

---

## German (`de-DE`) locale

- New UI pack `Strings/de-DE/Resources.resw` (parity with `en-US`; download draft + 92 missing keys filled)
- Registered in `AppLanguage.German = 9`, `AppLanguageInfo`, `Package.appxmanifest`, and `AppxDefaultResourceQualifiers` / `PRIResource`

---

## ViewModel slim-down (helpers)

- **`GroupParticipantLookup`** owns roster/name/avatar/1:1 indexes previously inlined on `ChatDetailViewModel`; VM keeps thin wrappers (`RebuildParticipantLookup`, `ResolveParticipantContactUri`) and timeline Mentions refresh
- **`MessageRunLayout`** owns run chrome, date chips, sender/quote labels, and contact slots; midnight refresh only rewrites separators
- **`SelfIdentity`** centralizes “is this JID me?” for You/Você labels (used by the participant lookup)
- **`ChatListDisplayOrder`** owns PN/LID dedupe + pin/timestamp/name sort; `ChatListViewModel` delegates instead of duplicating the merge logic
- Collaborators stay VM-owned (no new DI interfaces for these helpers)

---

## Bubble pin menu + clock format (i18n / Settings)

- Message long-press **pin / unpin** labels come from `.resw` (`ChatDetail_UnpinMessage`, `ChatDetail_PinFor24Hours`, `ChatDetail_PinFor7Days`, `ChatDetail_PinFor30Days`) in every shipped locale — no hardcoded PT-BR in `ChatDetailView`
- Settings **Customization:** clock after device time-zone conversion is **24-hour** or **12-hour (AM/PM)** (`TimeFormat` / `LocalSettingsConstants.TimeFormat`). Storage and tip compare stay **UTC**; only UI clocks (`WhatsAppMapper.FormatClock` / `LocalTimeConverter`) read `WhatsAppMapper.CurrentTimeFormat`
- **Fix (message pin persistence):** live pin/unpin now writes `history_message` immediately via `UpsertPinsAsync` (PN+LID keys + MessageId fallback). Body upserts preserve an existing pin unless the row already carries `IsPinned=true` or `WritePins` clears it — history sync `InsertOrReplace` no longer wipes the banner after a successful pin
- **Fix (chat-list pin persistence):** `ChatStore.UpsertAsync` already saved `IsChatPinned`, but `ApplyTo` ignored it (comment said “history is source of truth” while `history_chat_preview` has no pin columns). `ApplyLocalFields` now restores chat-list pin from SQLite on list hydrate so a restart does not wait for the next `pin_v1` app-state sync

---

## Chat list: Last Message stays in sync with SQLite

- **Rule:** load newest `history_message` for the chat by **TimestampUtc** (PN+LID keys); if that tip’s **MessageId** differs from `ChatItem.LastMessageId` (or body/fromMe), swap the strip — never on a strictly older timestamp
- **`LastMessageId`** on `history_chat_preview` (schema v4). No WhatsApp history resync: first reconcile after upgrade stamps Ids from `history_message` (ALTER COLUMN + backfill)
- **Startup:** reconcile Last Message **before** name/photo resolution
- Reconcile also considers in-memory tips; opening a chat picks newest tip by timestamp then reconciles
- **Fix (UTC kind):** `ChatMessageOrder.ToComparableUtc` now matches `WhatsAppMapper.ToUtc` — SQLite `Unspecified` is UTC wall-clock, not local. The old `ToUniversalTime()` path shifted Brazil UTC−3 by **+3h** into `LastMessageTimestampUtc`, so the strip looked “newer” than the real tip and reconcile kept the stale Last Message. Reconcile force-applies the chosen tip so already-poisoned strips heal
- **Sent checkmarks** on the Last Message strip follow `LastMessageSendState` (same send-state vocabulary as bubbles)

---

## Chat detail: bubble cost (layout, tree, decode)

- **Participant resolve no longer walks every chat per bubble.** `RebuildParticipantLookup` indexes 1:1 avatars/names once; `GroupParticipantResolver` uses that map instead of scanning `Chats`. Roster `AvatarUrl` PropertyChanged patches visible `ContactUri` as hydrates land
- **`MergeTimelineFromService` is O(n)** via an id→row dictionary (was FirstOrDefault per service message). Midnight date chips only rewrite separator fields — no full run/avatar pass
- **Message templates use `x:Load`** for quote, media grids, sticker, caption, audio, document, body, and read-more — text bubbles no longer build 300×300 download trees. Dead `MessageBubbleChrome` ContactUri/ShowContact bindings removed
- **`StringToImageSourceConverter` caches** BitmapImage by URL+decode width (cap 96). Quote/document/`CanExpand` getters on `ChatMessageViewModel` are memoized. Unused `ChatMessage.ReactionChips` getter removed; no-op `FillTimelineThumbnailsAsync` gone

---

## Reactions: back to one path for Mobile and desktop (revert of the summary mode)

- **Timeline open loads the reactor rows again.** `AttachReactionsAsync` fills `HistoryMessage.Reactions` with one batched `ChatJid IN (…) AND MessageId IN (…)` query per 80 ids, explicit columns, oldest reactor first. Gone: `ReactionSummarySelectSql`, `COUNT(*)` / `GROUP_CONCAT` aggregation, `ReactionSummaryRow` / `ReactionEmojiRow` and the in-process fallback
- **One shape in the models.** `HistoryMessage.ReactionTotal` / `ReactionSummaryText` removed; `ChatMessage.Reactions` is the single source for `HasReactions` / `TotalReactions` / `ReactionsDisplayText` / `ReactionChips`, so `ApplyReactionSummary` and `ReactionsBuilder.BuildEmojiLineFromSummary` are gone. `ReactionMapper` always edits the list (no `SoftApplyToSummary`)
- **`AreReactionDetailsLoaded` kept, with a narrower meaning:** true only when the list came from the store. It is what scopes the reaction `DELETE` in a live upsert, so a live-only object still cannot wipe stored reactors
- Cost is back where it was before the optimization: opening a big group reads every reactor of the page (still one query per batch, not N+1)
- Unchanged from the previous fix: on-demand threshold follows `_sqlOpenPageSize`, and live reaction envelopes persist additively via `UpsertReactionsAsync`

---

## Reactions chips missing on Mobile: live upsert was deleting the rows (fix)

- **Live upsert no longer clears reactions of chip-summary rows.** `HistoryMessageWriteBatch.ReactionOwnerMessageIds` lists only the ids whose reactor rows the batch actually carries (`AreReactionDetailsLoaded`); `ClearReactionsForMessages` deletes just those. Before, any receipt/pin/state flush of a summary-only row ran `DELETE FROM history_message_reaction` and rewrote nothing, so `COUNT(*)` was 0 on the next open
- **Timeline merge carries the summary.** `ApplyLiveFieldsTo` assigned only the reactor list, never `ReactionsDisplayText` / `TotalReactions`, so a row already on screen could never receive a chip from a later SQL page — `HistoryMessageMapper.CopyReactionState` now applies details or summary (and never blanks a chip a partial read cannot confirm)
- **On-demand threshold follows the page size** (`_sqlOpenPageSize - 5`): the fixed `40` meant the 30-row Mobile page was always "thin", so every chat open asked the phone for history and ran an extra sync/merge/persist cycle — the cycle that tripped both bugs above on Mobile and never on desktop (50-row page)
- **Live reaction envelopes are durable again.** `IHistoryMessageStore.UpsertReactionsAsync` writes the single reactor row additively (empty emoji still removes it), so a reaction landing on a summary-only bubble survives a restart and can even arrive before its parent message
- Reaction rows already deleted on device do not come back on their own; they return with the next reaction, on-demand chunk, or resync (history-sync persist is additive)

---

## Reactions chips missing on Mobile (fix)

- Live/client rows winning the open merge dropped SQLite reaction summaries — `CopyReactionsIfMissing` keeps the chip when the winner has none
- Reaction attach falls back to an explicit `MessageId, Emoji` query + in-process tally when `GROUP BY` / `GROUP_CONCAT` fails or returns empty (common on older Mobile SQLite)
- `COUNT(*)` mapped as `long`; `GROUP_CONCAT` no longer uses `DISTINCT` (optional; fallback still dedupes)

---

## Sync StatusBar: no sticky settling / “0 of N” over open chats

- Opening a chat (`SetActiveChatJid`) clears the global sync banner so Mobile StatusBar does not keep “Finishing startup…” / list enrichment over chat detail
- List enrichment phases (`settling` / `names` / `avatars` / `groups` / `lowmemory`) are suppressed while a conversation is active; work still runs in the background
- Early exits from post-replay / background resolution / cancelled quiet-wait always `RaiseSyncStatus(null)` so settling cannot stick forever
- Avatar batch no longer reports `0 of N`; progress starts after the first completed fetch. UI also strips zero-current counts to bare phase text

---

## Reactions: summary on open, details on dialog (no SELECT *)

- Timeline attach uses `GROUP BY MessageId` with `COUNT(*)` + `GROUP_CONCAT(DISTINCT Emoji)` instead of loading every reactor row
- Bubble chip binds cached `ReactionsDisplayText` / `ReactionTotal`; full rows load in `MessageReactionsViewModel` via `GetReactionsForMessageAsync` (explicit columns)
- Live reaction updates on summary-only bubbles soft-adjust the chip without wiping other reactors; dialog always reloads from SQLite
- Pinned / media history queries use `TimelineSelectSql` (no `SELECT *`)
- **Fix:** dropped `GROUP_CONCAT(DISTINCT …, ' ')` (needs SQLite 3.44+); that SQL failed on UWP/Mobile and aborted the whole history page, leaving only the list-preview placeholder. Summaries now use comma separator; attach is try/caught so reactions never block the timeline

---

## Mobile performance: timeline windows, selective avatars, roster merge

- **Timeline windows by device** (`ISystemInfoProvider`): chat open UI window is **30/80** on Mobile vs **50/150** on desktop; SQLite open/load-more pages are **30/20** vs **50/30** (`ChatDetailViewModel`, `MessageFacade`)
- **Group member avatars not on open**: `RefreshGroupSendPermissionsAsync` uses `hydrateAvatars: false`. Visible bubble authors hydrate via `HydrateGroupMemberAvatarsForJidsAsync` / `GroupRosterPolicy.HydrateVisibleAsync` (no full-roster next-batch). Full roster hydrate waits for the Members pivot (`EnsureMembersAvatarsHydratedAsync` + `IsMembersAvatarsLoading` progress)
- **Roster diff**: when metadata returns the same JID set, `ApplyGroupMembersToChat` merges name/avatar fields in place instead of replacing `GroupMembers` (avoids PropertyChanged relayout)
- **Mobile `CacheLength`**: message `ItemsStackPanel.CacheLength = 0.5` after list load / chat open (default is much higher)
- **Selective `RefreshMentions`**: run layout only refreshes bubbles with `HasMentions` (skips the common no-@ case)

---

## Lighter “Loading photos…” batch (Mobile)

- Avatar batch no longer calls `SchedulePersist` after every download — one debounced write at the end of the batch
- Sync-status banner updates are throttled (every few items + start/end) instead of rewriting the StatusBar on each photo
- `HydrateCachedAvatarUris` probes disk off the UI thread and applies URIs in one dispatcher pass
- Startup batch fetches preview only (`fetchHighQuality: false`); high-res group art waits for visible-row refresh
- Mobile uses a smaller batch (8) and a shorter inter-request delay (400 ms) than desktop

---

## Protocol thumbs behind the download placeholder

- History `_thumb` URIs map to `ThumbnailUri` (images) / `VideoPosterUri` (video), not full `ImageUri`/`VideoUri`, so `NeedsImageDownload` stays true and the bubble can still offer CDN download
- Sent/received download overlays show the protocol thumb (or video poster) under the download button; the generic placeholder glyph only appears when no thumb is on disk

---

## Transparent message ListViewItem (no white recycle flash)

- Timeline `MessageListView` used the default opaque `ListViewItem` chrome, so virtualization recycle flashed white blocks over the tiled wallpaper while scrolling up. Containers are now a transparent `ContentPresenter`-only template (same idea as Unigram’s wallpaper-friendly history items); the list itself is `Background="Transparent"`

---

## Timeline load progress + scroll lock

- `IsLoadingMore` already gated load-more (`CanLoadMore`); first open now sets `IsLoadingMessages` via `BeginLoadingMessages` / `EndLoadingMessages`. `IsTimelineBusy` drives a 2px indeterminate `ProgressBar` on the bottom edge of the chat header
- While busy, vertical scroll on the message list is disabled (and `ViewChanged` ignores load-more) so Mobile does not stack flings on top of materialization; scroll is restored when the load finishes

---

## Dropped MediaThumbnailBase64 from SQLite

- Removed the fat `MediaThumbnailBase64` column/property from `history_message`, `history_status`, `ChatMessage`, mappers, and UI. Protocol thumbs live only as `MediaCache/Images/*_thumb` URIs (`MediaLocalUri` / `MediaPosterUri` / `ThumbnailUri`)
- On init, stores attempt `ALTER TABLE … DROP COLUMN MediaThumbnailBase64` (schema message **7**, status **2**). Chat-info preview is URI-only; `Base64ToImageSourceConverter` deleted

---

## History thumbs on disk + light group participant lookup

- History sync no longer stores protocol `jpegThumbnail` as base64 in `history_message`. Bytes are written to `MediaCache/Images/*_thumb` and the URI goes on `MediaLocalUri` / `MediaPosterUri` (full media is never overwritten by a thumb). Timeline open skips the fat second thumbnail query
- Opening a large group no longer runs `ResolveDisplayName`/`ResolveAvatar` for every roster member. `RebuildParticipantLookup` only indexes names/avatars already on the roster; the full resolver runs on demand for JIDs that appear on visible bubbles. `PersonGroup` roster persist uses one transaction instead of N async inserts

---

## Chat open: fewer SQLite round-trips + participant lookup cache

- Opening a conversation used to call `GetForChatAsync` once per PN/LID/canonical key (timeline + thumbs + reactions each), then resolve every group author name by walking the roster. `GetForChatKeysAsync` loads with `ChatJid IN (...)` in one query; open page size is **50** (matches the UI window). Live `ChatMessagesChanged` uses `LoadRecentMessagesForSyncAsync` (RAM + 30-row SQL tail, no pinned/pending extras)
- `ChatDetailViewModel` builds `participant name/avatar` dictionaries once from the roster (`RebuildParticipantLookup`) and injects them into run layout / sender labels / avatars so bubbles hit `TryGetValue` instead of resolving per message

---

## Composer grows upward while typing

- Chat detail `MessageInput` mirrors Unigram: `TextWrapping="Wrap"`, `MinHeight="40"`, `MaxHeight="192"`, `VerticalAlignment`/`VerticalContentAlignment` Bottom so the box expands upward; attach / mic / send stay Bottom on the single-line baseline. Enter sends; Shift+Enter inserts a newline. Starting a voice note clears `MessageText` so the box collapses before the recording overlay

---

## Mark-read no longer rewrites the chat catalogue

- Opening a chat called `ClearUnreadForChatAsync` → `SchedulePersist` → `PersistDataAsync`, which upserted **every** `history_chat_preview` row and rewrote three contact JSON maps, then published `OnSyncStatus("Saving chats...")`. On Mobile (Unison theme) that landed on the StatusBar and contended with SQLite message load on eMMC — Unigram stays fast because TDLib patches one chat and the UI only updates that row
- `ClearUnreadForChatAsync` now no-ops when no alias row had unread, otherwise upserts **only the dirty rows** via `PersistChatCatalogSliceAsync` / `PersistChatListRowsPublic`. Preview refresh after open uses the same slice path instead of a full `SchedulePersistPublic`
- Routine `PersistDataAsync` no longer raises `"Saving chats..."`; sync phases already report through `SyncPhaseStatus`

---

## Chat list filter flyout

- Filter menu items bind `FilterChatsCommand` with integer `CommandParameter` values that map to `ChatListFilter` (`All = 0` … `Drafts = 6`). UWP does not pass enums reliably from XAML, so the command is `RelayCommand<int>` and the view model casts after `Enum.IsDefined`
- `RefreshVisibleChats` applies the active filter with LINQ before the search box filter, so both compose with AND. Incremental list patches fall back to a full rebuild while a non-All filter is active
- `ChatItem.IsFavorite` and `HasDraft` currently return false (stubs) so Favorites / Drafts ship empty until those features exist. Contacts / Non-contacts use the address-book overlay (`PhoneContactNamesByJid`); Groups uses `IsGroup`; Unread uses `HasUnread`

---

## Startup phases are visible and localized

- The service published finished English sentences through `OnSyncStatus` ("Fetching contact names…"), which the chat list showed verbatim — the only part of the UI that never translated. A phase now travels as a `SyncPhaseStatus` token (`phase:names:12/40`) and `ChatListViewModel.TranslateSyncPhase` is the single place that turns it into words. Anything that is not a token still passes through untouched
- Five phases that ran silently now report: settling after replay (`ChatList_Settling`), name resolution, avatar fetch and group metadata (`ChatList_ResolvingNames` / `_FetchingAvatars` / `_FetchingGroups`, each with a running count), and the low-memory pause (`ChatList_PausedLowMemory`). All nine packs carry the keys
- Post-replay maintenance no longer sleeps a flat 25 s on Windows Mobile. `WaitForStartupQuietAsync` polls every 500 ms and stops as soon as safe mode and the replay drain are both clear, past a 3 s floor (1 s on desktop); the ceilings are 8 s / 10 s / 6 s
- Memory pressure no longer abandons enrichment on the spot. `WaitForMemoryHeadroomAsync` retries at 10 s / 20 s / 40 s and only gives up after the last one, so a device that was briefly above the low watermark still gets its names. `TriggerBackgroundResolution` also runs on Mobile now — it was desktop-only, which is why Mobile never showed those phases at all
- `RuntimeDiagnosticsService` gains a `startup-phase` category: begin/end per phase with elapsed ms, `AppMemoryUsageLevel` at both ends, plus `quiet-wait`, `memory-retry` and `memory-abandoned` records

---

## Avatars decode at the size they are drawn

- `BitmapImage(Uri)` starts decoding in the constructor, so a `DecodePixelWidth` assigned in the object initializer that follows arrives too late and the full-resolution frame is decoded **on the UI thread**. `ChatAvatarControl`, `StringToImageSourceConverter` and `TiledBackground` all had that shape — a 640-square group photo cost more than the info panel around it, and the tiled background ignored its 256 px Mobile cap. All three now set the decode properties first and assign `UriSource` last
- `ChatAvatarControl` asked for `size * 2` under `DecodePixelType.Logical`, which is already display-scaled — four times the drawn area. It now decodes at `size`, and remembers the applied URL so `ApplyVisual` (which runs for any visual property change) stops re-decoding an unchanged picture

---

## Live media rows no longer store preview tags

- `HistoryLiveMessageMapper` ran `ChatMessage.Content` into `history_message.Body` verbatim, so a live sticker / captionless image / video landed as `[Sticker]` / `[Image]` / `[Video]`. On read-back `HistoryMessageMapper.ApplyMediaEnvelope` promotes a non-empty body to `ChatMessage.Caption`, which is what the media bubble renders — history-sync rows were clean because they already went through `ChatPreviewNormalizer.NormalizeBody`
- Live writes now normalize body and quoted body the same way; reads normalize again so rows written by older builds stop showing the tag without a schema bump or resync

---

## Chat-info Media / Files load on tab

- Opening profile / group / member info no longer queries `history_message` for media. `EnsureMediaIndex` runs when the **Media** or **Files** pivot is selected (one shared SQLite index for both)
- Those panes show a centered `ProgressRing` while `IsMediaIndexLoading` is true; empty copy stays hidden until the first page lands. Members still binds the existing `ChatItem.GroupMembers` list

---

## Timeline SQLite open 100 + indexes

- Opening a chat reads the newest **100** `history_message` rows (`MessageFacade.SqlOpenPageSize`; was 200). UI still paints `InitialUiMessageWindow` **50** bubble VMs; load-more stays 30; cap stays `MaxUiMessageWindow` 150. Pinned + pending outgoing still merge from SQLite if they sit outside that page
- Schema **5**: composite indexes `ix_hm_chat_ts` `(ChatJid, TimestampUtc, MessageId)`, `ix_hm_chat_pin` `(ChatJid, IsPinned, PinnedAtUtc)`, `ix_hm_chat_kind` `(ChatJid, Kind, TimestampUtc)`. Open and load-more use the same `ORDER BY TimestampUtc DESC, MessageId DESC`
- Timeline SELECT omits `MediaThumbnailBase64`; image / video / sticker / document rows of that page fetch it in a second query. Chat-info Media / Files still `SELECT *`

---

## Group @number mentions in bubbles

- SQLite timeline dropped proto `ContextInfo.MentionedJid`, so group bubbles kept `@5511…` / `@…@lid` as plain text. `history_message` stores those JIDs (schema **4**); `history_chat_preview` stores them for the list strip (schema **2**)
- `ChatItem.GroupMembers` stays the list for chat-info Members. `ChatItem.MentionLookup` is a digit→name dictionary rebuilt when that roster is replaced (`MentionLookupBuilder`). Bubbles and the list strip bind that map — they do not walk every group on each parse
- `CommentRichService` consumes `@digits` **and** `@digits@lid` / `@s.whatsapp.net`. A JID user-part is not treated as a display name

---

## Show Unison contacts in Windows

- Settings toggle **Show Unison contacts in Windows** (`PublishContactsToWindowsEnabled`, default **off**). When on, **all 1:1 chats** (LID included; phone filled from canonical/PN/`Person` when known) go to a Unigram-shaped People account: `UserDataAccount` (`AppAccountsReadWrite`) + `CreateContactListAsync(name, account.Id)` + `ContactAnnotationList` on that account — not a bare app `ContactList` (People ignores those) and not the user agenda
- Name is `FirstName` / `LastName` (not `Contact.Name`). Photo is `SourceDisplayPicture` from a local `StorageFile` (not `Thumbnail`, not a raw `ms-appdata` URI). `RemoteId` is the JID with `@` replaced (`w5511….s.whatsapp.net`) so `SaveContactAsync` does not reject it. Annotations use `ContactProfile | Message | AudioCall` (+ Share) and `ContactPanelAppID` / `ContactShareAppID`
- Publish **upserts** and does not delete the rest of the list on a partial snapshot (chats still loading). Name/avatar refresh retries while the first pass was empty; otherwise at most every 30s. Logout or turning the toggle off **deletes the `UserDataAccount`**. One failed `SaveContactAsync` does not abort the batch. Account / list / annotation ids are `PublishWindowsUserDataAccountId` / `ContactListId` / `AnnotationListId`

---

## Chat info full screen under 800 epx

- Opening user, group, or member info uses `ChatDetailInfoStates`: `InfoFullScreen` when `ChatDetailView` is narrower than 800 epx (400 chat + 400 info), otherwise `InfoDocked` (400-wide column). Threshold is the detail pane, not the window. Closed state is `InfoClosed`

---

## Add contact (People card)

- **Adicionar contato** also appears on the green chat-info command bar (`ChatDetailInfoControl`) when `CanAddToAddressBook` — 1:1 with a phone, not groups. Same command as the link under the number
- Phone on the info pane uses `IContactService.TryResolvePhone` (not only `TryPhoneFromJid` on a LID). Overlay name maps still prefer the user agenda; they skip Unison-owned lists so publishing to Windows does not hide Add
- ViewModels call `IContactService.CanAddToAddressBook` / `ShowAddToAddressBookAsync`. WinRT stays on `ILocalContactsService`. Desktop / Continuum opens `ShowFullContactCard` (a People window, not the light-dismiss flyout that Windows 11 closes with the menu). Mobile still uses `ShowContactCard` after UI idle, anchored to the focused control. Agenda overlay refreshes when the app is foreground again — not in the same turn as the click
- `ms-people:` only if showing the card throws. LID-only people (no phone) do not get the action. The group overflow menu does not

---

## Group member pictures in idle batches

- `GroupRosterPolicy` (on `IContactService`) fetches member photos **16 at a time**, then schedules the next 16 — not a one-shot on open and not a migration table
- `GroupMember.AvatarFetchedAtUtc` is stamped on a hit **and** on a confirmed miss (`no-picture`), so people without a photo are not asked again for 7 days. Timeouts use a 30-minute backoff
- Picture IQs prefer the phone JID. Opening a group also harvests LID↔PN pairs from interactive metadata (the participating listing already did)

---

## Timeline date chips (Hoje / Ontem / date)

- First bubble of each **local** calendar day shows a centered pill (`ChatDateSeparator`) above the row — not a synthetic list item. Flags `IsFirstOfDay` / `DateSeparatorText` are layout-only on `ChatMessage`, set in `ApplyMessageRunLayout`
- Labels: `Common_Today` / `Common_Yesterday` / culture short date (`d`). Midnight relabel is a `DispatcherTimer` on `ChatDetailView` (Core stays free of WinRT clocks)
- Fill is `ChatDetailDateSeparatorBackgroundBrush` (same as wallpaper underfill). Bold text uses `ChatDetailDateSeparatorTextStyle` → `ChatDetailDateSeparatorForegroundBrush`

---

## Bubble time uses the device time zone

- Chat stamps (send and receive) are stored as GMT 0 / UTC. `LocalTimeConverter` maps them to `TimeZoneInfo.Local` on the bubble. SQLite Unspecified Kind is treated as UTC

---

## Chat list "Updating..." stuck after connect

- Header "Updating..." is `IConnectionService` status `open`; it only clears on `synced` (offline drain). The safety timeout now emits pending-notifications so the banner cannot stay forever when `ib/offline` never arrives
- Debug log `[ChatList/Sync]` names the façade that last changed the banner (`IConnectionService`, `IHistoryService`, …)

---

## Live messages + chat list in SQLite

- Send/receive/outbox and media/pin/revoke/reaction updates upsert `history_message` (no per-chat JSON rewrite). Outgoing pending/failed rows stay in that table until they complete
- Chat catalog persist is `history_chat_preview` (`SyncType=live`, no `ChunkPersisted` storm). Startup loads that table instead of `chats.json`. `SaveChatsAsync` is unused
- Open chat still overlays RAM; pinned + pending outgoing are merged from SQLite if they sit outside the newest SQL page

---

## Timeline open window 50

- Opening a chat materializes `InitialUiMessageWindow` **50** bubble VMs (was 80). SQLite open page was 200 (now 100; see above); load-more stays 30; cap stays `MaxUiMessageWindow` 150

---

## History SQLite = timeline (quote, pin, revoke, reactions)

- `history_message` schema 3: quote snapshot, pin timestamps, `IsRevoked`, local media URI / poster. New 1:N table `history_message_reaction` (one emoji per reactor; empty emoji deletes the row)
- History chunks persist those side-effect envelopes into SQLite; JIDs are stored normalized (envelope LID or PN, not canonical)
- Open chat and load-more read SQLite (`GetForChatAsync` with a timestamp cursor, page of 30). JSON message files are no longer the history source — do a conversation resync after updating
- Live RAM overlay on open still covers the current session (send/receive before the next chunk)

---

## WhatsAppService phase 0 — dead code out, partials in

- Deleted the unreachable legacy JSON history apply (`ProcessHistorySyncBodyAsync` + `StoreConversationTcTokenAsync` + `ApplyHistoryConversationPin` + `UseHistorySqliteApplyPath`). `ProcessHistorySyncCoreAsync` now only forwards progress to the SQLite path
- Deleted leftover duplicates that were never in the container: `MessageService` / `ContactService` / `ConnectionService` / `ProfileService` and the extra `DebugSendService` next to the façades (`Diagnostics/DebugSendService` stays)
- `SettingsViewModel` no longer takes unused `IWhatsAppService` (logout already goes through `IConnectionService`)
- The compatibility client is now `partial`: `WhatsAppService.cs` keeps fields/send/history notify, with Connection / Media / Groups / Avatars / Identity / AppState / Persistence / Receipts / IncomingPump files beside it — same type, no behaviour change, so the next extractions are diffs against one cluster
- Full leftover leaks + phases 1–4: [WhatsAppService extraction](WhatsAppService-Extraction)

---

## Open chat paints first, then messages

- `ChatsView` used to `await SetActiveChatAsync` (SQLite + bubble VMs) **before** `ApplyChatPaneState`, so a tap stayed on the list until history returned — especially noticeable on Mobile
- Open is now two steps: `PrepareActiveChatAsync` shows header/composer and empty wallpaper immediately; the host switches to NarrowDetail; `CompleteActiveChatLoadAsync` yields one frame (48 ms extra on Mobile) then loads the window
- Mark-read no longer blocks first paint (`MarkChatOpenedAsync` is fire-and-forget after chrome)

---

## History sync status banner (SQLite path)

- After the SQLite history path landed, each chunk called `PublishInitialSyncProgress(active)` and immediately `completed` in the same method, then raised `HistorySyncReceived(null)`, which cleared the chat-list banner — so the UI looked frozen with no “Syncing conversations…” feedback during import
- `NotifyHistorySqliteChunkApplied` now accumulates conversation counts across chunks, keeps safe-mode/progress active, and only finalizes after a quiet period (~2.8 s, or ~0.9 s after a Full chunk)
- `NotifyHistorySqliteChunkStarted` fires before SQLite writes so the banner appears while Mobile is still persisting
- `ChatListViewModel` no longer treats null `HistorySyncReceived` as “sync over” while safe-mode or preview hydrate is still running; when the preview queue drains after finalize, the batch banner completes and clears

---

## Open chat lands at bottom

- Switching conversations reused the same `ListView`/`ScrollViewer`, so the previous `VerticalOffset` survived `Clear` + `ReplaceTimelineWindow` — opening chat B mid-timeline looked like the position from chat A had stuck
- On open: zero the offset after clear, arm stick-to-bottom / load-more suppress for ~2.5 s, then `ScrollToBottom` plus a few deferred retries until `IsNearBottom` (or the load is cancelled by another switch)

---

## Media tab Creators Update crash

- Opening the Media pivot on Windows 10 Mobile / Creators Update (`10.0.15063`, the package `MinVersion`) closed the app: `ChatInfoMediaPane` set `CornerRadius` on `ChatInfoMediaTile` (`Control.CornerRadius`, UniversalApiContract **7.0** / 1809) and the tile root was a `Grid` with `CornerRadius` (same late API). The XAML parser throws as soon as the pivot materializes the template — the build already warned `WMC0151` for that line
- Fix: drop `Control.CornerRadius` from the DataTemplate; round the tile with `Border.CornerRadius` (contract 1, safe on 15063). `Border` on chrome buttons elsewhere was already fine

---

## Reactions viewer

- Tapping the reaction chip under a bubble opens `ShowReactionsDialogAsync(ChatMessageViewModel)` on `IDialogService` — the command was a stub until now. `ChatMessageViewModel.ShowReactionsAsync` swallows dialog failures so a bubble tap can never crash the timeline
- `MessageReactionsViewModel` (Core, transient) builds the dialog: title (`Reactions_TitleOne` / `Reactions_TitleMany`), the per-emoji tally through the existing `ReactionsBuilder.BuildChips`, and one row per reactor
- Reactor identity comes from `IPersonStore`, not from the reaction envelope: each `ReactorJid` is looked up under its canonical and normalized form (history files the LID it saw, a later usync files the phone JID), falling back to the envelope's `ReactorName`, then to the number. Lookups are memoized per dialog, so reacting twice does not query twice
- The phone line is suppressed when it would only repeat the name — an unnamed reactor already shows their number as the name
- `ReactionsDialog` renders chips side by side on `ReactionsDialogChipBrush`, a fill added to both themes' Default/Dark/Light dictionaries. Light cannot be lightened past a white dialog, so there the chip reads as a raised grey panel instead

---

## Group author strip on history sync

- History chunks put push names in `HistorySync.Pushnames`, not on each envelope, so `WebMessageInfo.PushName` is usually empty. The old code read only that field (plus a hardcoded `"You: "`), which is why a synced group row showed the kind chip with no name while the kind — read from the message body — always worked
- `HistorySyncContentFilter` no longer decides authorship: `TryGetListableContent` just extracts body/kind/timestamp, and the new `BuildPushNameMap` / `ResolveSenderName` / `ResolveParticipant` (moved from `HistoryMessageBuilder`) answer who wrote it. Preview and message builders now share one implementation
- `HistoryChatPreviewBuilder` composes the strip through `ChatPreviewNormalizer.FormatListAuthorPrefix`, so it inherits the existing fallback to a short participant label instead of dropping the strip
- `HistoryMessageBuilder` fills `SenderName` from the same map — SQLite timeline rows were also landing nameless
- `history_chat_preview` gained `LastMessageIsFromMe` / `LastMessageSenderName` / `LastMessageParticipantJid` (sqlite-net adds missing columns on `CreateTable`, so existing DBs migrate silently). `HistoryChatPreviewApplier` recomposes the strip in the current UI language instead of replaying a label frozen at sync time, and never blanks an author the live path already resolved
- `ChatItem` carries the same three parts so the strip can be recomposed later from the raw sender identity

---

## Group author strip resolves independently of the chat list

- `IChatAuthorProjection` (`ChatAuthorProjection`, Core singleton started at app init) owns strip recomposition. It listens to `IPersonStore.PersonChanged`, `IChatStateStore.DisplayNamesChanged` and `Chats.CollectionChanged`, and rewrites `ChatItem.LastMessageAuthor` when a name arrives — the strip catches up even when the chat list is not the active screen (the old `ChatListViewModel.RefreshGroupAuthorStrips` only ran while the list VM was attached)
- New `IPersonStore.PersonChanged` (payload: normalized JID) is raised after a committed `UpsertIfChangedAsync` write, so a roster/usync/address-book resolution pushes the exact JID instead of only the coarse `DisplayNamesUpdated`
- Name-arrival bursts during sync are coalesced into one sweep per UI turn; resolution still tries the resolved-name map, the Person cache and the 1:1 chat, across the JID's own and canonical (LID → PN) forms, and refuses a label equal to the JID's own digits
- `ChatListViewModel` no longer resolves author strips or depends on `IPersonStore`; it just re-renders visible rows on `DisplayNamesUpdated`
- Event-driven alone was not enough at launch: both maps the sweep reads start cold. `IPersonStore` only caches a JID once someone asks for it, and the contact-name sidecar is loaded by deferred maintenance (25 s on Mobile, skipped entirely when the window is hidden or memory is not `Low`) with a direct dictionary write that raises no event. A strip synced in an earlier session would sit on a bare LID until an unrelated write happened to warm the cache
- So the sweep now feeds itself: participants it cannot name in memory are read from the `Person` table off the UI thread, and a re-sweep is scheduled if any row came back. Attempts are tracked per JID, so a participant with no row is queried once per launch rather than on every sweep

---

## Chat timeline keeps position on load-more

- `MessageListView` still declares `ItemsStackPanel ItemsUpdatingScrollMode="KeepItemsInView"`, but that alone failed near the top: variable bubble heights, many one-by-one `Insert`s, and a `VerticalOffset` already close to 0 left the viewport on the newly prepended rows
- `ChatDetailView.LoadMoreMessagesAsync` now captures the first realized bubble intersecting the viewport (and its Y in the ScrollViewer) **before** the fetch, then after prepend + run layout restores with `ScrollIntoView` and a fine-tune via `TransformToVisual` (extent-delta fallback when the container is not ready yet)
- Suppress starts before the await (1.5 s) so a settled `ViewChanged` cannot start a second load-more while the first is still in flight; after a successful prepend it is re-armed for 800 ms
- `ScrollViewer_ViewChanged` still ignores intermediate events so load-more does not fire mid-fling

---

## Chat detail — leak fix, one timeline path, legacy pruning

- `ChatDetailView` subscribed five ViewModel events in its constructor and only unhooked `PropertyChanged` on `Unloaded`, so the ViewModel (kept alive by `ChatItem.PropertyChanged`) held the whole visual tree after Back. Subscriptions now pair `Loaded` → `AttachViewModelEvents` / `Unloaded` → `DetachViewModelEvents`, and the handlers are named methods so they can actually be removed
- Timeline mutation lives in `ChatDetailViewModel` only: `MergeTimelineFromService` (strip preview bubbles → refresh visible rows → ordered insert → trim to `MaxUiMessageWindow`), `ApplyPreviewFallback`, `StampGroupRemoteJid`, `InsertTimelineMessage`, `TakeLastWindow`. Code-behind keeps what XAML cannot do: scroll, run layout, pinned banner
- The dead `ChatDetailViewModel.SetActiveChatAsync` / `AppendLiveMessages` / `TryApplyPreviewFallback` / `IsHistoryOnDemandPending()` are gone — opening a chat has one owner (the view), so there is no second copy to drift
- `_messageService != null ? façade : _whatsAppService` fallbacks removed; `IMessageService` is a required constructor dependency
- Removed with no call sites: `ChatItemViewModel` + `IChatItemVmFactory` (chat rows bind `ChatItem` and get local state from `IChatStore.ApplyTo`), `IMessageStore.LoadChatsBackupAsync`, the four granular `IChatStore` setters (everything writes through `UpsertAsync`), `IHistoryMigrationStore.IsSucceededAsync` (`GetAsync().IsSucceeded` already says it)
- Still there on purpose: `IHistoryChatPreviewStore.GetAllAsync` (the read a cold start from SQLite needs)

---

## History bodies no longer truncated to 50 chars

- `HistoryMessageBuilder` / `HistoryStatusBuilder` were running the chat-list preview normalizer on the message body, so every SQLite history row was stored capped at 50 chars + `...` with line breaks flattened
- New `ChatPreviewNormalizer.NormalizeBody`: same placeholder stripping, no cap, keeps line breaks. `Normalize` stays the one-line preview for chat list / quotes
- Rows written before this keep the cut text (the rest was never stored) — full text returns when the phone re-delivers those messages
- The bubble `...` at 12 lines is a separate, intentional collapse (`ContentMaxLines` + Read more)

---

## Chat info Media / Files — right source, paged tiles

- Rows now come from `IMessageService.LoadChatMediaIndexAsync` (SQLite `history_message` media rows + live/JSON cache); the pane no longer reads only the legacy per-chat JSON, so history photos appear again
- New `IHistoryMessageStore.GetMediaForChatAsync` queries media/document kinds directly (text rows no longer crowd out photos)
- `ChatDetailInfoViewModel` keeps a model index (cap 400) and materializes 30 tile VMs per page (`CanLoadMoreMedia` / `LoadMoreMedia`, same for Files)
- Refresh diffs the bound collection instead of clear-and-refill (large groups crashed the app)
- Subscribes `IMessageService.ChatMessagesChanged` (SQLite chunks only raise the façade event) with a 400 ms debounce
- Stickers stay out of Media (`ChatMediaFilter`)

---

## Chat timeline memory — detach bubble VMs

- `ChatMessageViewModel.Detach()` drops `Model.PropertyChanged`
- Timeline clear/trim/remove (and chat-info media lists) call Detach so switching chats does not keep orphan VMs alive via the model event
- Open materializes only `InitialUiMessageWindow` (80) bubble VMs via `IChatMessageVmFactory`; hard cap `MaxUiMessageWindow` (150)
- Scroll near top → code-behind checks `ChatDetailViewModel.CanLoadMore` → `LoadMoreMessagesAsync` prepends factory VMs; stickers hydrate on tap (not bulk on open)

---

## Live stickers classified as image

- `StickerMessage` is classified **before** `ImageMessage` (live `MergeFrom` can leave both; the image field is often a thumbnail)
- `ResolveKind` / media filler / toast preview follow the same order
- Unwrap peels `DeviceSentMessage` and the same future-proof wrappers as Socket `MessageContent.Normalize`

---

## Status — façade, list, and viewer

- Shell **Status** item enabled (`NavigationRoutes.Status` → `StatusView`)
- `IStatusService` / `StatusFacade`: authors from `history_status`, oldest→newest items, `EnsureMediaAsync` via `IMessageService`, live `status@broadcast` ingest (no `ChatItem`)
- List: one row per author (avatar, name, relative `TimestampUtc`)
- Viewer: black photo chrome, white segment bars, 5s photo/sticker, video uses proto duration (else `NaturalDuration`); auto-advance; close after last item
- ViewModels talk to `IStatusService` only (not `IWhatsAppService`)

---

## Status vs chat (SQLite)

- Wire chat for Status is always `status@broadcast`; the person is `participant`
- Lista: `HistoryChatPreviewBuilder` / `IsListable` skip that JID
- Table `history_status`: AuthorJid + MessageId, media envelope, `ExpiresAtUtc` = timestamp + 24h
- `HistoryFacade` persists via `HistoryStatusBuilder`; wipe clears the table

---

## History SQLite — media envelope for on-demand download

- `history_message` stores Url / DirectPath / MediaKey / FileEncSha256 / mime / duration / fileName / jpegThumbnail
- `HistoryMessageMapper` maps those onto `ChatMessage` image/video/audio/document fields
- Merge keeps SQLite keys when a live/JSON row wins but has no key
- Existing DBs pick up columns via sqlite-net `CreateTable` migrate (schema 2)

---

## History SQLite phase 4 — façade ownership + detail hydrate

- `HistoryFacade.PersistHistorySqliteChunkAsync`: LID mappings → previews → messages → gate → progress notify
- `MessageFacade.SyncMessageHistoryAsync`: Person upsert + persist + `ChatMessagesChanged` per touched chat
- Open detail reloads via `IMessageService.LoadMessagesForChatAsync` (view sync + VM); load-more / on-demand also on the message façade
- `IWhatsAppService.ApplyHistoryLidMappings` restores PN/LID bookkeeping skipped when the legacy body was turned off
- Thin timeline (&lt; 40 msgs): opening a chat seeds RAM then requests `HISTORY_SYNC_ON_DEMAND`; on-demand latch cleared on SQLite apply (`CompleteHistoryOnDemandForChats`)

---

## History SQLite path (phase 3+) — legacy body off

- `MessageFacade` persists previews + messages to SQLite; the old JSON apply body is gone
- `WhatsAppService.NotifyHistorySqliteChunkApplied` completes resync wait / initial-sync progress
- `ProcessHistorySyncCoreAsync` only notifies SQLite-path progress (no legacy UI apply)
- Chat detail loads via `IMessageService.LoadMessagesForChatAsync` (SQLite + live/JSON merge)
- **Listable filter** (`HistorySyncContentFilter`): skip protocol/revoke/pin/reaction and empty bodies — same spirit as legacy JSON apply (no ghost empty chats)

---

## History messages SQLite (phase 3)

- Table `history_message` with `SendState` INTEGER (NotApplicable…Failed); capped at 250 msgs/chat/chunk
- Persist owned by `HistoryFacade` (`HistoryMessageBuilder`); cleared on wipe
- `HistoryMessageChunkPersisted` carries `ChatJids` for open-detail hydrate

---

## History chat preview SQLite (phase 1–2) + façade ownership

- Table `history_chat_preview`: list rows from history chunks; built off-thread in `HistoryFacade`
- `history_migration` gate + preview clear owned by **`HistoryFacade`** (`Track*` / `ResetHistorySqliteAsync`); no `WhatsAppService.AttachHistory*`
- Phase 2: `ChatPreviewChunkPersisted` → `ChatListViewModel` hydrates list
- Wire root remains `ConnectionHandler`; `WhatsAppService` stays the compatibility in-memory client until richer history/SQLite replaces remaining JSON uses

---

## History migration gate (current tree)

- SQLite `history_migration` owned by `HistoryFacade` (`Track*` / `ResetHistorySqliteAsync`)
- `MessageFacade` marks InProgress/Succeeded around sync; wipe via `OnSessionCleared` / resync wipe
- Gate only — chats/messages remain on JSON until a later migration step

---

## Group members, Person source, bubble avatars (current tree)

- `ChatItem.GroupMembers` persists the group roster (capped); Members pivot lists them with optional avatars
- `PersonSource` on SQLite `Person` (INTEGER): address-book names stick; push names cannot overwrite them; `Phone` is indexed
- After deferred startup, address-book overlay runs with `force: true` and reapplies distinct names to chats / roster
- Group timeline author photos: `ChatDetailViewModel.ApplyMessageRunLayout` resolves once (roster → canonical 1:1 → Person) and sets `ContactUri`; the bubble only binds
- SQLite `PersonGroup` (Person↔Group) updated when a roster applies; rows keyed by Jid **and** LID/PN/phone aliases so lookup survives LID↔PN mismatch
- Member info “groups in common” includes the open group; factory is `CreateGroupMember`
- Tap author name/avatar (or Members list) opens member info (Profile / Media / Files; no Calls/pins)
- Chat-info UI: `ChatDetailInfoControl` hosts user + group only; `ChatDetailGroupMemberInfoPane` is a **separate** shell (avoids shared-host conflicts). Opening any info resets Pivot `SelectedIndex` to 0
- Group header status loop: hint → alphabetical member names → fade; repeats ~every 90s
- Image download chrome: themed wallpaper placeholders (`Assets/Media/wallpaper-placeholder-*.png`) behind a rounded download button in bubbles and the info media tile (`#00210F` tile background)

---

## Unison.Socket (current foundation)

Baileys **7.0.0-rc14** session and protocol, separated from the UWP app.

### Architecture

- Added `Unison.Socket` (netstandard2.0), mirroring the rc14 structure
- `ConnectionHandler` owns socket-level work only (Noise, framing, IQ correlation, keep-alive)
- `WhatsAppSession` is the session composition root
- ~38 use cases: messaging, receipts, retries, media, groups, profiles, USync, app-state, history, authentication
- UWP façades for connection, messages, contacts, chats, profiles, history
- ViewModels consume the new façades
- `SocketBridge` keeps the existing UI working during the migration (`IWhatsAppSocket` over `WhatsAppSession`)

### Protocol

- Ported Baileys 7.0.0-rc14 session and protocol flows
- Buffered event processing during history synchronization
- Sequential offline node processing
- `MessageRetryManager` with LRU tracking and retry reasons
- Replaced the JidAlias protocol flow with `LidMappingStore`
- Pre-key generation at rc14 volume (812 initial, refill below 5)
- USync for contacts, devices, and LID
- App-state patches (mute / archive / pin / read)
- Media encryption and downloading (CDN HTTPS)
- Group metadata synchronization
- Phone-number pairing (link code) in addition to QR
- Server-side logout notification
- Outgoing audio converted to OGG
- Synchronized chat pin/unpin via app-state

### Runtime and reliability

- Fixed 1:1 messaging after application restart with persisted authentication/session state
- Fixed disconnect and unpair session cleanup
- Fixed QR state getting stuck after disconnect
- QR refresh after timeout
- On-demand history resynchronization through `HistoryFacade`
- Fixed history synchronization during the initial handshake
- Fixed self-chat read state
- Profile, contact, and group avatar sync updated for the rc14 LID flow

### Migration status (this release)

- The new socket stack is the foundation for WhatsApp communication
- `SocketBridge` keeps the UWP layer functional
- `WhatsAppService` is still present for compatibility and will be removed as remaining legacy flows migrate
- The background broker still hosts the existing raw-socket infrastructure; transferring that socket onto the new stack is a subsequent step

---

## Product surface (shell, chat UI, media)

Shipped around the same era as the façade work; still current.

- Language selector on Boot and Settings
- Language packs shipped **inside the main package** (not only OS + pt-BR on sideload)
- QR code pop-up for lower-resolution devices
- White / light theme for the Unison shell; WhatsApp shell still available
- Shell reload after theme/language changes
- Image viewer: pinch, pan, wheel zoom, double-tap
- Navbar no longer opens accidentally on Minimal (W10M)
- Settings shell with account info and disconnect
- Boot shell (extended splash) with animations
- Settings collaborators with GitHub links
- Chat message balloons as an entity + ViewModel (images, videos, reactions, quotes, interaction events)
- Code-behind interactions moved to ViewModels via Microsoft.Xaml.Behaviors
- WinUI 2.7
- Chat info window for groups and users
- Notifications closer to WhatsApp UWP (circular avatar, group vs direct layout)
- Pin Tile — pin chats to Start
- Audio/video in bubbles: video opens fullscreen; audio on speaker vs earpiece (screen off when held to the ear); statement updates
- Hardcoded Baileys-core strings replaced with resources
- Audio recorder UI (overlay + elapsed)

---

## Socket Broker (out-of-process)

Predecessor of the current background task; journal format still in use.

- Reliable Socket Broker foundation with an out-of-process `SocketActivity` task
- Noise handoff, frame journal (UBJ2 / UBD3), cold restore on the **legacy** `SocketClient` path
- Real contact toasts when minimized or screen-off
- Filter non-message frames
- Single disconnect toast

Cold restore and transfer are **not** wired through `SocketBridge` yet. See [Background broker](Background-Broker).

---

## v6.9

Theme: `WhatsAppService` becomes a **connection client**; policy moves to WhatsApp contracts/services; ChatDetail composer becomes MVVM.

- Move `ContactService` ownership (names + avatars: cooldown, batches, dedup)
- ChatDetail composer with MVVM (attach, microphone, overlay)
- Attachments and microphone recording
- On-demand image loading and fullscreen viewer
- Domain WhatsApp façades (`Contracts/WhatsApp`, `Services/WhatsApp`)
- `IDebugSendService` extracted from the client (`#if DEBUG`)
- `ChatKind` (Direct / Group / Personal) distinct from `ChatMessageKind` / `ChatPreviewKind`
- Message kind from protocol flags, not `[Image]` text
- Toast circular avatar
- Refresh README, `.gitignore`, and `Unison.slnx`
- Build and deployment scripts for `src/Unison.Uwp`
- Missing translations with English fallback

Explicitly **not** rewritten in 6.9: Noise, Signal, Socket Broker, journal, cold restore.

---

## v6.8

- Split Core, Uwp, Baileys, and Background projects
- MVVM + DI architecture
- Add `en-US`, `pt-BR`, and `id-ID` localization (later expanded; see UI page)
- Add Boot, Start, Login, and AppShell navigation
- Add shell themes and settings
- `Unison.Core` has no XAML; `Unison.Background` has no Core
- Auth-boundary navigation uses `NavigateAndClear`
- Master-detail remains on `ChatsView`
