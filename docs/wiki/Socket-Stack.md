# Socket stack

`Unison.Socket` is a **netstandard2.0** port of **Baileys 7.0.0-rc14**. It has no WinRT, no SQLite, and no NuGet packages of its own. It references only `Unison.Baileys`.

Almost every file starts with `Ports: rc14 <TypeScript path>`. That comment is the map back to upstream.

## Split: `makeSocket` vs `makeWASocket`

| Baileys | Unison |
|---|---|
| `makeSocket` (`src/Socket/socket.ts`) | `ConnectionHandler` |
| `makeWASocket` (assembly over `makeSocket`) | `WhatsAppSession` + host-attached modules |
| `makeMessagesSocket` / recv | `MessageModule` |
| media half of messages | `MediaModule` |
| `makeChatsSocket` | `AppStateModule` + `ChatsModule` |
| `makeGroupsSocket` | `GroupsModule` |
| `Defaults/index.ts` | `SocketConfig` |
| `Types/Events.ts` + `event-buffer.ts` | `WaEventKind`, `WaEventBuffer` |
| `WAUSync/*` | `USync/` |
| `lid-mapping.ts` | `LidMappingStore` |
| `message-retry-manager.ts` | `MessageRetryManager` |
| `offline-node-processor.ts` | `OfflineNodeProcessor` |

### ConnectionHandler

Owns the wire only:

- Connect the `IWaTransport`
- Noise XX handshake (`NoiseHandler` from Baileys)
- Frame / unframe binary nodes
- Correlate IQ `id` with replies (`QueryAsync`)
- Keep-alive
- Publish `ConnectionUpdate`

It **never** calls a use case, **never** stores chats, and **never** reconnects. Features register routes on `NodeDispatcher`. Reconnect is the host reacting to `WaEventKind.ConnectionUpdate`.

Node handlers run **outside** the read loop so a handler can `QueryAsync` without deadlocking (documented deviation from Node).

### WhatsAppSession

Small composition root. Constructor wires:

1. `WaEventBuffer` (or an injected bus)
2. `ConnectionHandler`
3. `PairingFlow` (QR + phone-number link code)
4. `ConnectionLifecycle` (`success` / `failure` / `stream:error`)

Public API: `ConnectAsync`, `CloseAsync`, `LogoutAsync`, `RequestPairingCodeAsync`, `Events`, `Connection`.

Message, media, app-state, groups, and offline sync are **not** constructed here. The UWP host (`SocketBridge`) attaches those modules after creating the session — the same layering Baileys uses, with the host finishing `makeWASocket`.

```
SocketBridge
  └─ WhatsAppSession
       ├─ WaEventBuffer
       ├─ ConnectionHandler  → IWaTransport, NoiseHandler, NodeDispatcher, KeepAlive
       ├─ PairingFlow
       └─ ConnectionLifecycle
  ├─ OfflineSyncCoordinator.Attach()
  ├─ MediaModule → MessageModule.Attach()
  ├─ AppStateModule.Attach()
  └─ GroupsModule
```

`ChatsModule` exists (presence, privacy, blocklist, profile picture) but the bridge does not instantiate it yet.

## Unison.Baileys

Shared library. Its only project reference is `Unison.Proto` (generated `WAProto.cs`, `Google.Protobuf` only). Core references neither.

| Folder | Responsibility |
|---|---|
| `Protocol/` | `NoiseHandler`, `NoiseSessionState`, `BinaryNode`, encoder/decoder |
| `Crypto/` | Curve25519, AES-GCM, HMAC, HKDF, XEdDSA |
| `Client/` | `AuthState`, `SignalHandler`, `IAuthPersistence`, `IKeyStore` |

The socket **orchestrates**; Baileys **implements primitives**. Signal ratchet encrypt/decrypt stays in `SignalHandler`. The socket talks to it through `ISignalRepository` (UWP adapter).

## Folder map (`Unison.Socket`)

| Folder | Role |
|---|---|
| `Abstractions/` | Host seams: transport, log, LID storage, app-state store, media downloader, prekeys, message lookup |
| `Session/` | Handler, session, pairing, lifecycle, keep-alive, `SocketConfig` |
| `Events/` | Bufferable bus (`BaileysEventMap`) |
| `UseCases/` | One protocol operation per class |
| `Messages/` | Receive path, decrypt, retry, offline queue, `MessageModule` |
| `Notifications/` | Non-message stanzas: calls, presence, group, mediaretry |
| `Groups/` | Metadata parser/cache used by send |
| `Signal/` | `LidMappingStore`, `ISignalRepository`, prekey parse |
| `USync/` | Composable user × column queries |
| `AppState/` | Syncd patches, LT-hash, mute/archive/pin/read |
| `Media/` | CDN HTTPS + AES-CBC (bytes leave the socket) |
| `Sync/` | History blob download/inflate → `MessagingHistorySet` |
| `WABinary/` | JID predicates (LID vs PN) |

## Use cases (~38)

One IQ or operation, no domain state. Grouped as in the tree.

### Auth

| Class | Purpose |
|---|---|
| `LogoutUseCase` | Unlink companion on the server, then close. Deleting local keys is **not** logout. |
| `SendPassiveIqUseCase` | Active (live stream) vs passive companion |
| `UploadPreKeysUseCase` | Publish one-time prekeys (rc14 volume: **812** initial) |
| `UploadPreKeysIfRequiredUseCase` | Upload only when the server count is below `MinPreKeyCount` (**5**) |

### Messages (send, receipts, retries)

| Class | Purpose |
|---|---|
| `SendMessageUseCase` | App entry: factory → relay → local upsert |
| `RelayMessageUseCase` | Group skmsg / 1:1 per device / retry |
| `CreateParticipantNodesUseCase` | Encrypt one copy per device |
| `GetUSyncDevicesUseCase` | Device list + LID column for fan-out |
| `AssertSessionsUseCase` | Ensure Signal sessions; one `encrypt` IQ for missing |
| `SendReceiptUseCase` | Delivered / read / played |
| `SendMessageAckUseCase` | Stanza `<ack>` / nack |
| `SendRetryRequestUseCase` | Ask for re-encrypt after decrypt failure |
| `RequestPlaceholderResendUseCase` | Last resort: plaintext from the phone |

### Media

| Class | Purpose |
|---|---|
| `RefreshMediaConnUseCase` | CDN hosts + token, cached by TTL |
| `UploadMediaUseCase` | Encrypt + HTTPS PUT |
| `DownloadMediaUseCase` | Plaintext bytes; re-upload if the URL expired |
| `UpdateMediaMessageUseCase` | Ask the phone to restore a file on the CDN |

Outgoing **audio is converted to OGG** before upload (UWP media processor).

### Groups

| Class | Purpose |
|---|---|
| `FetchGroupMetadataUseCase` | Best source of LID/PN pairs |
| `FetchParticipatingGroupsUseCase` | All groups for this login |
| `CreateGroupUseCase` | Create + server description |
| `ModifyGroupParticipantsUseCase` | Add / remove / promote / demote / join requests |
| `UpdateGroupSettingsUseCase` | Subject, description, permissions, ephemeral, leave |
| `GroupInviteUseCase` | Read / revoke / inspect / accept |

### Profile, chats, contacts

| Class | Purpose |
|---|---|
| `FetchProfilePictureUrlUseCase` | Contact or group picture URL; direct-contact requests include a persisted trusted-contact token when required |
| `FetchNewsletterMetadataUseCase` | Channel (`@newsletter`) WMex `newsletterMetadata` — name + picture id/`direct_path` (not `w:profile:picture`) |
| `UpdateProfileUseCase` | Status + own/group photo (JPEG already square). Display name is app-state, not this IQ. |
| `SendPresenceUseCase` | Online, typing, `presenceSubscribe` |
| `PrivacySettingsUseCase` | Privacy + disappearing default |
| `BlocklistUseCase` | Fetch + block/unblock |
| `CleanDirtyBitsUseCase` | Ack stale collections |
| `OnWhatsAppUseCase` | Does this number have WhatsApp, and which JID? |
| `ResolveContactNamesUseCase` | Names via usync contact + lid |
| `FetchLidMappingsUseCase` | LID behind each PN |

### App-state, USync, history, peer

| Class | Purpose |
|---|---|
| `ResyncAppStateUseCase` | Align collections with the phone; bad MAC → snapshot |
| `SendAppPatchUseCase` | Mute / archive / pin / read (applied locally; server does not echo) |
| `FetchAppStateSyncKeyUseCase` | Ask the phone for a missing sync key |
| `ExecuteUSyncQueryUseCase` | Send a composed USync query |
| `FetchMessageHistoryUseCase` | Older messages from the phone |
| `SendPeerDataOperationMessageUseCase` | `category=peer` to the phone (placeholder, history, keys) |

## Events

`IWaEventBus` is the only Socket → host channel. `WaEventBuffer` is the rc14 `event-buffer.ts` port: during initial history sync it opens a buffer, and `OfflineSyncCoordinator` releases it when the backlog drains. Timeout 30s auto-flush; nested flush debounce 100 ms.

**The merge half is not built.** A kind is only held back when a merger is registered for it, and no
`IWaEventMerger` implementation exists — `RegisterMerger` has no callers. So every event is dispatched
individually today, and the buffer's open/release cycle is a no-op around that. The fail-safe is
deliberate (an unmerged kind passes straight through rather than being lost); what is missing is the
mergers themselves, for `MessagingHistorySet`, chats/contacts/messages upserts, receipts, and group
updates. Until they exist, a first sync costs the host one dispatch per event rather than one batch,
which is why `SocketBridge` still coalesces on its own side.

Do not add a `MessagesUpsert` merger without moving the ack: `IncomingMessageHandler` acks the stanza
before it emits the upsert, so the host persists after the server already dropped its copy. Today that
gap is the time of one awaited dispatch; a merger would hold the upsert until the buffer flushes (up to
the 30s timeout during offline replay), and a crash in that window loses the message.

Host side, the gap after the emit is covered without moving the ack: `IncomingMessagePump.Enqueue`
writes each message to the intake journal (`IIncomingIntakeJournal`, `incoming_intake.jsonl` in the
message-store epoch folder, 150 ms batched append) together with the queue enqueue. Once the pump has
been idle for 2 s, it flushes the pending-incoming journal and drops the intake records it handed on.
On boot, `MessageFacade.RecoverPendingIncomingJournalAsync` replays the records an earlier process left
as offline messages, skipping ids already in SQLite or in the pending journal. This does not lift the
merger rule: a buffered upsert has not reached the pump yet. Receipts and chat flags are coalesced
host-side instead
(`KeyedLatestCoalescer` in `MessageFacade` / `ChatFacade`, see [UI work scheduling](Ui-Work-Scheduling.md)).

QR travels on `ConnectionUpdate.Qr` (no separate QR event), matching rc14.

Offline nodes are processed **sequentially** (`OfflineNodeProcessor` + `OfflineSyncCoordinator`: preview → batches of 100 → “done” releases the buffer, with a 20s safety).

## Addressing: LID, not JidAlias

rc14 replaced the old PN/LID alias table with `LidMappingStore`:

- TTL + LRU memory cache (hits refresh lifetime), coalesced lookups, USync fallback
- Storage is opaque (`ILidMappingStorage`); UWP uses SQLite (`LidMapping` table)
- Device part is reattached on read
- Disk stays complete; RAM only holds a tier-capped working set

### Memory warm policy (post–3.7b correction)

Full-table `GetAllAsync` on cold boot was wrong even on PC: Mobile hung tens of seconds
on `unison.db`, and the cache already capped entries so most of the dump was discarded.

| Tier | Boot / init | RAM pairs (LRU) | Seed from disk |
|---|---|---|---|
| Unsupported | on-demand only | 512 | none |
| Low (Mobile 1 GB) | on-demand only | 1024 | none |
| High / desktop | on-demand only | 2048 | none |

No tier warms on boot. High only keeps a **larger LRU**; Mobile stays tighter.
Pairs arrive into RAM as envelopes / history / usync / alias dual-write hit the store.
`JidAliasTable` remains the sync owner for UI canonicalization; SQLite is the durable
miss path (`GetAsync` by primary key).

Numbers live on `SyncWorkloadStrategy` → `ILidMappingPersistPolicy`
(`MemoryCacheMaxEntries`; `WarmMaxPairs` stays 0).

Documented deviation: Unison omits `:0` on JIDs (rc14 writes `user:0@s.whatsapp.net`).

## Retries

`MessageRetryManager` tracks sent messages with an LRU cache and **retry reasons 0–13** (WhatsApp Web codes). `MaxMsgRetryCount` default is 5.

## Pairing

`PairingFlow` handles:

- **QR** — `pair-device` / `pair-success`; payload `https://wa.me/settings/linked_devices#…`
- **Phone-number pairing** — 8-character link code via `RequestPairingCodeAsync`

QR refreshes after `SocketConfig.QrTimeout` (60s). After disconnect, QR state is cleared so the login surface does not stick.

Logout notifies the **server** (`LogoutUseCase`) before wiping local state.

## SocketConfig defaults (rc14 wins over the old client)

| Setting | Value |
|---|---|
| WebSocket | `wss://web.whatsapp.com/ws/chat` |
| Connect timeout | 20s |
| Keep-alive | **30s** (legacy pinged 20s) |
| QR timeout | 60s |
| Initial prekeys | **812** (legacy uploaded 30) |
| Min prekeys | **5** (legacy refilled below 30) |
| Browser string | `{ "Mac OS", "Chrome", "14.4.1" }` |
| `SyncFullHistory` | `true` |

## Documented deviations from rc14

1. Event emit is awaitable; handlers run in registration order.
2. LID `:0` omitted.
3. Prekeys are raw 32-byte keys (no Signal `0x05` prefix).
4. WhatsApp padding lives in `ISignalRepository` (existing `SignalHandler`), not in the socket.
5. Dispatch off the read loop (avoid `QueryAsync` deadlock).
6. Keep-alive death = silence since last frame, not a missing pong (legacy needed an IQ within 12s).
7. `MessageEnvelope` instead of generated `WebMessageInfo` (LID fields missing in the current proto).
8. Group history and call log are **off** in `HistorySyncConfig`.
9. `ChatsModule` is split out of `makeChatsSocket`; app-state is its own module.

## Known gaps in `Unison.Baileys` crypto

These are **not** deviations we chose; they are verifications libsignal and rc14 perform and this port
does not. Recorded so nobody rediscovers them as a surprise, and so nobody "cleans up" the unused
material below thinking it is dead code — it is the input to checks that were never written.

Turning any of these on is the change most able to break everything at once: if our side computes the
value even slightly differently from the server's, every affected message starts being rejected, and no
unit test will show it. Each needs a real account on a device to land safely.

| Gap | Where | What it costs today |
|---|---|---|
| The 8-byte MAC on direct messages is extracted and never checked; `macKey` is derived and ignored | `Client/SignalHandler.cs` — extraction ~`:789`, derivation ~`:1989`, unused at ~`:2152` | The only integrity check left is AES-CBC padding. A corrupt ciphertext whose padding happens to validate is accepted, the ratchet advances past the real key, and that contact's later messages stop opening until the session is rebuilt |
| The 64-byte signature on a group `skmsg` is sliced off and discarded | `Client/SignalHandler.cs:768` | `SenderKeyState.SigningKey` is stored for a check that never runs |
| The signed pre-key signature in a fetched bundle is never verified | `Client/SignalHandler.cs` — `InitializeOutgoingSession` never reads `bundle.SignedPreKeySignature` | This is the check that stops the server handing us a pre-key of its own |
| The server certificate in the Noise handshake is decrypted and dropped | `Protocol/NoiseHandler.cs:292` (`// TODO: Validate certificate chain`) | In Noise XX the responder's static key is authenticated by nothing else. `WA_CERT_SERIAL` is defined and unused |
| Signal session read-modify-write is not atomic on the receive path | `Client/SignalHandler.cs` — read ~`:1402`, write ~`:1487`; compare `EncryptMessage`, which holds `_sessionLock` throughout | One JSON blob holds both the receive chain and the send chain. A decrypt that reads, an encrypt that commits, then the decrypt committing, rolls `SendingChainKey` back — the next message goes out with a repeated counter and the recipient drops it |

`CryptoUtils.Verify` exists and works; outside pairing it has no callers.

## Transport seam

`IWaTransport` is bytes only: connect, send, close, plus `TransferToBrokerAsync` / `ReclaimFromBrokerAsync`. It is **not** the Core `IWhatsAppTransport`. `WaTransportAdapter` wraps the existing UWP `StreamSocketWebSocketTransport` so transports did not have to be rewritten in the same PR.

Broker replay arrives on the same event: `DecodedFrames` plus `PostNoiseState` for frames the broker already decrypted, or `IsBrokerReplay` raw bytes. See [Background broker](Background-Broker).
