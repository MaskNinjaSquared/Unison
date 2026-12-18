# Background broker

When Unison is suspended or the screen is off, WhatsApp traffic still has to arrive. Windows offers `SocketActivityTrigger`: the app **transfers ownership** of a connected `StreamSocket` to an out-of-process task. That task is `Unison.Background`.

The **session/protocol stack** now lives in `Unison.Socket`. The **raw TCP socket** does not. Framing, Noise checkpoint, journal, and toasts remain in the broker + UWP transport. The session lends that socket through `ConnectionHandler` (warm transfer and reclaim); cold restore after process termination is the remaining step.

## Project constraints

- Output: `winmdobj` (UWP component)
- References **only** `Unison.Baileys` — no Core, no Socket
- Entry: `Unison.Background.WhatsAppSocketActivityTask` (declared in the UWP `Package.appxmanifest`)
- Triggered for `SocketActivity`, `KeepAliveTimerExpired` (WebSocket ping), `SocketClosed`
- Spike C1: second entry `WhatsAppPeriodicCatchUpTask` (`TimeTrigger` ≥15 min) — sets `PeriodicCatchUpPending` only; no WA login in the winmd (foreground drains the flag)

## What the task does

```
StreamSocket (already connected)
    → RawWebSocketConnection     RFC 6455 framing
    → BackgroundNoiseDecoder     receive-only AES-GCM (session already established)
    → BrokerFrameJournal         ordered at-least-once (UBJ2 / UBD3)
    → BrokerNoiseSessionStore    atomic Noise checkpoint JSON
    → preview + toast            real contact name when possible
```

It does **not** run a handshake, does **not** send application IQs, and does **not** persist Signal ratchet advances. Preview decrypts on a **clone** of the Signal snapshot so the foreground remains the source of truth.

### Reliability pieces

| Piece | File | Role |
|---|---|---|
| Task host | `WhatsAppSocketActivityTask.cs` | Decode → journal → toast |
| Framing | `Broker/RawWebSocketConnection.cs` | Shared with UWP `StreamSocketWebSocketTransport` |
| Noise receive | `Broker/BackgroundNoiseDecoder.cs` | Established session only |
| Checkpoint | `Broker/BrokerNoiseSessionStore.cs` | `socket-broker-noise-state.json` |
| Journal | `Broker/BrokerFrameJournal.cs` | `broker-frame-*.bin`, magic `UBJ2` |
| Envelope | `Broker/BrokerDecodedFrameEnvelope.cs` | UBD3: frames + post-state Noise |
| Ownership | `Broker/BrokerOwnershipStore.cs` | Foreground / background / closed |
| Lock | `Broker/BrokerInterprocessLock.cs` | Cross-process lease |
| Preview | `Preview/BackgroundMessagePreviewEngine.cs` | Isolated Signal replay |
| Names | `Preview/BackgroundDisplayNameStore.cs` | Toast title |
| Toasts | `Notifications/BackgroundToastPresenter.cs` | One toast per real message |

## Toasts

- **Real contact toasts** when minimized or screen-off (not a generic “new activity” tile)
- **Non-message frames are filtered** — receipts, presence, and keep-alives do not toast
- **Reactions do not toast** — same as foreground (`ReactionMessage` / `EncReactionMessage`); stage-1 “New message” placeholders are cleared when decrypt shows a reaction-only sequence
- **Single disconnect toast** — not one per retry
- Foreground uses the same presenter shape: circular avatar (`hint-crop="circle"`), group title = group name / body = `Author: message`, direct = contact + body
- Missing local avatar → `Assets/Toast/avatar_contact.png` or `avatar_group.png`

**Planned (spike):** coalesce multiple messages from the same chat into one toast, and keep a cheap summary sidecar while the journal remains source of truth — see [Background toast + cache spike](Background-Toast-Cache-Spike). Toast UX must never gate journal writes.

## Coordinator (UWP)

`SocketBrokerCoordinator` implements `ISocketBrokerService`:

- Registers `BackgroundTaskBuilder` + `SocketActivityTrigger` (`IsNetworkRequested = true`)
- Also registers `WhatsAppPeriodicCatchUpTask` with `TimeTrigger(15)` (Spike C1 pending-flag wakeup)
- Schema marker `v673c1-r1` + package version; re-registers if the schema changed or either task is missing
- Removes the old in-process activity task / socket id from v6.7.2
- `DisposeBrokerSocketAsync` cancels I/O and clears ownership

On suspend, `App` asks the socket to transfer; on resume it reclaims. Any failure answers `false`, which the caller treats as “keep the socket in-process” (or, on resume, “connect fresh”).

Exception: with `LocationKeepAliveEnabled` on, `App` never asks for the transfer (entered-background or suspending), as in 1.8. The broker sends no `w:p` keep-alive, so the server drops a brokered session and the user sees “Unison desconectado”; ExtendedExecution keeps the process and its keep-alive running instead. If the app is suspended anyway, the socket is shut down and reconnects on resume.

The same hold applies while the first sync after login is still arriving (`IHistoryService.IsInitialSyncSafeMode`, from the first SQLite history chunk until the quiet finalize). Handing the socket to the broker mid-sync risks the same keep-alive drop with half the history persisted. The rule is `BrokerHandoffHold` (Core); the journal records `reason=initial-sync` on `entered-background-result` and `suspending-transfer-skipped`. Without background mode, a suspend during the first sync therefore shuts the socket down and the sync resumes after reconnect.

## Handoff on the new stack

| API | Behavior |
|---|---|
| `SocketBridge.TransferSocketToBrokerAsync` | `ConnectionHandler.TransferToBrokerAsync`: stops the keep-alive, holds the send gate, lets the transport quiesce, then saves the Signal preview snapshot (best effort) and the Noise checkpoint before `TransferOwnership`. `true` only when ownership moved |
| `SocketBridge.ReclaimSocketFromBrokerAsync` | `ConnectionHandler.ReclaimFromBrokerAsync`: the transport re-attaches and drains the journal through the receive path, then the keep-alive restarts and the checkpoint is cleared |
| `SocketBridge.IsSocketOwnedByBroker` | The transport's ownership flag |

Why the keep-alive stops: the transport keeps reporting itself connected while the broker holds the socket, so a running keep-alive would see silence, end the session and close the broker's socket.

Replay: `WaTransportAdapter` unpacks UBD3 batches into `DecodedFrames` + `PostNoiseState`; `ConnectionHandler` dispatches the frames and imports the post-state after the whole batch. Raw UBJ2 frames go through the normal Noise decode. A replay that fails throws, so the journal keeps it.

**Cold restore is opt-in.** With `BrokerColdRestoreEnabled` off (the default), the next `StreamSocketWebSocketTransport.ConnectAsync` after a process death disposes the broker's socket and clears the journal and checkpoints. The broker never acknowledges what it reads, so the server redelivers those messages to the new connection. With it on, the first connect of the process tries the restore below first.

## Cold restore

Status: built behind `BrokerColdRestoreEnabled` (Settings → "Resume background connection on launch", Unison shell), off by default. The gate reads LocalFolder and `AllSockets` before TLS, which hung W10M cold starts in 1.9.0–1.9.3; turn it on by default only after a device run with the journal below.

| Step | Code |
|---|---|
| Gate | `BrokerColdRestore` (UWP, first connect of the process only): `StreamSocketWebSocketTransport.FindColdRestoreCandidateAsync` under a 3 s budget — broker owner, socket still in `AllSockets`, matching Noise snapshot at most 2 min old. Journal `cold-restore-gate` / `cold-restore-gate-timeout` |
| Attach | `IWaTransport.AttachBrokerSocketAsync` → `AttachExistingBrokerSocketAsync` (lease, journal replay through the receive path) |
| Liveness | `ConnectionHandler.ResumeFromBrokerAsync`: imports the snapshot, attaches, sends one `w:p` ping (5 s). No connection update and no close reach the host until the pong; a failed attempt closes the socket quietly |
| Login | `SocketBridge.TryResumeFromBrokerAsync` raises `connecting` → `connected` (after the pong) → `ConnectionLifecycle.CompleteResumedLoginAsync` emits `Open` and runs `Opened` (pre-keys, passive IQ, app state). No offline buffering: an open session gets no new `ib offline`, the host's synced watchdog releases instead |
| Fallback | Any `false` → `Disconnect`, then the normal `ConnectWithTransportsAsync`. Journal `cold-restore-result` |

Tests: `BrokerColdResumeTests` (pong required, quiet give-up, no ping without a socket, invalid state refused, `Open` only after a live resume).

The rest of this section is the original design and measurement note.

### What it would buy

Nothing is lost today: the broker never acks, so a fresh connection gets every message again. Cold restore only saves the Noise handshake and the login round-trips (a few seconds on Mobile) when the app is relaunched after Windows killed it with the socket in the broker. It is a latency feature, not a reliability one.

### Why the legacy restore cannot be copied

`SocketClient.TryRestoreBrokerSessionAsync` imported the Noise state, re-attached the socket, set handshake-complete, started the keep-alive and raised `connected` + `OnSessionInitialized` with **no proof the server still had the session**. The broker sends no `w:p` keep-alive, so after a few minutes the server has usually dropped it; the legacy path then reported a live session over a dead socket until the health monitor noticed. That is the "fake handoff" the project rules forbid. It also skipped everything that normally follows `<success>` (passive IQ, presence, pre-key count check, app-state resync, offline-replay release), so even a live socket came back half-initialised.

### Shape if it is ever built

1. **Gate (UWP, before any connect):** ownership store says `broker`, the socket id is still in `SocketActivityInformation.AllSockets`, the Noise snapshot matches that id (`NoiseSessionStore.LoadSnapshotAsync` already picks the newest of checkpoint vs. UBD3 post-state), auth is registered, and the snapshot is younger than a short bound. Anything else: today's fresh connect, unchanged.
2. **Attach without claiming:** `StreamSocketWebSocketTransport.AttachExistingBrokerSocketAsync` takes the socket back; journal replay runs through the normal receive path. The connection status stays `connecting`.
3. **Prove liveness:** a new `ConnectionHandler.ResumeFromBrokerAsync(NoiseSessionState)` imports the state (the import itself already exists for broker batches) and sends one `w:p` ping IQ with a short timeout. Only a matching response counts. Timeout, close or decrypt failure: dispose the socket, clear the artifacts, fresh connect. No `connected` / `SessionInitialized` before the pong.
4. **Finish login on the resumed socket:** run the post-`<success>` sequence the handshake path runs (passive IQ, presence, pre-key check, app-state resync) through the same use cases, and arm the offline-replay watchdog as for a normal open (the server will not send a new `ib offline` for an already-open session).
5. **Ownership:** `SocketBridge` reports the restore only through `ConnectionHandler`; `IsSocketOwnedByBroker` flips to foreground only after step 3 succeeds.

### Before writing any of it

Measure how often it would fire. If most cold launches find the broker socket gone or stale, cold restore never pays back its risk and stays a non-goal.

The measurement is wired: on the first connect of each process, `StreamSocketWebSocketTransport` journals `socket-broker/cold-restore-probe` (`ownerIsBroker`, `socketStillRegistered`, `snapshotAgeSec`, `candidate`, where a candidate is a registered broker socket whose Noise snapshot is at most 2 minutes old). It runs after the WebSocket is up and before the session artifacts are cleared, under a 3 s budget (`cold-restore-probe-timeout`), and changes nothing.

### Risks

- Pong after a server-side drop is impossible, but a half-open TCP socket can swallow the ping until the timeout; the timeout is the cost on every failed attempt.
- Noise read counter drift if the journal and checkpoint disagree: decrypt fails on the first frame; must fall back, never retry with a guessed counter.
- Signal state is safe: the broker only decrypts on a cloned snapshot, and the foreground key store stays authoritative.

## Auth the task can see

The reconnect toast reads the same `LocalSettings` container as `AuthStore` (`WhatsAppAuth` / `auth_state`) to know whether a registered session exists. Signal preview uses `socket-broker-signal-preview-v673b.json`, which is **not** authoritative.
