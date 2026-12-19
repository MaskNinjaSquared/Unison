# Netstandard WhatsApp client

**Plan only.** This page describes the destination architecture and migration order. It does **not** replace [WhatsAppService extraction](WhatsAppService-Extraction): finish extracting clusters out of the compatibility client before moving types into a new project. No `src/` moves are implied by publishing this page.

Related: [Architecture](Architecture), [Application layer](Application-Layer), [Socket stack](Socket-Stack), [Background broker](Background-Broker).

---

## Name map (npm Baileys vs Unison)

`@whiskeysockets/baileys` is **one** npm package. Public entry is `makeWASocket`. Internally it mixes Socket orchestration, Utils (Noise/crypto), Signal, WABinary, WAUSync, and WAProto. Upstream also does **not** own a production chat store — an optional in-memory store binds to events; serious persistence stays in the host.

Unison split that tree into two projects. The names are easy to misread:

| Upstream Baileys | Unison project | Role |
|---|---|---|
| Crypto, Noise, binary XML, protobuf, Signal primitives, `AuthState` | **`Unison.Baileys`** | Shared leaf. No Unison project references. Used by Socket, Core, UWP, and **Background alone**. |
| `makeSocket` / `makeWASocket`, messages, groups, USync, app-state, history download, … (`Ports: rc14`) | **`Unison.Socket`** | Portable session + protocol API. This is the product surface people mean by “Baileys”. |
| App chat-list policy, UI refresh rules, SQLite/JSON persistence, People overlay | Façades + `WhatsAppService` (today in **UWP**) | Unison application layer — **not** upstream Baileys. |

Mental rename (documentation only; do not rename projects in this plan):

- `Unison.Baileys` ≈ “WA protocol primitives”
- `Unison.Socket` ≈ “Baileys” / `makeWASocket`
- New Application project ≈ TDLib-style policy API over Socket

---

## Current state

```mermaid
flowchart TB
  Views[Views / XAML]
  VMs[ViewModels in Core]
  Facades[Facades in UWP]
  WA[WhatsAppService compatibility client]
  Bridge[SocketBridge]
  Session[WhatsAppSession]
  BaileysLeaf[Unison.Baileys]
  Transport[StreamSocketWebSocketTransport]

  Views --> VMs
  VMs --> Facades
  Facades --> WA
  Facades --> Session
  WA --> Bridge
  Bridge --> Session
  Session --> BaileysLeaf
  Bridge --> Transport
```

| Piece | Location | Portable? |
|---|---|---|
| Contracts (`IMessageService`, …), models, shared state helpers | `Unison.Domain` | Yes (`netstandard2.0`) |
| ViewModels, presentation helpers | `Unison.Core` (over Domain) | Yes (`netstandard2.0`) |
| Session, use cases, `IWaTransport` | `Unison.Socket` | Yes |
| Noise / Signal / proto | `Unison.Baileys` | Yes |
| Facades, `WhatsAppService`, `SocketBridge` | `Unison.Uwp` | No — still mixed with WinRT |
| `StreamSocket` / broker transfer | `Unison.Uwp/Transport` | No — stays behind `IWaTransport` |
| Background decode + toasts | `Unison.Background` → Baileys (+ `Unison.Proto`) only | Must stay free of Core / Socket / Application |

`IWaTransport` ([`src/Unison.Socket/Abstractions/IWaTransport.cs`](../../src/Unison.Socket/Abstractions/IWaTransport.cs)) is a **behaviour port** (connect / send / close / `TransferToBrokerAsync` / `ReclaimFromBrokerAsync`), not a DTO of WinRT handles. The UWP concrete type (`StreamSocketWebSocketTransport`) keeps `StreamSocket` private. Domain code must never take `StreamSocket` in a constructor.

Platform contracts already exist in Core for several host concerns (`IDispatcher`, `ILocalSettings`, `IChatStore`, `ISocketBrokerService`, …). Gaps that still touch `Windows.*` inside façades or the client are called out in the extraction wiki and must close behind those ports before a package move.

---

## Target architecture

Style: TDLib-like — the UWP **handler** (composition root) creates WinRT adapters; a portable **Application** library receives ports and owns façades and the WhatsApp flow; protocol stays in Socket + Baileys. **Unison product decisions** (device tier, frugal mode, memory budget) sit one layer above, in Core — see [Product policy layer](#product-policy-layer-unison-vs-the-whatsapp-client).

```mermaid
flowchart TB
  Host["UWP Handler / DI"]
  Adapters["Adapters WinRT"]
  AppLib["Unison.WhatsAppClient netstandard"]
  Socket["Unison.Socket"]
  Baileys["Unison.Baileys"]
  Bg["Unison.Background"]

  Host --> Adapters
  Host --> AppLib
  Adapters -->|"IWaTransport IDispatcher stores broker"| AppLib
  AppLib --> Socket
  AppLib --> CoreApp["Unison.Core app domain"]
  Socket --> Baileys
  Bg --> Baileys
```

| Stays in UWP | Moves to `Unison.WhatsAppClient` (`netstandard2.0`) | Stays in Socket / Baileys |
|---|---|---|
| XAML, shell, `App.ConfigureServices` | Facades (`ConnectionFacade`, `MessageFacade`, …) | `WhatsAppSession`, use cases, modules |
| `StreamSocketWebSocketTransport`, `MessageWebSocketTransport`, `WaTransportAdapter` | Policy helpers today under `Services/WhatsApp/` (once WinRT-free) | Noise, Signal, binary, proto |
| SQLite / file store implementations | **Domain helpers** now parked in `Unison.Core/Helpers` because they were pure (usync filing, outgoing send, incoming timeline, history decisions, group apply, …) — same package as the façades they serve | — |
| People / contacts WinRT, toasts, tiles, broker task registration | Orchestration that today still lives in `WhatsAppService` partials after extraction | — |
| Transport **factory** + broker readiness | Calls `IWaTransport.TransferToBrokerAsync` / reclaim via session — never owns `StreamSocket` | `IWaTransport` definition |

### Core vs Application (helpers)

During extraction, pure rules left UWP for `Unison.Core` only because Core was already `netstandard`. That made Core a **purity dump**, not a deliberate app-domain boundary.

Target split:

| `Unison.Core` (app domain) | `Unison.WhatsAppClient` (WhatsApp client policy) |
|---|---|
| Contracts, models, ViewModels | Facades + their auxiliary services |
| **Presentation** helpers only (`RelayCommand`, bubble/link layout, UI formatting, …) | **Domain** helpers that implement façade policy (moved out of Core) |
| ViewModels talk to façade **contracts**, not to domain helpers | Owns the rules that today sit under `Core/Helpers/Chats|Messages|Contacts|History|Groups|…` when those are client policy |

Do **not** move the entire `Helpers` tree in one dump. Move **with the owning façade** in phase C. Where a ViewModel still calls a domain helper, cut that call so the VM goes through `IMessageService` / `IChatService` / … first; then the helper can leave Core.

Baileys (+ Socket) stay the protocol stack — separate from this app-domain Core.

**Fixed decisions**

1. Do **not** merge façades into `Unison.Baileys` (Background must keep a thin leaf).
2. Do **not** merge Socket + Baileys into one project in this refactor (optional NuGet packaging / rename is a later note only).
3. Do **not** stand up a second parallel client beside `WhatsAppService` — shrink and move.
4. Inject **ports** (`IWaTransport`, factory, `IDispatcher`, stores), not WinRT types, into Application.
5. [WhatsAppService extraction](WhatsAppService-Extraction) phases 3 → 4 remain the mechanical prerequisite before moving types into `Unison.WhatsAppClient`.
6. Core keeps **presentation** helpers; **domain** helpers leave Core for Application alongside façades.
7. "Domain" above means **WhatsApp flow** (how the protocol behaves: history mapping, usync filing, receipts, catch-up sequencing). **Unison product** rules (how much / when, given tier, frugal, memory) are not client domain — they go to the product policy layer below.

### Product policy layer (Unison vs the WhatsApp client)

Goal: `Unison.WhatsAppClient` + Socket + Baileys are the **pristine** WhatsApp stack — a
Baileys-style client that any host could drive. Decisions that exist because Unison is a
Windows 10 Mobile–first product (device tier, frugal mode, Kind GIFs / 512 MB, memory
headroom, "Mobile waits longer") live in **Core**, in product services that consult the
façade **contracts** and decide what to ask the client for.

```mermaid
flowchart TB
  VMs["ViewModels (Core)"]
  Product["Product policy services (Core)<br/>tier / frugal / memory"]
  Contracts["Façade contracts (Core today)"]
  Client["Unison.WhatsAppClient<br/>façades + WhatsApp flow"]
  Socket["Unison.Socket + Baileys"]

  VMs --> Contracts
  VMs --> Product
  Product --> Contracts
  Client -. implements .-> Contracts
  Client --> Socket
```

**Rules**

1. WhatsAppClient / Socket / Baileys never read `DeviceCategory`, `SyncWorkloadStrategy`,
   frugal settings, `IAppMemoryInfo` or "is Mobile". They take **neutral knobs** (options or
   per-call parameters: batch sizes, delays, quotas, enable flags) with sane defaults, and
   expose **facts** (progress, quiet, pending counts, freshness) for the layer above.
2. The product service **decides**; the client **executes**. A gate like "skip deferred
   startup maintenance in frugal mode" is a product call that chooses whether to invoke a
   façade method — not a branch inside the client.
3. Knobs that are protocol inputs (`HistoryStorageQuotaMb` in `HistorySyncConfig`,
   `InitialPreKeyUploadCount`, per-chat persist cap) stay **parameters** of the client. Their
   **values** come from the product layer.
4. Hot-path pacing (inter-chunk delays inside a running pass) is passed as an options snapshot
   when the pass starts — no per-chunk call up into Core.
5. Core references no protocol project (Baileys gone in P4, `Unison.Proto` in slice B). Do not
   add either back: proto-shaped contracts go in `Unison.WhatsAppClient`.

**Current leakage (Nov 2026 inventory)** — 27 files in `src/Unison.WhatsAppClient` read tier /
frugal / memory. Classify each as **knob** (becomes an option/parameter), **decision** (moves up
to a Core product service) or **fact** (stays, exposed upward):

| Area | Files | Likely class |
|---|---|---|
| Deferred startup / frugal | ~~`DeferredStartupFrugalGate`~~ → `DeferredStartupGate`, `DeferredStartupMaintenanceOwner` / `Dispatch`, `IDeferredStartupMaintenanceHost`, `StartupQuietGate`, `StartupPhaseTrace` | decision moved to `IStartupMaintenanceTuning`; gate is neutral + fact (phase trace) |
| Post-replay maintenance | `PostReplayMaintenanceGates`, `PostReplayMaintenanceDispatch` | decision |
| History FULL chain | `SilentFullHistoryChainOwner` / `Dispatch`, `ISilentFullHistoryChainHost`, `PeriodicFullHistorySafetyOwner`, `IHistoryCatchUpFinishHost`, `HistoryFacade` | knob (`MaxFullHistoryCatchUpRounds`, `AllowStagnantHistoryRepairCascade`, pacing) |
| Chats / previews | `ChatFacade` (16 refs), `ChatPreviewReconciler`, `ChatPreviewMemoryTip`, `ChatCatalogDiskPersistence`, `ChatNameRefresh` (14) | knob (batch sizes) + decision (memory-tip trim) |
| Contacts / avatars / groups | `ContactFacade` (11), `ContactNameResolver`, `ChatAvatarPolicy`, `GroupRosterPolicy`, `DeferredAvatarResolution`, `GroupFacade`, `GroupMetadataApply` | knob (fetch batch / delay, roster batch) + decision (avatar policy by tier) |
| Messages | `MessageFacade` | knob |

`SyncWorkloadStrategy` (`Core/State`, one subclass per tier: `Unsupported` / `Low` / `High`) is
already the right **product** object — it stays in Core. What changes is that the client stops
receiving it; the product layer maps it to client options.

**Phases (P — runs alongside Phase B/D, before E)**

| Step | Work | Done check |
|---|---|---|
| P0 | Freeze: no new tier / frugal / memory reads in WhatsAppClient (review rule) | New owners take knobs, not `SyncWorkloadStrategy` |
| P1 | Neutral options types on the client surface (`HistorySyncOptions`, `EnrichmentPacingOptions`, …) — numbers and flags only, no tier names | Types compile with no `DeviceCategory` |
| P2 | Swap `SyncWorkloadStrategy` injection in WhatsAppClient for those options, one façade at a time (History chain first: it was just extracted) | `rg SyncWorkloadStrategy src/Unison.WhatsAppClient` shrinks per step |
| P3 | Core product services (e.g. `ISyncProductPolicy` / `StartupProductPolicy`) own the decisions: frugal gate, startup quiet, post-replay maintenance, avatar/roster policy by tier. They read tier / frugal / memory and call façade contracts | Gates gone from `Helpers/Connection`; decisions unit-tested in `Unison.Core.Tests` without a client |
| P4 | **Done.** Core contracts stop exposing Baileys types; generated `Proto` split into `Unison.Proto` (see inventory below) | `Unison.Core.csproj` has no protocol reference (slice B) |
| Exit | `rg "SyncWorkloadStrategy\|DeviceCategory\|SyncBudget\|UseFrugalSyncBudget\|IsMobile" src/Unison.WhatsAppClient src/Unison.Socket src/Unison.Baileys` returns 0. Neutral `Func<bool> preferFrugal` / `ISyncLoadMode` knobs (slice, pause) and `IAppMemoryInfo` read only for diagnostics are allowed | — |

**Progress (Nov 2026).** P1–P3 done for the client:

- Tuning contracts in `Core/Contracts/Tuning` (tier-free, primitives / `TimeSpan`): `ISyncLoadMode`, `IHistorySyncTuning`, `IEnrichmentTuning`, `IStartupMaintenanceTuning`.
- One product implementation: `Core/Product/SyncProductPolicy` (`SyncWorkloadStrategy` + live `SyncBudget.IsFrugal`), registered once in `App.ConfigureServices` behind the four contracts. Unit tests: `SyncProductPolicyTests`.
- Façades, owners and policies in WhatsAppClient take those contracts or plain values (`silentLotDelay`, `allowStagnantRepairCascade`, `rosterBuildChunkSize`, `flushDebounce`). `DeferredStartupFrugalGate` became the neutral `DeferredStartupGate` (`requireVisibleWindow` / `requireMemoryHeadroom`); post-replay quiet window and delayed bulk come from the host.
- `IHistoryService.PreferFrugalSyncBudget` removed; ViewModels read `ISyncLoadMode`.

**Coordinators (started):** `StartupMaintenanceCoordinator` and `PostReplayMaintenanceCoordinator`
in `Core/Product` own the deferred-startup gate / resolve-missing decision and the post-replay
abort + quiet/delayed-bulk knobs. Client dispatch asks the host (`DecideGate` /
`ShouldResolveMissingNames`) or calls `PostReplayMaintenanceCoordinator.ShouldAbortBeforeWork`;
`DeferredStartupGate` / `PostReplayMaintenanceGates` were removed from WhatsAppClient. Registered
in `App.ConfigureServices`. They do **not** yet drive façades end-to-end (host still owns
quiet/memory waits and notify ports) — that orchestration moves when `WhatsAppService` shrinks
(Phase D). Tests: `StartupMaintenanceCoordinatorTests`, `PostReplayMaintenanceCoordinatorTests`.

**Host off the tier (done):** `WhatsAppService` no longer reads `SyncWorkloadStrategy`,
`SyncBudget`, `CurrentSyncPacing` or `UseFrugalSyncBudget`. It receives the DI
`SyncProductPolicy` plus both coordinators and reads `IHistorySyncTuning`
(+ `HistoryFinalizeQuietMs` / `HistoryFullFinalizeDelayMs`), `IEnrichmentTuning`
(+ `SerializePostSyncEnrichment` / `PostSyncEnrichmentQuietWait`) and the new
`ISyncPhaseTuning` (startup quiet floor / deferred quiet with the first-sync list-hold fact,
catch-up idle abort). One policy instance for the whole app.

Left on purpose (composition-root adapters, not product leaks): `UwpConnectionSocketSessionFactory`
(`InitialPreKeyUploadCount`), `SyncWorkloadLidMappingPersistPolicy`, `ProfilePictureQueryCache`,
`SyncBudget` / `SyncWorkloadStrategy` construction in `App.ConfigureServices`. Core ViewModels
reading `ISyncLoadMode` (`ChatListViewModel`, `DebugViewModel`) and `GifPlaybackCoordinator`
reading the tier are already in the product layer. `PostMessageEnrichmentGates` /
`HistoryCatchUpLocalWorkPolicy` are WhatsApp-flow rules (catch-up / FULL / list paint), not tier.

Still open: coordinators **decide** but do not yet **drive** façades end-to-end (deferred
startup and post-replay orchestration, quiet/memory waits, contact name tables stay on the
host/dispatch). That move is Phase D and touches Mobile-sensitive deferred startup — Opus +
on-device.

#### P4 inventory (superseded by Slice B — Core references no protocol project)

> **Superseded (Slice B).** `Unison.Core.csproj` has no `Unison.Proto` or Baileys reference. The inventory below is historical; see **Slice B** above for what shipped.

**Status.** Steps 1–4 below are done: no Core contract names `BinaryNode` or `AuthState`. `ReceiptFacts` lives in `Unison.Core.Models`; `SocketFacadeWireOwner` runs `ReceiptReader` before the host sees the receipt. Link-code turned out to be dead on the live path (`SocketBridge` never raises `OnLinkCodeCompanionReg`; `PairingFlow` in `Unison.Socket` handles it, and `PairingHandler` is not in the csproj), so the relay was **deleted** instead of getting a DTO. `ConnectionSocketSessionRequest.AuthState` is `object`; the UWP factory casts and throws on a wrong type.

**Step 5 — `Proto` split.** The inventory only searched `Unison.Baileys`; Core also uses the generated `Proto` namespace in 20 files (mappers, `IMessageService`, `IHistoryService`, the incoming `*Request` models, `ProtoMessageUnwrap`, `SentMessageRetryRebuild`, a chat-list ViewModel partial). Replacing those with Core DTOs would move the whole message mapping out of Core. Instead `WAProto.cs` moved, unchanged, to a new `src/Unison.Proto` project (netstandard2.0, `Google.Protobuf` only). Baileys, Core, UWP and Background reference it; `Unison.Core.csproj` no longer references Baileys. The old-style UWP and Background csproj files need the explicit `Unison.Proto` reference so the DLL lands in the package.

**Slice A — mappers.** `ProtoMessageUnwrap`, `ChatMessageMapper` and `ReactionPayloadMapper` moved to WhatsAppClient behind `IChatMessagePayloadMapper` / `IReactionPayloadMapper`, which extend the domain-only Core `IChatMessageMapper` / `IReactionMapper`.

**Slice B — Core drops `Unison.Proto`.** No Core consumer needed the proto-shaped members, so they left the Core contracts instead of getting mirror DTOs:

- Wire ingress contracts in `Unison.WhatsAppClient.Abstractions` extend the Core ones: `IMessageWireIngress : IMessageService` (`SyncMessageHistoryAsync`, `NotifyIncomingDecryptedAsync`), `IHistoryWireIngress : IHistoryService` (`PersistHistorySqliteChunkAsync`, `ApplyHistorySyncAsync`), `IStatusWireIngress : IStatusService` (`IngestLiveFromDecryptedAsync`). The façades implement them; `App.ConfigureServices` registers each façade once and forwards both interfaces. Internal pipeline steps (reaction buffering, envelope routing, media hydration, peer-data resends) left `IMessageService` and stay on `MessageFacade`.
- `IHistoryService.HistorySyncReceived` raises the domain `HistorySyncNotice` (`SyncType` string only) — the chat list only read the type.
- Host ports and incoming request models (`IDecryptedMessageWireHost`, `IHistorySyncWireHost`, `IIncomingMessageEnqueueHost`, `IMediaAvailability`, `Incoming*Request`) and `SentMessageRetryRebuild` moved to WhatsAppClient.
- `IPlaceholderResendSocket` takes the domain `MissingMessageCandidate`; the host builds the `Proto.MessageKey`.

`Unison.Core.csproj` still references `Unison.Baileys`. Every `using Unison.Baileys` /
`BinaryNode` / `AuthState` under `src/Unison.Core` is in the four contracts below. Nothing else
in Core names a Baileys type (`HasAuthState`, `PersistAuthState*` are bools/tasks, not the type).
WhatsAppClient and UWP may keep `BinaryNode` after P4; only the **Core contract edge** must stop.

| Contract | Member | Baileys type | Callers |
|---|---|---|---|
| `IGroupService` | `ApplyGroupMetadataFromResponseAsync` | `BinaryNode` | `MessageFacade` (receipt path, after `QueryGroupMetadataAsync`); test fake in `NewConversationCreateFlowTests` |
| `IMessageService` | `HandleReceiptAsync`, `NotifyReceiptAsync` | `BinaryNode` | `NotifyReceiptAsync`: `WhatsAppService` wire owner → `Messages`. `HandleReceiptAsync` is the façade body (`ReceiptReader.Read` already turns the node into `ReceiptFacts`) |
| `ISocketFacadeWireHost` | `NotifyReceiptAsync`, `RaiseLinkCodeCompanionReg` | `BinaryNode` | `SocketFacadeWireDispatch` / `SocketFacadeWireOwner`; wiring in `SocketEventHandlerWiring`; link-code lambda raises `WhatsAppService.OnLinkCodeCompanionReg` → `PairingHandler.HandleLinkCodeCompanionRegAsync` |
| `ConnectionSocketSessionRequest` | `AuthState` | `AuthState` (`Baileys.Client`, keys + prekeys + `Me`) | `UwpConnectionSocketSessionFactory.CreateAndWire` passes it into `SocketBridge` |

`GroupMetadataSnapshot` already exists in Core (`ApplyGroupMetadataAsync`). `ReceiptFacts` exists
but lives in `Unison.WhatsAppClient/Messages/ReceiptReader.cs` — not yet a Core model.

**Per-contract migration (execute later, one contract per change, reference dropped last)**

1. **`IGroupService` — no new DTO.** Delete `ApplyGroupMetadataFromResponseAsync` from the
   contract. `MessageFacade` already has `GroupMetadataReader.ReadMetadata`; call
   `ApplyGroupMetadataAsync(canonical, snapshot)` instead. Update the test fake. Group IQ parse
   stays in WhatsAppClient.

2. **Receipts — move `ReceiptFacts` to `Unison.Core.Models`.** Change
   `IMessageService.HandleReceiptAsync` / `NotifyReceiptAsync` and
   `ISocketFacadeWireHost.NotifyReceiptAsync` to take `ReceiptFacts`. `ReceiptReader.Read`
   stays in WhatsAppClient and runs **before** the Core call (`SocketFacadeWireDispatch` or the
   `WhatsAppService` lambda that today passes the node). Null facts = drop, same as today.
   Do not put a generic node DTO (`Tag` / `Attrs` / `object Content`) on the contract — that
   recreates `BinaryNode`.

3. **Link-code — new Core DTO, three blobs only.** `PairingHandler` reads exactly:
   `link_code_pairing_ref`, `primary_identity_pub`,
   `link_code_pairing_wrapped_primary_ephemeral_pub` (each `byte[]`). Add
   `LinkCodeCompanionReg` `{ byte[] PairingRef; byte[] PrimaryIdentityPublic; byte[] WrappedPrimaryEphemeralPublic; }`
   in Core.Models. Parse those three children in WhatsAppClient (`SocketFacadeWireDispatch`)
   and pass the DTO through `ISocketFacadeWireHost.RaiseLinkCodeCompanionReg`. UWP event +
   `PairingHandler` take the DTO; crypto stays in UWP. Missing child = do not raise (same as
   today's early return).

4. **`ConnectionSocketSessionRequest.AuthState` — do not clone `AuthState`.** It is the live
   crypto object `SocketBridge` mutates (noise key, prekeys, sessions). A DTO copy would fork
   the session. Replace the property with `object AuthState` (same pattern as `SharedKeyStore`
   / `LidMappings` / `WireOwner` on that type). The UWP factory casts to `Baileys.Client.AuthState`.
   Core then has no Baileys type. Document the cast next to the other opaque handles.

5. **Drop the reference last.** After 1–4, `rg "Unison\.Baileys|BinaryNode" src/Unison.Core`
   is empty. Remove `<ProjectReference Include="..\Unison.Baileys\Unison.Baileys.csproj" />`
   from `Unison.Core.csproj`. Build Core tests + UWP ARM. Receipt ticks, group metadata from a
   receipt, and pairing link-code need a device or a focused test — do not treat compile-only
   as done.

**Out of P4 (client/UWP may still name `BinaryNode`):** `IOutgoingReceiptHost.QueryGroupMetadataAsync`,
`SocketBridge.OnLinkCodeCompanionReg` (never raised; since removed), `SocketClient` (not in the csproj).
Those stay until a later socket-edge pass. Background keeps its Baileys reference on purpose.

**Agent boundary:** steps 1–3 are mechanical once this plan is accepted (cheaper model OK,
one contract per commit, tests updated with the signature). Step 4 is a cast-only change.
Step 5 (drop the csproj reference) is the done check — Opus or a reviewed pass, because a
missed `using` only shows up when the reference is gone.

**Dependency direction (decided):** contracts stay in Core through P (WhatsAppClient → Core),
tier-free. Those contracts now live in `Unison.Domain`, and WhatsAppClient references Domain instead of Core; see § Phase E — flip done as an assembly split.

**Risk:** the History FULL chain and deferred startup are the paths Mobile is most sensitive
to. P2/P3 there need on-device runs (first sync, reconnect with stale tips, frugal on/off),
not only unit tests.

### Product coordinators (Core — next)

Do **not** name these `UseCase`. That word already means one Socket protocol operation
(`Unison.Socket/UseCases/…`). Product orchestration lives in **`Unison.Core/Product/`** as
**coordinators** (or keep `*Policy` when the type only maps knobs and never calls a façade).

```
ViewModel
  ├─ façade contract directly     when there is no Unison product decision
  └─ Product coordinator (Core)   when tier / frugal / memory / window / notify matter
        ├─ injects façade contracts (IHistoryService, IContactService, …) — never concrete façades
        ├─ injects SyncProductPolicy / tuning contracts for knobs
        ├─ may subscribe once to façade facts (singleton) and emit decided UI intents
        └─ platform work only via Core interfaces implemented in UWP
           (IUiWorkHolds, IAppMemoryInfo, toast/notify ports — Core decides, UWP executes)
```

**When a coordinator exists**

- There is a Unison-only rule: device tier, frugal mode, memory headroom, window visibility,
  when/how to notify the UI, defer/coalesce work.
- Or several ViewModels would otherwise subscribe to the same façade facts and duplicate gates.

**When it must not exist**

- Pure pass-through (VM → coordinator → façade with no decision). Call the façade contract.
- WhatsApp domain rules (dedup, JID merge, message order) stay on the façade / client.
- WinRT types never enter Core. Coordinators call Core ports; UWP adapters do toast /
  dispatcher / broker.

**Naming / DI**

- `SomethingCoordinator` in `Unison.Core.Product` (or keep `SyncProductPolicy` for pure mapping).
- Constructor DI only; register in `App.ConfigureServices`. No `Foo.Instance`.
- Unit-test against façade fakes in `Unison.Core.Tests` (no WhatsAppClient required for the
  decision).

**Suggested first coordinators (cheap-model safe order)**

| Coordinator | Owns | Leaves alone |
|---|---|---|
| `StartupMaintenanceCoordinator` | When to start deferred name/list repair; visibility + memory gates already on `IStartupMaintenanceTuning` | Incoming pump, reconnect timers |
| `PostReplayMaintenanceCoordinator` | Quiet wait + delayed bulk after offline replay (host still runs the owner until Phase D) | Pump ordering |
| (later) `HistorySyncCoordinator` | Banner / UI intents from history facts; optional when VMs stop reading raw progress | Silent FULL chain pacing already knobs — do not re-gate inside the client |
| (later) enrichment notify coordinators | Toast / list refresh after avatar/roster passes | `Func<bool> preferFrugal` UI slice knobs on client (allowed) |

Do not invent a coordinator per façade. Grow only where a product decision or a shared
subscription is real.

### Agent execution boundaries (Opus vs cheaper models)

Use this when continuing Phase P / coordinators / extraction on a **cheaper** model. The
architecture is fixed above; cheaper models implement only the rows marked **OK**. Anything
marked **Opus / human** stays out of that session unless the developer explicitly overrides.

| Work | Cheaper model | Why |
|---|---|---|
| New `*Coordinator` / extend `SyncProductPolicy` / new tuning contract members with TDD | **OK** | Pure Core; tests in `Unison.Core.Tests`; no protocol |
| Wire DI in `App.ConfigureServices`; pass tuning into façades already on knobs | **OK** | Mechanical if constructors already take the contracts |
| Move a remaining **decision** out of WhatsAppClient into tuning + host members (same pattern as deferred startup / post-replay) | **OK** with exit grep | Mirror `DeferredStartupGate` / `IStartupMaintenanceTuning`; keep values identical |
| Leave `Func<bool> preferFrugal` / `ISyncLoadMode` slice-and-pause knobs on client | **OK leave** | Accepted Exit rule; do not "fix" by inventing coordinators that only forward the bool |
| Shrink `WhatsAppService` connection-only by extracting another **Owner** that already has a host interface and no Mobile hot-path | **OK** if listed in [WhatsAppService extraction](WhatsAppService-Extraction) as next safe step | Follow owner pattern + `XDispatch`; do not invent new reconnect policy |
| P4 — drop Baileys types from Core contracts | **Done** (Opus) | Touches contract edges (`IMessageService`, …); easy to break hosts |
| Move **incoming pump** or **auto-reconnect / health timers** off `WhatsAppService` | **Opus + on-device + explicit ask** | Mobile hot path; wiki already forbids without confirmation |
| Broker transfer / `SocketBridge` ownership / fake handoff | **Never invent** | True only when ownership moved; cold restore (opt-in) opens nothing before a ping round-trip |
| Change silent FULL / periodic FULL / catch-up finish behaviour (not just knob injection) | **Opus + on-device** | Highest Mobile risk; knobs already extracted — do not retune numbers without a device run |
| Phase E dependency flip (WhatsAppClient off Core) | **Done** (Opus) — `Unison.Domain` split | Move-only; namespaces unchanged. Moving a type between Core and Domain is **OK** for a cheaper model when the build says which side needs it |
| Phase E bubble / chat-row ownership (E1/E2) | **Opus + on-device, not scheduled** | Behaviour redesign of live timeline and list updates; DTO copies break them silently |
| Bring back the deleted `SocketClient.cs` or put WinRT in Core / WhatsAppClient | **Forbidden** | Architecture hard rule |
| `ConnectionHandler` calling use cases or holding chats | **Forbidden** | Architecture hard rule |

**Progress (Auto-safe batch after Slice B).** Six more tuning contracts on `SyncProductPolicy`; UWP `ProfilePictureQueryCache` / `GroupRosterStore` / `UwpConnectionSocketSessionFactory` / lid-mapping persist policy and Core chat list/detail VMs no longer take `SyncWorkloadStrategy`. Another ~21 `I*Host` ports live under `WhatsAppClient.Abstractions` (`IMediaSocketDownload` rename). The last three Core-State dispatches (placeholder resend, history on-demand, offline replay tips) and 29 more ports followed, so `Core/Contracts/WhatsApp` keeps only the ViewModel façades and the few contracts Core itself references. Wire owners (QR / auth / session / socket error / connection update) later moved to DI through `ConnectionSessionHost` (Phase D); see the "Host end state" row below.

**Cheaper-model definition of done for a coordinator PR**

1. Red-green tests for the decision in `Unison.Core.Tests` (no client).
2. `dotnet build` / `dotnet test` on `tests/Unison.Core.Tests` — the suite is fully green;
   any failure is yours.
3. UWP ARM Debug build when UWP files changed.
4. No new `SyncWorkloadStrategy` / `DeviceCategory` / `SyncBudget` / `UseFrugalSyncBudget`
   reads under `src/Unison.WhatsAppClient`.
5. Wiki progress line updated; Changelog only if behaviour or public seam changed.
6. After **two** failed fix attempts on the same error → stop and ask (project rule).

### UWP handler

Single composition root (today: `App.ConfigureServices`, optionally a named `UwpWhatsAppHost` later):

- `new` / resolve adapters only here (`ITransportFactory` → `StreamSocketWebSocketTransport`, stores, dispatcher attach).
- Register Application façades against Core contracts.
- No new domain policy in the handler.

### Portable persistence (SQLite / file store — plan only)

**Verdict:** yes, with the current model — same idea as TDLib (client owns the DB; host only
supplies a root path and native init). Do **not** start this until Phase D has
`WhatsAppService` connection-only and product knobs/coordinators are stable. Plan only below.

**Today**

| Piece | Where | Notes |
|---|---|---|
| Contracts `IMessageStore`, `IChatStore`, `IHistoryMessageStore`, `IPersonStore`, … | Core | Façades / client already depend on these |
| `ChatStore`, `History*Store`, `PersonStore`, `GroupRosterStore`, `CallLogStore`, … | UWP `Data/` | `sqlite-net-pcl` + `unison.db` under `ApplicationData.Current.LocalFolder` |
| `MessageStore` | `Unison.Persistence` | **JSON** under LocalFolder (`System.IO` over `IAppDataPaths`), not SQLite |
| `SQLitePCL.Batteries.Init()` | UWP `App` | Must stay at process start (and any second process that opens the DB) |
| Background preview/broker files | `Unison.Background` | Own small stores; **must not** reference Core or WhatsAppClient |

**Target (TDLib-shaped)**

```
UWP / Background host
  → supplies dbRootPath (string) + Batteries.Init()
Unison.WhatsAppClient (or sibling Unison.Persistence netstandard2.0)
  → implements I*Store with sqlite-net-pcl / System.IO over that path
Façades
  → keep talking to I*Store only (already true)
```

Host keeps: path from `ApplicationData` (or broker local folder), PCL init, optional
file-picker / backup UI. Everything that speaks SQL or JSON schema moves behind netstandard.

**Recommended package split**

- Prefer a small **`Unison.Persistence`** (`netstandard2.0`) referenced by WhatsAppClient
  (and later by tests), **not** dumping SQL into Core. Core stays contracts + models.
- If Background ever needs the same `unison.db` schema, it may reference **only**
  Persistence (or a thinner `Unison.Persistence.Broker` slice) — never Core ViewModels /
  WhatsAppClient. Default for now: Background keeps its isolated preview stores; sharing
  the live DB from the out-of-process task is a **separate** decision (locking, schema,
  toast-only reads).

**Migration steps (when opened)**

| Step | Work | Done check |
|---|---|---|
| S0 | Inventory: every `src/Unison.Uwp/Data/*Store.cs` + Entities; classify SQLite vs JSON vs WinRT-only | Table in this page |
| S1 | Introduce `IAppDataPaths` (or ctor `string dbDirectory`) in Core contracts; UWP adapter returns `LocalFolder.Path` | Stores compile against path string, not `ApplicationData` in signatures |
| S2 | Move SQLite entities + one store (`ChatStore` or `PersonStore` — smallest) into Persistence; register from UWP | App runs; same `unison.db` |
| S3 | Move remaining SQLite history/chat/roster/call stores; keep schema versions identical | ARM device open-chat + history catch-up smoke |
| S4 | Port `MessageStore` JSON I/O from `Windows.Storage` to `System.IO` over the same root (or fold into SQLite in a later pass — do not mix goals) | Wipe / syncId rotation still works |
| S5 | Tests: Persistence project tests with temp directory (no UWP) for schema migrate + one read/write path | CI without WinRT |

**Do not**

- Put WinRT `StorageFile` / `ApplicationData` inside Persistence or WhatsAppClient.
- Open the same `unison.db` from Background without an explicit locking/WAL plan.
- Change schema “while moving” — move first, migrate schema in a dedicated change.
- Block Phase D / coordinators on this; persistence is parallel **after** connection-only host.

**Risk:** Mobile Lumia I/O + large history tables; any path or connection-string mistake
corrupts the only copy of chat history. Require on-device open-chat + first sync after S3.

**Progress:**

- **S1 done.** `IAppDataPaths` (Core) gives the local data folder as a path; UWP `WinRtAppDataPaths` reads `ApplicationData.Current.LocalFolder.Path`. `UnisonDatabase.PathIn(paths)` builds the `unison.db` path. Writers call `OpenWriter` + `PrepareWriterAsync` (WAL, busy timeout 2 s, synchronous NORMAL). Chat-open reads on `HistoryMessageStore` and `HistoryChatPreviewStore` call `OpenReader` + `PrepareReaderAsync` so they do not share the writer pool slot.
- **S2 done with `CallLogStore`** (smallest store, Recents only) instead of `PersonStore` / `ChatStore`. `src/Unison.Persistence` (netstandard2.0, `sqlite-net-pcl` 1.11.285 + `SQLitePCLRaw.bundle_green` 2.1.11, the same versions as UWP) holds `CallLogStore` + `CallLogRow`; table `call_log` and its columns are unchanged. `CallLogStoreTests` open a real SQLite file in a temp directory (part of S5).
- **.NET Native:** sqlite-net maps rows by reflection. Entities in the app assembly were covered by `*Application*` in `Default.rd.xml`; `Unison.Persistence` has its own `Dynamic="Required Public"` line. A store moved without it works in Debug and loses its columns in Release, so check a Release ARM build after each S3 step.
- **S3 done (except LID mapping).** Moved with their rows: `HistoryMigrationStore`, `GroupRosterStore`, `PersonStore`, `HistoryChatPreviewStore`, `ChatStore`, `HistoryStatusStore`, `HistoryMessageStore`, plus `StaleOutgoingSweep`. Helpers used by one store only moved with it (`ChatLocalStateApply`, `HistoryStatusMediaMerge`, `HistorySqlCursor`); the shared `HistoryLiveMessageMapper` is in `Unison.Core/Mappers` and the thumb-cache URI rule is `Core.Helpers.MediaThumbCacheUri`, so Persistence still references Core only. `MovedStoresSmokeTests` open every store over one temp `unison.db` (tests share one xUnit collection because sqlite-net's pool is process-wide).
- **LID mapping moved too.** `SqliteLidMappingStorage` + `LidMappingRow` are in Persistence behind the Core `ILidMappingRows` port; `LidMappingStorageAdapter` (WhatsAppClient) turns that into the Socket `ILidMappingStorage`, so Persistence still has no protocol reference. Table `LidMapping` unchanged.
- **S4 done.** `MessageStore` is in `Unison.Persistence` and does its JSON I/O with `System.IO` under `IAppDataPaths.LocalFolderPath/MessageStore/{syncId}` (same tree as before). Write rules unchanged: temp file → refuse 0 bytes → `.bak` copy → copy over main → delete temp; journal appends; files are UTF-8 without BOM. The ctor takes `IAppDataPaths`, `ILocalSettings`, `IRuntimeDiagnostics`, a log action and the localized "You" label (`Func<string>`). `ParticipantStripIdentity` moved to `Core.Helpers` so Persistence still references Core only. I/O traces are tagged `[MessageStore.IO]`; failures also go to diagnostics as `io-*` events. `Default.rd.xml` gives Persistence `Serialize="Required Public"` like the app assembly had (Newtonsoft over the outbox envelope). `MessageStoreTests` cover epoch rotation, sidecar copy, legacy/orphan cleanup, backups, outbox and journal on a temp folder.
- **S5 done.** `SchemaMigrationTests` build each table the way an older build left it (current shape minus the columns the store adds on init, plus the dropped thumbnail column where it existed), insert a row, open the store and check the row reads back, the columns exist and a second init is a no-op. Covered: `history_message`, `history_status`, `Chat`, `history_chat_preview`, `call_log`. Read/write round trips: `CallLogStoreTests`, `MovedStoresSmokeTests`, `MessageStoreTests`.

**Agent boundary:** S1–S2 OK on a cheaper model (mechanical + temp-dir tests). S3–S4 need
careful review / Opus if schema or wipe/syncId behaviour is touched. Sharing DB with
Background = Opus + explicit ask.

---

## Migration phases

Do in order. Each phase has a done check.

### Phase A — Close WinRT leaks behind existing ports

- Goal: façades and remaining client code call only Core/Socket abstractions for UI thread, settings, files, connectivity where already modelled.
- Touch: façade files under `src/Unison.Uwp/Services/WhatsApp/` that still `using Windows.*` (e.g. `ContactFacade`, `ConnectionFacade`, media path helpers).
- Done when: no new WinRT types are required on the façade public surface; remaining WinRT is only in adapters/stores/transport.

**Façades (done on this branch):** `ConnectionFacade` asks `INetworkAccess` (`WinRtNetworkAccess` holds `NetworkInformation`). `ContactFacade` waits for People-card return via `IAppLifecycle.WaitUntilForegroundAsync` (no `Window` / `CoreApplication`). Façade `.cs` files under `Services/WhatsApp/**` no longer `using Windows.*`.

**Client follow-up (this branch):** `MediaAvailability` no longer `using Windows.*` — document length goes through `IMediaCache.TryGetLengthBytesAsync` (`MediaCacheService` holds `StorageFile`). Startup quiet / memory headroom and `StartupPhaseTrace` use `IAppMemoryInfo` (`WinRtAppMemoryInfo`); `SyncBudget` low-memory probe likewise. Reconnect-toast suppress uses `ILocalSettings`; `OnPropertyChanged` marshals via `AttachedUiDispatcher` (no `CoreApplication`). Dead `using Windows.*` stripped from `WhatsAppService` partials. Remaining WinRT on stores / transport / DEBUG harness / other client IO stays until Phase B (adapters).

### Phase B — Finish WhatsAppService extraction (phases 3 and 4)

- Follow [WhatsAppService-Extraction](WhatsAppService-Extraction): move remaining clusters; then connection-only client (`Initialize` / connect / resume / suspend / broker / shutdown).
- Done when: ViewModels and façades do not need the god client for policy; `IWhatsAppService` (or successor) is lifecycle + façade-only raw events; `Attach*` orchestration into the client is gone.

### Phase C — Create `Unison.WhatsAppClient`

- Add `Unison.WhatsAppClient` (`netstandard2.0`) to the solution.
- References: `Unison.Core`, `Unison.Socket` (and thus Baileys transitively as today).
- Move façades + WinRT-free policy helpers from UWP into this project.
- Move **domain** helpers from `Unison.Core/Helpers` into Application **with the owning façade**; leave presentation helpers in Core.
- Where ViewModels still import domain helpers, route through façade contracts first so Core does not need to reference Application.
- UWP keeps adapter implementations and registers them in DI.
- Done when: Application builds with **zero** `Windows.*` / WinRT; Core `Helpers` no longer hosts WhatsApp client policy; UWP still runs against the same contracts.

**Scaffold (started):** project is named **`Unison.WhatsAppClient`** (not `Unison.Application`) — under namespace `Unison.*`, an `Application` assembly name collides with XAML `Application`. In `Unison.slnx` with Core + Socket refs; UWP references it.

**Façade moves:** `ProfileFacade` → `Profiles/`. `StatusFacade` → `Status/` (thumbs via `IStatusThumbnailMaterializer`). `ChatFacade` + `ChatPreviewReconciler` → `Chats/` (pin/read/delete via `IChatAccountActions` / `BridgeChatAccountActions`). `GroupFacade` + `GroupMetadataReader` → `Groups/` (wire IQs via `IGroupWireActions` / `BridgeGroupWireActions`; avatars via `IGroupAvatarActions`, implemented by `AvatarFetcher`). `ConnectionFacade` → `Connection/` (portable session provider + `IRuntimeDiagnostics`). `HistoryFacade` → `History/` (`IAppVisibility`, `IHistoryMessageThumbnailMaterializer` / `IStatusThumbnailMaterializer`, portable session + `IHistoryOnDemandSocket` for resync wait). `MessageFacade` → `Messages/` (presence/pin via `IMessageWireActions` / `BridgeMessageWireActions`; media via `IMediaAvailability` / `MediaAvailability`, renditions through the Core `IMediaDerivation` port). `ContactFacade` + contact helpers → `Contacts/` (`AvatarFetcher` and `ChatAvatarFetch` live in `Helpers/Contacts` and reach the wire through `IAvatarSocketProvider`, which the UWP `BridgeSessionProvider` implements; the group and channel slices extend `IAvatarSocket`). Portable `IWhatsAppSessionProvider` is in `Abstractions/`; UWP `BridgeSessionProvider` extends it with the live `SocketBridge`. The socket slices (`IWireConnection` + one per role) and the event args live in `Abstractions/` (no WinRT; `FileKeyStore` is read off the concrete `SocketBridge`), so every `Bridge*` wire adapter lives next to its façade and only `SocketBridge` itself stays in UWP.

**Helpers:** do **not** dump the whole `Unison.Core/Helpers` tree. Domain helpers that were **only** consumed by UWP (`WhatsAppService` / façades) + tests may move into `Unison.WhatsAppClient/Helpers/{History|Chats|…}` (namespace `Unison.WhatsAppClient.Helpers`) in closed batches — Core must not reference WhatsAppClient. Helpers still used by Core ViewModels/State stay until those call sites go through façade contracts. Presentation helpers stay in Core.

**First closed batch (done on this branch):** ~91 pure policy helpers under `History|Chats|Contacts|Groups|Messages|Connection|Diagnostics` that had no Core ViewModel/State inbound refs. Call sites take `using Unison.WhatsAppClient.Helpers`. Left in Core when coupled to contracts/State (e.g. `OutgoingFailureClassification` / `OutgoingSendAttemptOutcome`, `HistoryCatchUpContinueDecision`, mappers used by VMs).

**Follow-on closed batches (done on this branch):**

| Batch | Moved into `Unison.WhatsAppClient` | Left in Core / UWP |
|---|---|---|
| Outgoing send | `OutgoingTextSend`, `OutgoingMediaSend` | Retry/settlement types (`OutgoingTextSendRetry`, …) stay in Core (contracts + tests share them) |
| Receipts | `ReceiptReader` / `ReceiptFacts` (was UWP; Attrs via `TryGetValue`) | Group recipient count cache + metadata query: UWP `OutgoingReceiptHost` (was `WhatsAppService.Receipts`) |
| Group apply | `GroupMetadataApply`, `GroupRosterWriter` | `GroupRosterRules` / naming blacklist stay in Core (ViewModels) |
| History builders | `HistoryMessageBuilder`, `HistoryMediaFiller` | — |
| Outgoing support | `OutgoingChatMessage`, `OutgoingDocumentKinds`, `OutgoingMessageId`, `OutgoingSendSettlement`, `MediaFileExtensions` | `OutgoingFailureClassification` / `OutgoingSendAttemptOutcome` stay in Core (contracts) |
| Chat row pick | `ChatRowAvatarLookup`, `DuplicateChatRowPick` | — |
| Quotes | `QuotedContext` | — |
| History list hydrate | `HistoryChatPreviewApplier`; `IChatService.ApplyHistoryChatPreviewHydrate` | VM only wires PropertyChanged + batch UI; `ChatPreviewNormalizer` stays in Core |
| Open-chat strip | `TimelineListStrip`, `LiveChatPreviewApplier`, `ParticipantStripIdentity`; `IChatService.SyncListStripFromTimeline` | Detail VM delegates to façade |
| Group roster rules | `GroupRosterRules`; `IGroupService.MemberMatches` / `MembershipPersonKeys` | Info pane no longer imports the helper |
| Labels / media / Status UI | `MeaningfulChatLabel`, `ChatMediaFilter`, `StatusMediaDisplay`, `StatusItemDiagnostics` | `GroupIdPlaceholder` stays in Core (community presentation); VMs use `IContactService` / `IMessageService` / `IStatusService` |
| Pin aliases / preview fallback | `ChatPinStoreKeys`, `ChatPreviewMessageFactory`; `IChatService.ApplyLocalStateAliasFallback` / `RememberPinnedUnderAliases`; `IMessageService.CopyReactionState` / `TryCreatePreviewFallback` | List batch + detail no longer import those helpers |
| Mute deadlines / delete confirm / member resolve | `ChatDeletionPrompt`; `IChatService` mute deadlines + `ConfirmAndDeleteAsync`; `IGroupService.EnrichMember` / `ResolveMemberAvatar` / `ResolveMemberDisplayName` | `ChatMuteHelper` stays in Core (`ChatItem` / `ChatLocalState`); `GroupParticipantResolver` stays (State + lookup); list-row mute flyout uses `IChatService` deadlines |
| List order / community hubs | `ChatListDisplayOrder`, `CommunityListProjector`; `IChatService.SortChatsForDisplay` / `DeduplicateChatsByCanonicalJid` / `ProjectCommunityList` | `ChatListVisibleReconcile` / `CommunityHubPresentation` stay in Core (presentation / UI collection) |
| List search | `ChatListQuery`; `IChatService.MatchesChatListQuery` | `MentionLookupBuilder` stays in Core (shared strip/search labels) |
| Mentions / load-more page | `MentionSearch`, `TimelineLoadMorePage`; `IMessageService` mention + duplicate-page APIs | `ChatMessageOrder` stays in Core (State); `ComposerMentionDraft` stays in Core (composer presentation) |
| Unread / app-state flags / preview age | `ChatUnreadTally`, `AppStateChatMutation` (+ `ChatFlagChange`), `ChatPreviewStaleness` | — |
| Chat title replace / invite-subject blacklist | `ChatNameReplacement`, `GroupNameSyncBlacklist` | — |
| Live history map / usync alias file | `HistoryLiveMessageMapper`, `UsyncAliasFiling` | — |
| History listable / render / participant | `HistorySyncContentFilter`, `MessageRenderReader` (+ `MessageRenderInfo`), `WebMessageParticipant`, `MessageKeyAltJidScan`, `ProtoMessageUnwrap`, `ChatMessageMapper` / `ReactionPayloadMapper` (proto→domain) | Core keeps domain-only `IReactionMapper` / `IChatMessageMapper` (`MapIndividual`, Apply); `MediaPreviewTag` stays (presentation) |
| History row map / list tip | `HistoryMessageMapper`, `ChatPreviewTip` | `MessageTimestampValidity` / `LegacyDeletedPreview` stay (State + `ChatPreviewNormalizer`); `ChatMessageOrder` stays (State / VMs) |
| Deep-link list UI / reorder / timeline merge | `ChatListDeepLinkSyncUi`, `ChatListNamesAppliedRefresh`, `ChatListReorderTrigger`, `ChatTimelineLiveMerge`; `IChatService` / `IMessageService` APIs | `ChatTimelineMergeMode` stays in Core; `ListEnrichmentPhase` / `SyncPhaseStatus` stay (State + list localize) |
| List hold / self identity | `ChatListSyncHold`; `IChatService.ShouldHoldChatListRows`; `IContactService.IsSelf` | `SelfIdentity` stays (GroupParticipantLookup / State) |
| List enrichment phase gate | `IChatService.MatchesListEnrichmentPhase` | `ListEnrichmentPhase` stays in Core (State + façade); presentation helpers (`ReactionsBuilder`, `ChatListVisibleReconcile`, `MediaPreviewTag`, `ComposerMentionDraft`, …) stay in Core — VMs may call them directly |
| Timeline sort / insert index | `IMessageService.SortTimelineInPlace` / `FindTimelineInsertIndex` | `ChatMessageOrder` stays in Core (State / caches still import it) |
| Open-chat participant lookup | `IGroupParticipantLookup`; `IGroupService.CreateOpenChatParticipantLookup` / `InvalidateParticipantDirectChatIndex` / context-free `EnrichMember` | Implementation `GroupParticipantLookup` still in Core (State/Info factory still build `ParticipantResolutionContext`); presentation `MessageRunLayout` takes the interface |
| Utility policy (no Core inbound) | `FirstNonBlankText`, `UserJidShape`, `MediaCacheCleanPlan` | — |

**Inventory note (Phase C — movable domain closed on this branch):** orphan utilities (`FirstNonBlankText`, `UserJidShape`, `MediaCacheCleanPlan`) and VM→façade **NEEDS_CUT**s (incl. open-chat `IGroupParticipantLookup`) are done. WhatsAppClient has **zero** `Windows.*`. What remains under `Core/Helpers` is intentional:

| Stay | Why |
|---|---|
| Presentation (`ReactionsBuilder`, `MessageRunLayout`, `ChatListVisibleReconcile`, `ComposerMentionDraft`, `CommunityHubPresentation`, camera/UI math, …) | VMs / UWP code-behind may call directly |
| KEEP_STATE (`PushNameLookup` ← `ContactDisplayNames`; `OfflineReplaySummaryMerge`; `ChatMessageOrder`; `GroupParticipantResolver` ← `ChatAuthorProjection`; `SyncPhaseStatus` / `ListEnrichmentPhase` / `SelfIdentity` / `FirstSyncUiAvatarPolicy`; …) | Core State imports them; Core must not reference WhatsAppClient |
| KEEP_CONTRACT (`OutgoingFailureClassification` / `ConnectionStabilityExperiment`) | Shared with `IOutgoingMessageHost` / send settlement |

Further shrinking those rows is **State/contract seams** (or Phase E), not another MOVE_NOW batch. Phase C’s closed-batch work is done; continue with [WhatsAppService extraction](WhatsAppService-Extraction) Phase B (clusters 3→4).

**UWP-only helpers still in Core** (`CameraOrientationMath`, `CameraPreviewCropMath`, `MessageBubbleContextGestureGate`, `MessageLinkParser`): presentation / UI math with no WhatsApp policy. Leave in Core (tests live in `Unison.Core.Tests`; Core must not grow a UWP project reference). Moving them is optional Phase D host hygiene, not Phase C.

### Phase D — UWP as host only

- UWP = XAML + adapters + DI + thin connection host if anything remains of `WhatsAppService`.
- Prefer deleting the compatibility client once ConnectionFacade + SocketBridge cover lifecycle.
- Done when: solution layout matches the target diagram; Background still references **only** `Unison.Baileys`.

**In progress (Init shape on the live path):**

| Piece | Status |
|---|---|
| `IWhatsAppTransportFactory` / `UwpWhatsAppTransportFactory` | Done — only UWP news StreamSocket / MessageWebSocket |
| `WaTransportConnectOrder` + `WaTransportConnectAttempt` | Done — host picks primary/fallback |
| `SocketBridge.ConnectWithTransportsAsync` | Done — bridge receives transports; parameterless `ConnectAsync` throws |
| `IConnectionConnectOpenHost.ConnectAssignedTransportAsync` | Done — builds attempt and calls the bridge |
| `SocketBridgeRemoteHooks` | Done — façade app-state callbacks out of `BuildSocketBridge` |
| `IAppMemoryInfo.LimitBytes` | Done — client diagnostics no longer call `MemoryManager` |
| `IWhatsAppSessionProvider` | Unchanged — live lookup via `BridgeSessionProvider` |
| `WireSocketEventHandlers` / incoming pump | Wire attach moved into `UwpConnectionSocketSessionFactory`; offline-replay release body is `OfflineReplayRelease`. Pump: **Done** — DI singleton `IncomingMessagePump` required by the host; `DecryptedMessageWireOwner` maps the wire envelope and enqueues straight into the pump; health / resume / suspend call the pump directly (no host forwards) |
| `IConnectionSocketSessionFactory` / `UwpConnectionSocketSessionFactory` | Done — build + wire + transport open leave `WhatsAppService`; portable `ConnectionConnectOpen` owns the sequence |
| DI registers concrete `WhatsAppService` | Done — host ports resolve without casting `IWhatsAppService` |
| `ConnectionOpenHost` / `IConnectionSocketAssignment` | Done — portable open host; assignment port in Core; abort/clear + key-store journal helpers in WhatsAppClient |
| Portable connection **open** end-to-end | **Done** — `ConnectionConnectOpen` + `ConnectionOpenHost`; UWP only owns `_socket` field, dispose, and health-monitor start. **Not** moved (ask before Mobile risk): incoming pump, auto-reconnect / health-monitor timers |
| `ConnectionConnectAbortedJournal` | Done — prepare-abort reason strings portable (journal only; no pump/reconnect) |
| Reconnect / pairing / logout latches | **Done** — `ConnectionSessionFlags` (WhatsAppClient, DI singleton): suppress, fatal, session-established, 515 pending, count-pre-session-as-fatal, QR delivered, pre-session close streak. Host reads/writes the shared instance |
| Socket / auth slots | **Done** — `ConnectionSlot<T>` (WhatsAppClient, DI singleton per T: `IWireConnection`, `AuthState`). The host has no `_socket` / `_authState` fields; adapters share the slot. `ClearIf` = reference-equality clear |
| Health-monitor socket adapter | **Done** — `ConnectionHealthSocketHost` (UWP, own file) reads the socket slot; `IConnectionHealthOwnerPort` is only catch-up, soft reconnect, latch fatal + report. `CurrentSocketHealthHost` (WhatsAppClient) is `IIsCurrentSocketHealthyHost` over slot + flags. Loop policy unchanged in `ConnectionHealthMonitor` |
| Health / reconnect timers | **Done** — policy in WhatsAppClient (`ConnectionHealthMonitorOwner`, `SoftReconnectCoordinator`, `AutoReconnectLoopDispatch`, `TryStartPairingStage2ReconnectDispatch`). Host I/O is `ReconnectHost` (WhatsAppClient; owns the coordinator) over `IReconnectLifecyclePort` (`InitializeAsync` / `ConnectAsync` / `IsConnected`, reconnecting status, error, pairing trace, 515 pending, stop health, stage-2 fire). Timers and loop stay host-run as before |
| Wire-owner assembly | **Done** — wire owners are DI singletons in `App.ConfigureServices` (Phase D stages). The host constructor builds only `ConnectionOpenHost` (needs `this` as its port) and `ClearSessionOwner` (lambdas over host-only state: key store, auth slot, gates) |
| Host end state | **Done** — `ConnectionHost` is the connection owner: init / connect / ensure / pairing stage 2 / clear session, and the host ports those helpers call. Resume, broker transfer, suspend and shutdown go through their own hosts from `ConnectionFacade`; the duplicate public entries, the dead chat/name aliases and the unused `INotifyPropertyChanged` were removed. It is not deleted: what remains is connection state, and renaming it buys nothing |
| Host out of UWP | **Done** — `WhatsAppService` → `ConnectionHost` (`Unison.WhatsAppClient/Connection`), move-only. UWP keeps adapters: `BackgroundReconnectRequiredToast` (`IReconnectRequiredToast`), `SessionLoggerPairingTrace` (`IPairingTraceSink`), `AttachedUiDispatcher` as `IDispatcher`, `WinRtAppMemoryInfo`, `VerboseLog`. `CurrentSocketHealthHost` and `ConnectionHostDependencies` moved with it. `IWhatsAppSocket` then dropped ([Migration](Migration) item 9): slot holds `IWireConnection`, `Bridge*` adapters and slot readers take a `Func` of their slice |

### Auto batch after Phase D — Opus quick review

**Status:** executed on Auto (low/medium); **Opus quick review done** — see "Review result" below.

**Done (about 45 mechanical edits — 27 forwards, 11 flag getters, 4 block moves, usings/csproj; not 100):**

1. **~27 one-liner forwards inlined** onto owners/dispatches (`PublishConnectionUpdateDispatch`, `_softReconnect.Schedule`, `_catchUpFinish.Run`, `ConnectionPairingStage2.RunAsync`, …). Method-group ctor ports rewritten to the same targets.
2. **IncomingPump hygiene** — unused usings removed; summary fixed; file is ports-only.
3. **`WhatsAppService.SessionFlagsHost`** — suppress/fatal/pairing getters for soft-reconnect / auto-reconnect / resume / healthy-socket hosts.
4. **`WhatsAppService.HistoryHosts`** — `IHistoryHydrationBackfillHost` + `ISqliteHistoryQuietFinalizeHost` left the main blob.
5. **`WhatsAppService.Identity`** grew `IResolvedNameApplyHost` + `ISelfIdentityHealHost`.
6. **`WhatsAppService.HostAdapters`** grew `IPostSyncMaintenanceIoHost`, `IPostMessageEnrichmentHost`, wire-owner accessors + `ApplyHistorySyncFromWireAsync` / offline-replay notify helpers (moved as one contiguous block).
7. **csproj** registers the new partials; UWP ARM Debug builds; Core tests 4135 pass / 3 known fails.

**Opus checklist (minutes, not hours):**

- [ ] Spot-check 3–5 inlined call sites still match former private bodies (esp. `ScheduleAutoReconnect` → `_softReconnect.Schedule`, `TryStartPairingStage2Reconnect` → dispatch with `this`).
- [ ] `SessionFlagsHost` getters are pure; no reconnect body moved.
- [ ] `HistoryHosts` / `HostAdapters` / `Identity` usings complete (no silent wrong-type resolve).
- [ ] Wire-owner accessors still `internal` and reachable from `SocketEventHandlerWiring`.
- [ ] No FULL / pump / broker threshold changed (diff should be moves + deletes of wrappers only).

**Review result (Opus):** every inlined call targets the same owner/dispatch as the deleted wrapper, string literals untouched; the partial split is move-only (diffed removed vs added lines). Fixed: 8 XML doc comments orphaned by the wrapper deletions — 7 re-attached to the explicit host member that now carries the behaviour (515 window, keep-alive health, FULL latch, catch-up reconnect, hydration fallback, pairing stage 2, `LatchFatalSession` which the cut had dragged into `HistoryHosts`), 1 stale since before the batch deleted; `LatchFatalSession` indentation restored.

**Still Opus + on-device (do not Auto):** `ISoftReconnectIoHost` / `IAutoReconnectLoopHost` bodies, `_socket` field, wire owners to DI, adjacent FULL / silent chain pacing, broker transfer.

### Auto batch 2 after Phase D — host hygiene (forwards + partials)

**Status:** executed on Auto (Build 33); move/delete only — no FULL / pump / broker threshold change.

1. **Remaining one-liner forwards inlined** onto owners/dispatches (`RaiseSyncStatus` / catch-up banner / first-sync progress / FULL tracked request / hydration day retry / post-message enrichment / Persistence Persist*/Load* → `_freshnessRepair` / `_catalogDisk` / …). Method-group ctor ports rewritten to lambdas on the same targets. `NoteFullHistoryCatchUpProgress` kept (non-trivial).
2. **`WhatsAppService.HistoryHosts`** grew `IHistoryCatchUpHost` + `IHistorySyncHost` + `IHydrationDayRetryIoHost` (+ soft-reconnect thin forwards and catch-up helpers that only those hosts used).
3. **`WhatsAppService.Persistence`** grew `IOfflineReplayFlushIoHost` + `ResyncChatListAppStateFlagsAsync`.
4. **`WhatsAppService.DiagnosticsHost`** — `IRuntimeSnapshotSource.CaptureRuntimeSnapshot` left the main blob.
5. **`WhatsAppService.CtorWiring`** — private constructor body (~owners wiring) moved for navigation; ~48 wire owners still constructed there (not DI).
6. **`SessionFlagsHost`** left as-is (only `IConnectionResumeHost` members; inventing accessors for ctor lambdas was skipped).
7. Main `WhatsAppService.cs` ~2290 → ~820 lines. UWP ARM Debug + Core tests 4186 pass / 3 known fails.

**Still Opus + on-device (unchanged):** wire owners → DI, soft/auto-reconnect bodies, pump, broker transfer, FULL/silent pacing, deleting `WhatsAppService`.

### Phase D stage 1 — connection state + first wire owners from DI

**Status:** Opus, needs on-device check (pairing QR, logout from phone, network drop). One commit; roll back by reverting it.

1. **`ConnectionEventHub`** (`WhatsAppClient.Helpers`) is the `IConnectionEventSource` DI singleton. `WhatsAppService` no longer declares the eight connection events; it raises on the hub. `CurrentConnectionStatus` lives on the hub (the host property forwards). Raise semantics unchanged: direct invoke, `RaiseReport` wrapping only where it already was.
2. **Shared latches out of host fields** (DI singletons): `SessionEstablishedGate` (was `_sessionEstablishedTcs`), `FirstSyncListHoldState` (was the three `_firstSyncList*` bools), `DecryptedEventCounter` (was the two decrypted diagnostics longs).
3. **Wire owners built in `App.ConfigureServices`:** `QrCodeWireOwner`, `SocketFacadeWireOwner`, `InboundWireNodeOwner`, `DecryptedMessageWireOwner`. The host gets them through `ConnectionHostDependencies` (UWP-only parameter object; dies with the host). `SocketEventHandlerWiring` still reaches them through the host accessors.
4. Still built in the host ctor: owners whose ports close over host-only state or methods (session init / socket error / connection update / auth / history sync / offline release / clear session / catch-up and FULL owners). Each needs its remaining host port extracted first.

### Phase D stage 2 — reconnect adapter from DI

The soft/auto-reconnect **bodies** already lived outside the host (`SoftReconnectCoordinator` + `AutoReconnectLoopDispatch` policy, `ReconnectHostAdapter` I/O). What was left: the host built the adapter with `this`. Now `ReconnectHostAdapter` and `CurrentSocketHealthHost` are DI singletons; the adapter resolves `IReconnectLifecyclePort` lazily (the host takes the adapter's coordinator in its ctor, so an eager port would be a cycle). The loop error goes straight to `ConnectionEventHub`; `RaiseReconnectLoopError` left the port. No delay / attempt / threshold change. Health monitor timers stay on the host (not asked).

### Phase D stage 3 — FULL / on-demand pacing out of the host (move-only)

Tier-dependent pacing (silent FULL lot gap, catch-up idle abort, stagnant cycles, finalize quiet) was already on `SyncProductPolicy`. The fixed timings the host still held as private constants (ON_DEMAND 20 s, FULL 15 min, catch-up progress poll 8 s, freshness 30 min, backfill 8 h / 40 chats, hydration settle 25 s / batch 10 / page 50 / 5 pages) moved to `HistoryOnDemandPacing` (`WhatsAppClient.Helpers`). `HistoryOnDemandPacingTests` pins every value, so a retune shows up as a test edit. No number changed. The FULL / silent-chain **owners** are still built in the host ctor: their ports close over the catch-up banner, finish owner and freshness checks.

### Phase D stage 4 — history catch-up cluster leaves the host

The host now shrinks by **cohesive clusters**, not owner by owner: moving a single owner into `App.ConfigureServices` while its ports still call back into the host does not shrink anything.

`HistoryCatchUpHost` (`Unison.WhatsAppClient/Helpers/History`, DI singleton registered by UWP) owns the FULL / catch-up / silent chain / ON_DEMAND hydration / first-sync release owners (about 30) and their per-session state (last sync type and time, identity-refresh latch, hydration fallback stamp, on-demand dispatch). It implements `IHistorySyncHost`, `IHistoryCatchUpHost`, `ISqliteHistoryQuietFinalizeHost`, `IHistoryHydrationBackfillHost` and `IHydrationDayRetryIoHost`; DI resolves `IHistorySyncHost` / `IHistoryCatchUpHost` to it instead of `WhatsAppService`. What it still needs from the connection owner goes through `IHistoryCatchUpHostPort` (resolved lazily, same pattern as `ReconnectHostAdapter`): stop health monitor, publish connection status, schedule post-message enrichment, startup quiet wait, enable scheduled persist. `EnsureConnectedAsync` comes from `IConnectionEnsureHost`. It never sees the transport type: readiness and soft-reconnect teardown go through `IConnectionSocketControl` (UWP `SlotConnectionSocketControl` over `ConnectionSlot<IWireConnection>`), on-demand stanzas through the DI `IHistoryOnDemandSocket`.

Move-only: owner bodies, construction order and every threshold are unchanged; Debug output prefix is `[HistoryCatchUpHost]`. Needs on-device check (first sync after pairing, FULL catch-up after a long offline gap, resync conversations from settings). Next clusters: connection (pairing / auth / socket error / logout / clear session), then persistence and startup.

`ConnectionSessionHost` (`Unison.WhatsAppClient/Helpers/Connection`, DI singleton) is the connection cluster: `PersistAuthStateOwner`, `MarkPairingRestartPendingOwner`, `InvalidateCurrentSocketOwner`, `NotifyServerLogoutOwner`, `RaiseSessionClearedOwner`, `AuthStateWireOwner`, `SessionInitializedOwner`, `SocketErrorOwner`, `ConnectionUpdateOwner`, and the fatal latch / stream-error report. Socket access is `IConnectionSocketControl`; what it needs from the host is `IConnectionSessionHostPort` (lazy). `SocketEventHandlerWiring` still reaches the wire owners through the host's forwarding properties. `ClearSessionOwner` is still built in the host, but its disk / OS steps (AuthStore, Signal key store, Noise store, message / roster stores, toasts, tiles) go through `ISessionStorageWipe` (UWP `UwpSessionStorageWipe`, DI). Only connection teardown and the in-memory / UI clear stay as host lambdas.

`ChatCatalogPersistenceHost` (`Unison.WhatsAppClient/Helpers/Chats`, DI singleton) is the persistence cluster: persist scheduler, debounce timers, row buffer, `ChatCatalogDiskPersistence`, `OfflineReplayFlush`. It needs nothing from the host. The host and the facades share one `IMessageStore` (DI); before this stage the host built a second `MessageStore`, and epoch rotation on wipe/resync only reached the host's copy.

#### Where stage 4 stops

`WhatsAppService` went from about 5,000 lines (before stage 4) to about 2,950 after the startup, offline-replay and reconnect cuts. It is **not** deleted in this round, and it is not yet only the transport shell. What remains, and why:

- **Transport shell (stays in UWP by design):** connect / open through `UwpWhatsAppTransportFactory` + `SocketBridge`, socket assign / dispose, health-monitor IO, broker transfer / reclaim and reconnect consume (`SocketActivityInformation`), reconnect-required toasts, `NoiseSessionStore`. `AuthStore` and `FileKeyStore` now live in `Unison.WhatsAppClient/Helpers/Connection` (credentials through `IAuthCredentialSlot`, files through `IAppDataPaths`); UWP only constructs them.
- **Startup / maintenance cluster (done):** `StartupMaintenanceHost` (`Unison.WhatsAppClient/Helpers/Connection`) owns `LoadPersistedUiStateOwner`, `DeferredStartupMaintenanceOwner`, `ReleaseMemoryOwner`, `PostSyncMaintenanceOwner`, `ResyncConversationsOwner` and `SelfProfileAuthSync`, plus the persisted-UI load gate and deferred-startup once latch. Connection init, quiet/memory waits and the phone INPC stay on `IStartupMaintenanceHostPort` (`WhatsAppService`). DI resolves the host; `ConnectionHostDependencies` forwards it.
- **Offline replay wire (done):** `OfflineReplayWireHost` (`Unison.WhatsAppClient/Helpers/Connection`) owns `HistorySyncWireOwner`, `OfflineReplayReleaseOwner`, the first-release latch and `OfflineSyncedWatchdog` (open / synced / close sync moved verbatim). Readiness reads `IConnectionSocketControl.IsTransportOpen` / `IsHandshakeComplete`.
- **Reconnect I/O (done):** `ReconnectHost` (was the UWP `ReconnectHostAdapter`) and `IReconnectLifecyclePort` live in WhatsAppClient. The pairing-trace `SessionLogger` line stays on the host behind `IReconnectLifecyclePort.TraceScheduleAutoReconnectReason`.
- **Storage wipe port (done):** `ISessionStorageWipe` / `UwpSessionStorageWipe`. Also from DI now: the one `AuthStore` (same instance as `IAuthPersistence`; it guards against writing an empty state over unreadable credentials, so two instances must not exist), `BackgroundDisplayNamesPersistence`, `ActiveChatCacheSideEffects` (resolved at startup after the host) and `OutgoingReceiptHost`.
- **Still in the host, on purpose:** `ClearSessionOwner` construction (connection teardown + UI clear lambdas); `ConnectionOpenHost` (a pure forward over `IConnectionSocketAssignment`, which closes over `WireOwner = this` and the health-monitor start); `ConnectionHealthSocketHost` / `CurrentSocketHealthHost` (both read `IWireConnection` and sit next to the health loop); the health loop and timers (host-run until asked); broker transfer (a feature; never fake a handoff); FULL / silent pacing (behaviour change, not refactor).
- **Compatibility surface:** the members App and the UI still call on the client.

The move-only path ends here. Further shrink needs a socket abstraction or a feature decision (the storage wipe port is done).

### Phase E — client-owned public I/O

Long-term goal: `Unison.WhatsAppClient` publishable / reusable without dragging Unison UI models — a portable WhatsApp **policy** library whose **entry and exit** types live on the client (or a thin contracts package next to it), not on Unison.Core ViewModel-shaped models.

Façades still expose the same `I*` contracts to ViewModels, but those contracts now live in `Unison.Domain`, and WhatsAppClient no longer references `Unison.Core` (§ Phase E — flip done as an assembly split). The client is portable vs WinRT and vs Unison’s ViewModels. It still shares the bindable `ChatMessage` / `ChatItem` models with the UI (§ Phase E — closed at mutations).

#### Phase E — Auto batch (envelopes, no csproj flip)

Done under `WhatsAppClient/Io/`:

| Surface | Ports / requests |
|---|---|
| Send text | `IMessageTextIo`, `SendTextRequest`, `OutgoingQuoteRequest` |
| Send media | `IMessageMediaIo`, image/audio/document requests |
| React / pin / delete | `IMessageReactIo`, `IMessagePinIo`, `IMessageDeleteIo`, `MessageTargetRequest` |
| Chat flags / read | `IChatFlagsIo`, `SetChatPinnedRequest`, `SetChatFavoriteRequest`, `MarkChatReadRequest` |
| Shared | `ChatMessageDto` (+ media URI / batch fields) |

Owners and façades speak requests/DTOs on the client side; Core `IMessageService` / `IChatService` stay as adapters for ViewModels. Kind fields are **strings**, not mirrored enums. Timeline/persist still hold Core `ChatMessage` / `ChatItem` internally.

#### Phase E — closed at mutations (decided)

Mutations stop at the envelopes above. The rest stays on the shared `ChatMessage` / `ChatItem` on purpose. The csproj flip happened anyway, as a move (next section), so this decision no longer blocks it.

**Why:** the timeline cache and the UI share the same `ChatMessage` instances. Receipts, status, media hydration (`Ensure*Available`, `PrepareLocalPlaybackInBackground`) and inbound appliers mutate those instances, and XAML updates through property change. A request → DTO → `ToBubble` round trip hands out a **copy**, so anything written afterwards never reaches the screen. The first send batch hit exactly that: audio playback prep ran on a copy until it moved inside `OutgoingMediaSend`, onto the bubble the timeline accepted.

**Rule for envelope adapters:** a DTO is a read-only snapshot. Anything that mutates a bubble (playback prep, media URI, status) runs inside the owner, on the instance the timeline holds, before the DTO is built. Never on `ToBubble(dto)`.

**Stays Core-shaped:** load/timeline APIs, `Ensure*Available`, inbound wire appliers (`AcceptIncoming*`, `ApplyIncoming*`), receipt/status apply, persist, other façades’ list/projection helpers.

**Reopening it** means a UI-owned bubble model fed by client change events (not DTO copies). That is a redesign; plan it first, do not slice it mechanically. Stages E1 and E2 of the plan below are that redesign.

#### Phase E — flip done as an assembly split

The flip shipped without waiting for E1/E2. Everything the client and the stores read moved, unchanged, from `src/Unison.Core` into a new `src/Unison.Domain` project:

| Project | Holds | References |
|---|---|---|
| `Unison.Domain` (343 files) | Models, contracts (including `Contracts/WhatsApp`), state, mappers, product policy, pure helpers | Nothing in Unison |
| `Unison.Core` (226 files) | ViewModels, factories, navigation, the helpers, models and contracts only the UI reads | `Unison.Domain` |
| `Unison.WhatsAppClient` | Façades and owners | `Unison.Domain`, `Unison.Socket` |
| `Unison.Persistence` | SQLite stores | `Unison.Domain` |

Namespaces stay `Unison.Core.*` (Domain sets `RootNamespace` to `Unison.Core`), so no `using` changed, and moving a type across later is a file move. The set was the transitive closure of every Core type WhatsAppClient names. The compiler then added the extension-method classes and the four types Persistence needed.

What this settles: the client cannot reach a ViewModel, a factory or navigation, and a test host can compile WhatsAppClient + Socket + Baileys + Domain with no Core. That is the E6 exit check, with Domain standing in for the planned Contracts package.

What it does not settle: Domain still carries the bindable `ChatMessage` / `ChatItem` and `ObservableCollection<ChatItem>` state, because the UI and the client share those instances. E3 and E4 (separate Contracts package, client-only models moved into the client) become optional tidy-ups, and E5 is met as far as assemblies go. E1/E2 stay a behaviour redesign, not scheduled.

#### Phase E — reopen plan (historical; E3–E6 met by the split)

Measured before planning: 412 of 737 WhatsAppClient files use `Unison.Core`. 91 Core model types are referenced, led by `ChatItem` (71 files) and `ChatMessage` (70). The client implements the façade interfaces in `Core.Contracts.WhatsApp` (135 files). It also uses `Core.State` (97) and `Core.Helpers` (193). The flip is therefore a change of ownership, not a reference edit. Each stage below lands alone, keeps the suite green and the UWP build passing, and has an exit grep.

| Stage | What moves | Exit check | Device run |
|---|---|---|---|
| E1 — bubble ownership | Core gets a UI-owned `MessageBubble` (property change) that the chat timeline holds. The client keeps a plain message record and raises `MessageChanged(chatJid, messageId, change)` deltas. Every mutation site listed in "Stays Core-shaped" (receipts and status, `Ensure*Available`, playback prep, inbound appliers, reactions, revoke, edit) emits a delta instead of writing a shared instance | No WhatsAppClient write to a `ChatMessage` property the XAML binds. One test per mutation kind proves that the delta reaches the bubble | Yes: ticks, media download, audio playback, reactions, revoke, all on a live chat |
| E2 — chat row ownership | Same for the list: Core `ChatRow` fed by `ChatChanged` deltas. `ChatStateStore` splits into client state (plain) and the Core `ObservableCollection` | No WhatsAppClient reference to `ObservableCollection<ChatItem>` | Yes: unread, preview, pin, archive, typing |
| E3 — shared vocabulary | New `Unison.WhatsApp.Contracts` (netstandard2.0, no references) for the primitives both sides read (`ChatPreviewKind`, `ChatMessageKind`, `MessageSendState`, `ChatKind`, …). Moved, not mirrored | One definition per enum; Core and the client both reference Contracts | No |
| E4 — client-only models | Models only the client reads (`HistoryMessage*`, `ReceiptFacts`, `IncomingRouteTrace`, `PendingReaction`, `GroupMemberHint`, …) move into WhatsAppClient | `rg "using Unison.Core.Models" src/Unison.WhatsAppClient` lists only E5 leftovers | No |
| E5 — façade contracts | `Core.Contracts.WhatsApp` interfaces move to Contracts, in client I/O types (the existing `Io/` envelopes). Core ViewModels keep calling them through Core-side mappers at the composition root | No ViewModel-shaped type in a façade signature | Smoke |
| E6 — helpers and the flip | Pure helpers the client uses move to the client or Contracts. WhatsAppClient drops `Unison.Core` from its csproj | A test-host project compiles against WhatsAppClient + Socket + Baileys + Contracts with no Core | Full regression |

Rules while it runs: no dual model trees between stages (move, never copy), and pacing knobs are untouched. E1 and E2 are where live updates can silently break, so neither ships without its device run.

Status: E3–E6 met by the `Unison.Domain` split above (no Contracts package; Domain plays that role). E1 and E2 are not started and not scheduled; they need an explicit ask and a device run each.

| Now (C/D) | Later (E) |
|---|---|
| `IMessageService.Send…` takes/returns Core `ChatMessage` / strings already in Core contracts | Client DTOs / request–response records on the client surface (`SendTextRequest`, `ChatMessageDto`, …) |
| Core ViewModels call `I*` in Core; implementation is WhatsAppClient | Core (or a host mapper) maps client I/O ↔ Core models at the composition root / thin adapter |
| One enum vocabulary in Core (`ChatPreviewKind`, …) | Client may expose its own wire-facing or policy-facing enums **only where the concept diverges**; prefer shared primitives (`string` jid, `DateTime`, status codes) over mirrored enum pairs |

**How to grow toward E without a big-bang rewrite**

1. Do **not** duplicate enums or models during C/D “because E is coming”.
2. Prefer **new** façade methods to take explicit parameter objects (still Core types today if that is what contracts use).
3. When cutting a VM → domain-helper call, put policy on the façade and leave presentation (`ChatPreviewNormalizer`) in Core — that seam is what E will map across later.
4. A dedicated E pass then: move or wrap `Contracts/WhatsApp` I/O onto the client assembly; leave Core with presentation models + mappers; WhatsAppClient drops the Core **models** reference if contracts no longer need them (Core may still be referenced for nothing, or only via an optional adapter package).

**Done when (E):** a second host can reference WhatsAppClient + Socket + Baileys and speak only client I/O types — no `Unison.Core` ViewModels/models required to call the client.

---

## Non-goals

- Immediate rename of `Unison.Baileys` → Protocol (document the mental model only).
- Passing `StreamSocket` (or other WinRT handles) into Application / façades / Socket constructors.
- A second WhatsApp client implemented in parallel with `WhatsAppService`.
- Merging Application into Baileys or Socket.
- **During C/D:** dual Core↔client model/enum trees for the same concept (deferred to Phase E; see above).

---

## Risks

| Risk | Why it matters |
|---|---|
| Background pulls Core/Socket/Application | Breaks the out-of-process size/isolation rule |
| Broker transfer faked or moved up the stack | `TransferToBrokerAsync` must stay on the live transport; answer true only when ownership moved |
| Dual transport interfaces (`IWhatsAppTransport` vs `IWaTransport`) | Keep the adapter; do not widen both during the move |
| Remaining `Attach*` / pump ordering | Extraction phase 3 owns these; moving packages early freezes the wrong seams |
| Premature project move with `using Windows` left in façades | Application would become UAP and lose the point of the split |

---

## Done criteria (summary)

| Phase | Testable check |
|---|---|
| A | Façade public API free of WinRT; adapters own `Windows.*` |
| B | Extraction wiki phase 4 target surface; no policy growth on `IWhatsAppService` |
| C | `Unison.WhatsAppClient` builds as `netstandard2.0` with no WinRT |
| D | UWP is host-only; Background → Baileys only (unchanged rule) |
| P | WhatsAppClient / Socket / Baileys free of tier / frugal / memory reads; product decisions in Core services over façade contracts; Core drops the Baileys reference |
| E | Client public I/O types owned by WhatsAppClient (or sibling contracts); Core maps at the host edge; second host can call client without Core UI models |

---

## After this page

Implementation work starts on a **code** branch after phase A/B progress, not by editing `src/` on the docs branch that introduced this page. Update [Architecture](Architecture) project graph when `Unison.WhatsAppClient` actually lands.
