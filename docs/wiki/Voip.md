# VoIP (calls)

Unison call **media** lives outside Baileys. Signaling stanzas stay on the chat socket (`Unison.Socket`); the engine and I/O ports live in `Unison.Voip`, with UWP injecting UDP + mic/speaker.

## References

| Source | Role |
|---|---|
| [purpshell/meowcaller](https://github.com/purpshell/meowcaller) | **Primary SOT** — clean-room Go VoIP (signaling, stun, relay, SRTP/WARP, MLow). MIT. |
| [WACRG](https://wacrg.org) | Protocol datasheets behind meowcaller |
| [SheIITear/baileys-caller](https://github.com/SheIITear/baileys-caller) | Secondary — WA Web WASM path (not the Unison default) |
| [Auties00/Cobalt](https://github.com/auties00/cobalt) | Secondary — JVM + downloaded natives |
| [HirCoir/Baileys.cpp](https://github.com/HirCoir/Baileys.cpp) | **Discarded** — Baileys + Llama.cpp chatbot; no VoIP |
| WhiskeySockets/Baileys | Listen + `rejectCall` only; full VoIP PRs rejected (hardcoded stanzas ≠ engine) |

**Do not** put call engine code in `Unison.Baileys`.

## Layering

```
UI / CallFacade (WhatsAppClient)
        │
        ▼
 Unison.Voip  — CallSession + engine modules (port of meowcaller)
        │ ports: ICallAudioSource/Sink, ICallUdpTransport, ICallSignalingChannel
        ▼
 Unison.Socket — <call> send/recv (RejectCall / TerminateCall UseCases)
        │
 Unison.Uwp    — UwpCallIoFactory (DatagramSocket + AudioGraph mic/speaker)
```

Analogous to `IWaTransport`: behaviour ports, no WinRT in Voip.

**Relay transport (meowcaller `relay/relay.go`)** is not raw UDP: UDP → DTLS 1.2 client (self-signed cert, server cert not verified) → SCTP → pre-negotiated DataChannel id=0 label `pre-negotiated`. STUN allocate / WA ping (0x0801) / SRTP-RTP all travel as binary DataChannel messages. `ICallUdpTransport` stays the bottom layer; DTLS + SCTP sit above it inside `Unison.Voip` (no WinRT). This is the WebRTC *DataChannel* transport only — no ICE, no DTLS-SRTP, no browser peer connection.

## meowcaller → Unison map

| meowcaller | Unison |
|---|---|
| whatsmeow raw call nodes | `CallHandler` + Call UseCases |
| `Client` / `engine` / `Call` | `CallSession` + `CallEngine` |
| `signaling/` builders | Socket builders + Voip opaque payloads |
| `stun/` | `Engine/Stun` — `StunCodec`, `WaStunAllocate` (WASM / APK allocate, stream descriptors, WA ping 0x0801), `StunParse` (Go KATs) |
| `relay/` | `Engine/Relay` — `RelayPacketClassifier`, `GroupForwarding`, `UdpDatagramTransport` + BC DTLS client, minimal SCTP + DataChannel id=0, `RelayMediaChannel`, `RelayMediaLoop` (allocate+ping). `<relay>` stanza parse is Socket `CallRelayParser` |
| `srtp/` | `Engine/Crypto` — `Hkdf`, `E2eSrtp`, `HbhSrtp`, `Sframe`, `Warp` (Go KATs) |
| `rtp/` | `Engine/Rtp` — `SsrcDerivation`, `RtpPacket` / `RtpHeader` / `RtpStream`, `RtcpPacket` + reception stats (Go KATs) |
| `mlow/` | `Engine/Mlow` — encoder + decoder (byte-exact vs meowcaller; silence RTP on Answer) |
| `Source` / `Sink` | `ICallAudioSource` / `ICallAudioSink` — UWP AudioGraph 16 kHz mono (Communications) |
| UDP sockets | `ICallUdpTransport` — `UwpDatagramCallUdpTransport` + `LoopbackUdpTransport` KAT |

## Status

| Piece | Status |
|---|---|
| Package + ports + Null/UWP factory | Done — `UwpCallIoFactory`: `DatagramSocket` + AudioGraph Source/Sink |
| `RejectCall` / `TerminateCall` UseCases | Done (signaling MVP) |
| `CallSession` + `CallFacade` / `ICallService` | Done — session owns `CallEngine`; `IsMediaReady` after first decoded RTP (meowcaller) |
| Active call (ring / end from live statuses) | Done — `ActiveCallEventPolicy`, `CallFacade.ActiveCall` |
| Call screen | Done — `CallScreenViewModel` (Core), `LegacyCallView` via `ICallScreenPresenter`: **Popup** + VisibleBounds on handset; **secondary `ApplicationView`** (`CreateNewView` / standalone) on desktop/Continuum (16299+). One host binds the VM at a time; `CallScreenUiHop` raises Apply/INPC on that view’s dispatcher. **PiP** button: CompactOverlay on PC when supported; in-app mini Popup/`TryResizeView` on Mobile / fallback |
| Incoming wake (V1) | Done — `VoipCallCoordinator` when window hidden; Unigram-aligned manifest (`windows.voipCall`, `ms-voip-call` + `unison-call`); broker hold while ringing; keep-alive re-apply. V2 broker / V3 media not done |
| Video offers / upgrade | **Wired (device-validate)** — inbound video offers ring; mid-call `<video state>` (meowcaller 0/1/4/5/6/11) via `VideoStateCallUseCase`; call screen upgrade/accept/deny chrome; `H264Codec` + `VideoSender` PT-97 RTP; recv → `ICallVideoSink` / `UwpCallVideoRenderer` (MediaStreamSource); camera encode via `Unison.Uwp.Media` `H264CaptureSink` + `UwpCallVideoCapture` (`StartRecordToCustomSinkAsync`). Outbound send gated while upgrade pending (meowcaller `sendGated`). Full 1:1 video path needs a device check |
| Audio vs video toast | Done — `NotifyCallAlert(..., isVideo)` + `Notification_IncomingVoiceCallBody` / `…VideoCallBody`; health `call-alert` includes `video=` |
| Engine modules (stun/relay/srtp/rtp/mlow) | Pure layers + DTLS/SCTP + allocate/ping + MLow + AudioGraph + **meowcaller SRTCP**: compound SR+SDES every 1.5s (`sendMediaSrtcpReceptionReports`, optional RR/LSR from inbound peer SRTCP) — eager first tick then period. Compact PT 208/209 builders exist (WACRG REL-04) but are **not** on the meowcaller media send path. First authenticated RTP → `IsMediaReady` → chrome Active |
| Media prerequisites in signaling | Done — `CallKeyDecryptor` (1:1 offer `<enc>` → `Message.Call.CallKey`), `CallRelayParser` (`<relay>` key / indexed tokens / IPv4 `te2`, `peer_pid`, media endpoint pick, relaylatency probes), callee `relaylatency` echo (`RelayLatencyCallUseCase` via `ICallSignalingChannel.SendRelayLatencyAsync`). Host maps them to `CallEventNotifyRequest.MediaHints`; `CallFacade.GetMediaHints(callId)` keeps them for the active call only |
| Control actions (`mute_v2` / `relaylatency` / `transport`) | Done — `CallSignalingControl.IsControlTag`; `CallStatusReader` → `Control` (not Ringing). Outbound: first `mute-state=0` after media + peer preaccept; inbound mute before Answer is latched; every mute_v2 applies `IsPeerMuted` |
| Health / call timeline | Done — `call|*` pinned ring (40) + `CALL TIMELINE` in full report; snapshot `Active call` fields via `CallFacade.CaptureRuntimeDiagnostics` |
| Ended-offer notice | Done — `CallStatusReader`: offer with `is_call_ended` / `terminate_reason` is a Terminate, never rings |
| Real audio 1:1 | AudioGraph wired (mute → silence RTP). **E2E SelfLid must be device-qualified** (offer `call-creator` / raw `Me.Lid`) — never `JidHelper.Normalize` bare LID (`:0` keys vs peer `:n`). Call wrappers: accept/preaccept/reject set **`from=Me.Lid`** (`:device@lid`) — Unison `SendNode` does not inject identity (unlike whatsmeow). Never stamp PN `Me.Id` on accept (peer keys media wrong). Offer/mute/terminate omit `from`. `RekeyRecv` on accept uses answering peer (outer `from` / chat), **never** call-creator/self. Peer LID prefers device-qualified relay/signaling (`PreferQualifiedPeer`). Health: Media ready / decoded / unprotect-fail / peer media LID. Mobile viva-voz / earpiece: same `IVoicePlaybackRoutingService` as voice notes — `SetPreferredRoute` from call chrome + `NotifyCallAudioActive` when call AudioGraph starts. **W10M:** `AudioRoutingManager.SetAudioEndpoint` only sticks while a `VoipPhoneCall` is **Active** — sink start calls `IVoipSystemCallHost.NotifyMediaActive` (`NotifyCallAccepted` + `NotifyCallActive`, or `RequestNewOutgoingCall` for in-app Answer) **before** `NotifyCallAudioActive`; wake policy keeps the system call through Dialing/Connecting/Active. Near-ear → earpiece + screen-off; far → restore chrome preferred route (toggle is intent). Communications playback graph required (Media = loudspeaker always). Mute/speaker dock: OneWay `IsChecked` + `MuteCommand` / `SpeakerCommand`. Health `call/audio-graph` + `call/audio-route` + `call/voip-system-*` |

`SocketBridgeRemoteHooks` hands live call statuses to `ICallService`: a fresh **audio or video** offer from someone else (younger than `ActiveCallEventPolicy.RingFreshWindow`, 60 s) opens the screen as ringing and fires **preaccept** (meowcaller eager prep). Mid-call video uses standalone `<call><video state=N/></call>` (upgrade request v2 = 11); the façade exposes `RequestVideoUpgradeAsync` / `AcceptVideoUpgradeAsync` / `RejectVideoUpgradeAsync` / `StopVideoAsync` / `SetVideoEnabledAsync`. Missed / Completed / AnsweredElsewhere for the same call id closes it, and an unanswered ring drops itself after the same window. End call **rejects** while still ringing, or **terminates** after Answer. **Answer** (meowcaller): phase → `Connecting` and the **accept** stanza goes out at once; it no longer waits for the caller’s first **`mute_v2`**, which a caller may never send. Sibling-companion `reject`/`busy` from our own LID account is **Ignore** once Connecting/Active. Stanza `to=` is meowcaller `m.from` (outer `<call from>`, `SignalingToJid`), not only the UI peer JID. **Outbound Dialing:** peer `accept` → `Connect` / `Connecting` (meowcaller onAccept; Active only if media was already ready); bare chrome `Completed` is **Ignore** (accept chrome is also Completed). Media starts when **callKey + relayKey + endpoints** exist (`KickRelayMedia` / offer-ack `<relay>`), except **inbound Ringing** — full-duplex RTP waits for **Answer** (early mic/RTP made the peer treat the call as answered while our UI still showed Atender; preaccept + relaylatency probes stay eager). After outbound media loop starts, send one `mute_v2` `mute-state=0`. AudioGraph capture/playback + MLow + silence when muted or mic unavailable. First inbound RTP that authenticates (decoded, or just unprotected when there is no playback sink) flips `CallEngine.IsMediaReady` and moves `Connecting` → **Active** + `ConnectedAtUtc` in both directions (`ActiveCallMediaPhase`, meowcaller `first_rtp_in`). Speaker defaults to **earpiece** on Mobile (`NotifyCallAudioActive` does not inherit voice-note Speaker); viva-voz only after chrome `SetPreferredRoute(Speaker)`. Call AudioGraph start → `NotifyMediaActive` then reassert `SetAudioEndpoint`. Mute is a dock ToggleButton (`MuteCommand` + OneWay `IsMuted` → `SetMuted` → volatile send-loop flag + `ICallAudioSource.SetMuted` / `OutgoingGain=0` + silence RTP). VM re-reads `ActiveCall` before notifying so deferred UI Apply cannot snap `IsChecked` back to unmuted. Bluetooth from Dialing / Connecting / Active (`CanUseMediaControls`), not while only ringing. Every inbound `mute_v2` updates `IsPeerMuted`, including the one that fires the deferred accept.

## Incoming call while background (Mobile wake)

### Unigram RS2 (guide) vs Unison V1 vs WebRTC sketch

| Piece | Unigram RS2 Mobile | Unison V1 | WebRTC / ControlChannel sketch |
|---|---|---|---|
| Process alive | Location ExtendedExecution | Same setting + re-apply on ring; broker hold while inbound ringing | N/A |
| Foreground UI | `OverlayPage` full-stretch | `LegacyCallView` Popup (handset) / secondary view (desktop) | In-app or system |
| Background bring-to-front | Overlay only (does **not** maximize from Start) | `VoipCallCoordinator.RequestNewIncomingCall` when window hidden | System UI |
| Manifest | `voipCall` + `ms-voip-call` (+ `windows.voipCall` on package) | Same + `unison-call` + `VoipCallResourceTask` | ControlChannel tasks |
| Signaling channel | TDLib updates | Existing WA chat socket | Separate MessageWebSocket |

Do **not** add a second ControlChannel WebSocket for WhatsApp calls. Signaling stays on the WA socket; broker delivery is `SocketActivityTrigger` (see [Background broker](Background-Broker)). Media is meowcaller ports, not browser WebRTC.

### Current path

1. Offer on the WA socket → `CallFacade` rings.
2. Window visible → handset Popup (Unigram-style) or desktop/Continuum secondary `ApplicationView`.
3. Window hidden → `VoipIncomingCallWakeBridge` → system call UI (`ms-voip-call:` context).
4. Answer → `AnswerActiveCallAsync` (local Connecting) + **`Launcher.LaunchUriAsync(unison-call:answer?callId=…)`** (own PFN) + `Window.Activate` + call screen; Reject/End → `NotifyCallEnded` + `EndActiveCallAsync`.
5. While inbound ringing, `BrokerHandoffHold.ActiveIncomingCall` keeps the socket in-process so statuses still reach `CallFacade`.
6. Call ringtone setting (`CallRingtone`: WhatsApp packaged asset vs Windows default) — in-app `UiSoundService` uses `Media` category (W10M silences `SoundEffects`) and plays `call_ringtone.m4a` or packaged `windows_call_ringtone.wav` (`ms-winsoundevent` is toast-only on Mobile); wake passes the WhatsApp asset Uri or `ringtone: null` to `VoipCallCoordinator`. Call chrome / system UI show a resolved phone under the name — never raw `xxx@lid`.

### Target flow

```
WA socket (process alive)
        │ call offer
        ▼
 VoipIncomingCallWakeBridge
   ├─ visible → CallScreenPresenter (Popup handset / CreateNewView desktop)
   └─ hidden  → VoipCallCoordinator.RequestNewIncomingCall (ms-voip-call:…)
        │ user answers
        ▼
 Protocol activation (ms-voip-call / unison-call) + Window.Activate + CallScreenPresenter
```

### Phases

| Phase | Work | Accept |
|---|---|---|
| V1 | **Done** — coordinator + Unigram-aligned manifest (`windows.voipCall`, `ms-voip-call`); ring when window hidden; Answer/Reject; keep-alive re-apply; broker hold while ringing | Background (process alive) shows system call UI; Answer brings Unison forward |
| V2 | Broker path: call offer out-of-proc → same coordinator (no Core/Socket from Background) | Suspended + socket in broker still rings system UI |
| V3 | Media → `NotifyCallActive` (**partially done** — `NotifyMediaActive` on sink start + keep system call through live media; GSM hold / WNS still open) | Bidirectional audio + hold; Mobile earpiece/viva-voz sticks |

Do **not** treat `Window.Current.Activate()` alone as the Mobile fix — it does not replace `VoipCallCoordinator` for bringing the app forward from Start/lock screen.

## Opus review checklist

- [ ] Voip has no WinRT / no Baileys VoIP growth
- [x] Reject stanza: Baileys companion shape (`from=me`, `count="0"`) + meowcaller `id` on `<call>`
- [x] Terminate (hangup after accept): meowcaller shape — wrapper `to`+`id` only (no `from`), no reason on plain hang-up
- [x] End signals **before** clearing ActiveCall; failures land in Runtime Health as `call|facade` / `call|signaling` (`[Call] …`) — chat `send=*` counters ignore `<call>` nodes
- [x] Preaccept on ring; Answer sends **accept at once** (a caller may never send `mute_v2`); terminate uses `SignalingToJid` = outer `from`
- [x] Relay media loop that stops on its own (not a local hang-up) ends the call: terminate on the wire, then clear ActiveCall (`CallEngine.MediaLost`)
- [x] Suspend and logout end the active call through `ICallService` before the socket is handed off or wiped
- [x] Outbound: offer-ack `<relay>` → media when callKey+relay ready; first `mute_v2` mute-state=0 after media start; dialing ignores bare Completed; health pins `call|*` + active-call snapshot
- [x] Ports are Source/Sink/UDP — not a fake browser WebRTC peer connection API
- [x] `IsMediaReady` only after first successfully decoded inbound RTP (not on bare relay packet / not hardcoded false)
- [x] DI registers `ICallIoFactory` → `UwpCallIoFactory`; no new `Foo.Instance`
- [x] Incoming wake uses `VoipCallCoordinator` (UWP); Background never references Core/Socket
- [x] Min platform floor Creators **16299** (+ PolySharp where needed); no WebRTC dependency
