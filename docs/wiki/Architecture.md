# Architecture

Unison is split so that **WhatsApp protocol and session** live in a portable library, while **UWP** owns UI, persistence, and platform adapters. ViewModels talk to **domain facades**. Facades talk either to `Unison.Socket` (new path) or to `WhatsAppService` (compatibility client). The background task still owns the **raw TCP socket** when the app is suspended; transferring that socket onto the new stack is a later step.

## Design rules

1. **Wire ≠ domain.** `ConnectionHandler` connects, handshakes, frames, and correlates IQs. It never calls a use case and never holds chats or messages.
2. **Session ≠ host.** `WhatsAppSession` is the small composition root (`makeWASocket` over `makeSocket`). Feature modules attach to its dispatcher. Reconnect policy lives in the UWP host.
3. **Facades own policy.** Screens subscribe to `IConnectionService`, `IMessageService`, `IContactService`, and the other WhatsApp contracts — not to raw client events.
4. **Core has no XAML.** `Unison.Core` and `Unison.Domain` are netstandard2.0. WinRT types stay in `Unison.Uwp` behind interfaces.
5. **The client never sees ViewModels.** `Unison.WhatsAppClient` and `Unison.Persistence` reference `Unison.Domain` only. `Unison.Core` (ViewModels, factories, navigation, presentation helpers) sits on top of Domain. A type the client or a store needs belongs in Domain; a type only the UI reads stays in Core.
6. **Background has no Core.** The out-of-process task references `Unison.Baileys` + `Unison.Proto` for the broker. **Spike C2 exception:** it may also reference `Unison.Socket` solely for `PeriodicSilentConnect` (TimeTrigger silent MD login when the process is dead). No ViewModels, no SQLite writes in the winmd.

## Project graph

```mermaid
flowchart TB
    Uwp["Unison.Uwp<br/>UWP app, facades today, SocketBridge"]
    Core["Unison.Core<br/>ViewModels, presentation"]
    Domain["Unison.Domain<br/>contracts, models, state"]
    Persist["Unison.Persistence<br/>SQLite stores"]
    App["Unison.WhatsAppClient<br/>facades + domain helpers"]
    Socket["Unison.Socket<br/>session, use cases, events"]
    Baileys["Unison.Baileys<br/>Noise, Signal, binary XML, proto"]
    Bg["Unison.Background<br/>SocketActivity task"]

    Uwp --> Core
    Uwp --> App
    Uwp --> Persist
    Uwp --> Socket
    Uwp --> Baileys
    Uwp --> Bg
    Core --> Domain
    Persist --> Domain
    App --> Domain
    App --> Socket
    Socket --> Baileys
    Bg --> Baileys
    Bg -.->|C2 silent connect only| Socket
```

| Project | Target | Role |
|---|---|---|
| `Unison.Uwp` | UAP 10.0.16299+ | App, views, DI, stores, `SocketBridge` (façades still here until phase C move) |
| `Unison.Core` | netstandard2.0 | ViewModels, factories, navigation, presentation helpers; references Domain |
| `Unison.Domain` | netstandard2.0 | Contracts, models, state, product policy and pure helpers shared by Core, client and stores (namespaces stay `Unison.Core.*`) |
| `Unison.WhatsAppClient` | netstandard2.0 | Facades + domain helpers over Domain and Socket (see [Netstandard WhatsApp client](Netstandard-WhatsApp-Client)) |
| `Unison.Persistence` | netstandard2.0 | SQLite stores over `IAppDataPaths`; references Domain |
| `Unison.Socket` | netstandard2.0 | Baileys 7.0.0-rc14 session and protocol |
| `Unison.Baileys` | netstandard2.0 | Crypto, Noise, Signal, protobuf, `AuthState` |
| `Unison.Background` | UAP winmdobj | Out-of-process broker; Baileys/Proto; **Spike C2 exception:** `Unison.Socket` only for `PeriodicSilentConnect` (TimeTrigger silent login) |

Solution file: `Unison.slnx`. Ignore the nested stub `src/Unison.Socket/Unison.Socket/` (empty WinUI project). The real library is `src/Unison.Socket/Unison.Socket.csproj`.

## Runtime layers

```mermaid
flowchart TB
    subgraph ui [UWP UI]
        Views[Views / XAML]
        VMs[ViewModels in Core]
    end

    subgraph domain [Domain facades]
        Conn[ConnectionFacade]
        Msg[MessageFacade]
        Chat[ChatFacade]
        Contact[ContactFacade]
        Profile[ProfileFacade]
        History[HistoryFacade]
        Status[StatusFacade]
    end

    subgraph client [Compatibility client]
        WA[WhatsAppService]
        Bridge[SocketBridge]
    end

    subgraph socket [Unison.Socket]
        Session[WhatsAppSession]
        Handler[ConnectionHandler]
        UC[Use cases + feature modules]
    end

    subgraph proto [Unison.Baileys]
        Noise[NoiseHandler]
        Signal[SignalHandler]
        Auth[AuthState / KeyStore]
    end

    subgraph wire [Transport]
        WS[StreamSocketWebSocketTransport]
        Raw[RawWebSocketConnection]
        Broker[Background task]
    end

    Views --> VMs
    VMs --> Conn & Msg & Chat & Contact & Profile & History
    Conn & Msg & Chat & Contact & Profile & History --> WA
    Conn & Profile & History --> Session
    WA --> Bridge
    Bridge --> Session
    Session --> Handler
    Session --> UC
    Handler --> Noise
    UC --> Signal
    Handler --> WS
    WS --> Raw
    Raw -.-> Broker
```

Solid arrows are the live path. The dashed arrow to the broker is **implemented in the UWP transport** but **not yet called** by `SocketBridge`. See [Background broker](Background-Broker) and [Migration](Migration).

## Mental model: three owners

| Concern | Owner | Examples |
|---|---|---|
| Wire | `ConnectionHandler` | WebSocket, Noise handshake, IQ correlation, keep-alive |
| Protocol operations | Use cases + modules | send, receipts, retries, media, groups, USync, app-state, history |
| Domain policy + UI state | Facades + `WhatsAppService` | when to refresh names, chat list, persist, composer |

v6.9 already split **connection client vs policy**. The socket PR then split the **client** itself: protocol/session moved into `Unison.Socket`; `WhatsAppService` remains the in-memory chat store and send/history body until those flows finish migrating.

## SocketBridge

`Unison.Uwp/Client/SocketBridge.cs` implements the client's socket slices over `WhatsAppSession`: `IWireConnection` (state, health, diagnostics, lifecycle; what the socket slot holds) plus one slice per role (`IMessageWireSocket`, `IGroupWireSocket`, `IChatAccountSocket`, `IChannelWireSocket`, `IHistoryWireSocket`, `IContactWireSocket`, `IAvatarSocket`). Each consumer names only its slice. The old god interface `IWhatsAppSocket` is gone.

That is intentional:

- `WhatsAppService` already talked to one connection through one interface (`IWhatsAppSocket`, since split into the slices above).
- Replacing the connection first, without dismantling the 16k-line client in the same step, is how a real account could move onto rc14.
- Facades that are ready (`ConnectionFacade`, `HistoryFacade`, `ProfileFacade`, parts of `ContactFacade`) reach `WhatsAppSession` directly via `IWhatsAppSessionProvider`.

Broker transfer and reclaim go through `ConnectionHandler` and answer `true` only when ownership actually moved. Two things the bridge **does not fake**:

1. **Legacy app-state raw events** — `AppStateModule` decodes patches inside the session; changes arrive as callbacks.
2. **Cold restore of a broker-owned socket** — opt-in (`BrokerColdRestoreEnabled`); by default the next connect after process termination closes that socket and opens a new transport.

## WhatsAppService today (`ConnectionHost`)

Renamed `ConnectionHost` and moved to `Unison.WhatsAppClient/Connection`; UWP only supplies
adapters (`IDispatcher`, `IAppMemoryInfo`, `IReconnectRequiredToast`, `IPairingTraceSink`).
Still the concrete singleton registered in `App.ConfigureServices` (host ports + lifecycle).
`IWhatsAppService` is gone — UI uses façades (`IConnectionService`, …). It still owns:

- Connect / resume / persist
- In-memory `Chats` collection and message caches
- Outbox/send transport (history apply is SQLite on `HistoryFacade`)
- Avatar apply + group fallbacks
- Presence subscribe
- Memory-pressure and suspend hooks

The type is `partial` (`WhatsAppService.Connection.cs`, `.Media.cs`, `.Groups.cs`, …) so cluster extractions stay reviewable. **Partials are the same class** — façades talk to host ports / domain contracts, not an aggregating client interface. Moving a cluster means cutting methods onto a façade, not calling the partial file. Plan and leftover UI leaks: [WhatsAppService extraction](WhatsAppService-Extraction).

Facades extracted **policy** around it (pairing/logout, pin/mark-read, contact overlay, profile picture IQ, history resync that waits for the phone). Screens should not subscribe to raw client events; those are for façades only (`IConnectionEventSource` and peers).

## Data that persists

| Store | Where | What |
|---|---|---|
| `AuthStore` | `LocalSettings` container `WhatsAppAuth` | Credentials (`AuthState` JSON) |
| `FileKeyStore` | `SignalKeys\` | Sessions, prekeys, sender keys, app-state keys |
| `SqliteLidMappingStorage` (Persistence, via `LidMappingStorageAdapter`) | SQLite | PN ↔ LID map (durable). RAM LRU is tier-capped; Mobile never full-warms — see [Socket stack](Socket-Stack#addressing-lid-not-jidalias) |
| `ChatStore` / `PersonStore` | SQLite | Local chat flags (mute/pin) and people |
| `MessageStore` | App data JSON | Leftover identity sidecars (contact names / aliases); chat/message JSON no longer the live path |
| `HistoryChatPreviewStore` | SQLite `history_chat_preview` | List catalog, schema 6: `ChatStatus` Active/Deleted/Archived plus `DeletedAtUtc` tombstone; history chunks apply as **delta** (insert new / update lifecycle + tip when newer); UI hydrates via `ChatPreviewChunkPersisted` |
| `HistoryMigrationStore` | SQLite `history_migration` | Gate: history batch landed for current MessageStore epoch |
| `HistoryMessageStore` | SQLite `history_message` + `history_message_reaction` | Timeline bodies, quote/pin/revoke, reactions; schema 5; history chunks skip existing bodies (`PreferDeltaSkipExistingBodies`) while still applying side effects |
| Broker journal | `broker-frame-*.bin` (UBJ2 / UBD3) | Ordered frames + Noise checkpoint while backgrounded |

### The credential value has an 8 KB ceiling, so only credentials go in it

A `LocalSettings` value is capped at 8192 bytes and writing past it throws (`0x80073DC8`, "the size
of the state manager setting value has exceeded the limit"). The keys are fixed-size and come to
roughly 1 KB, so they fit with room to spare — but `SenderKeyMemory` used to sit in the same value,
recording per group every participant **device** that already holds our sender key. A 50-member
group runs around 2 KB, so a few active groups reached the ceiling, and the write that overflowed it
was the group send itself: relaying emits `CredsUpdate`, which saves, which threw.

It now lives in `sender-key-memory.json` in `LocalFolder`, written after the credentials and never
in their way. It is a bandwidth cache: losing it re-sends the sender key to every member, which
costs traffic, not correctness — so that write is allowed to fail quietly, while the credential
write is not. Installs written before the split still carry the memory inline and are migrated on
the next load.

**Do not put anything unbounded back in that value.** The failure is not a lost write: credentials
stop saving from that point on, and a load that cannot read them looks exactly like "never paired".
Which is why `AuthStore` now tells the two apart — when a saved account is present but unreadable,
it refuses to write an unregistered state over it, so one bad read costs a session instead of the
device link. A pairing the user completes is registered, and does replace it.

## Where to go next

- Protocol internals → [Socket stack](Socket-Stack)
- Facades, DI, ViewModels → [Application layer](Application-Layer)
- How to write new code → [Coding standards](Coding-Standards)
- UI waits and storm coalescing → [UI work scheduling](Ui-Work-Scheduling)
- Suspended socket and toasts → [Background broker](Background-Broker)
- Shell, chat UI, i18n → [UI and shell](UI-and-Shell)
- Remaining work → [Migration](Migration)
- Client → façades (phases 0–4) → [WhatsAppService extraction](WhatsAppService-Extraction)
