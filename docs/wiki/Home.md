# Unison

Unison is a **UWP WhatsApp Multi-Device client**, aimed mainly at **Windows 10 Mobile**. It links as a Baileys-style companion device: the phone stays the primary, Unison is a secondary session.

This wiki describes the **current architecture** of the tree in `Unison.slnx`. Earlier v6.8 / v6.9 notes are folded into [Changelog](Changelog) and [Migration](Migration).

## What works today

Day-to-day chat on a linked session:

- Text, image, document and voice-note send and receive
- Gallery / document / camera attach and in-chat microphone recording
- Contact names and profile pictures (including the rc14 LID flow)
- On-demand image / video / document download and fullscreen viewers
- New chats by phone number, plus self-chat
- Group and user chat-info panes (Members roster, member info + groups in common, author avatars on bubbles)
- Background socket activity task and real message toasts
- Pin chats to Start
- Localized UI (nine shipped languages plus System)
- Settings clock: 12-hour (AM/PM) or 24-hour after device time-zone conversion (UTC in storage)

The **Unison.Socket** stack (Baileys **7.0.0-rc14**) is now the foundation for WhatsApp communication. The former `WhatsAppService` is now `ConnectionHost` (`Unison.WhatsAppClient/Connection`), connection-only: wire owners are DI singletons and UI reaches it through façades ([WhatsAppService extraction](WhatsAppService-Extraction)).

## Wiki map

| Page | Contents |
|---|---|
| [Architecture](Architecture) | Projects, layers, and the client vs policy split |
| [Socket stack](Socket-Stack) | `Unison.Socket`, Baileys, use cases, protocol |
| [Application layer](Application-Layer) | Core, UWP facades, DI, ViewModels |
| [Background broker](Background-Broker) | Out-of-process socket, journal, toasts |
| [Background toast + cache spike](Background-Toast-Cache-Spike) | Spike A/B coalesce + summary; C1 TimeTrigger pending → foreground catch-up (C2 = silent BG login later) |
| [UI and shell](UI-and-Shell) | Navigation, themes, i18n, chat surface |
| [Coding standards](Coding-Standards) | Spec: MVVM, DI, folders, façades — how to write new code |
| [UI work scheduling](Ui-Work-Scheduling) | Waits behind chat open / offline tips (`IUiWorkHolds`) and storm coalescing |
| [Lifecycle baseline](Lifecycle-Baseline) | How to capture startup / chat-open / list numbers, current baseline, ordered next tasks |
| [Adding languages](Adding-Languages) | Tutorial: new `.resw` pack, package registration, `AppLanguage` enum |
| [Migration](Migration) | What moved, what is still legacy (history SQLite, broker, SocketClient) |
| [WhatsAppService extraction](WhatsAppService-Extraction) | Phase 0 done; plan to move the client into façades |
| [Netstandard WhatsApp client](Netstandard-WhatsApp-Client) | Destination: portable Application layer over Socket; UWP host injects ports; Phase E = client-owned I/O envelopes plus the `Unison.Domain` split (client no longer references Core; bubble/chat-row redesign not scheduled) |
| [VoIP](Voip) | Call package (Unison.Voip): meowcaller SOT, audio/UDP ports, reject/terminate; engine scaffold |
| [Changelog](Changelog) | Newest → oldest product and architecture notes |

## Solution layout

```
Unison.slnx
├── src/Unison.Uwp            UWP app, views, DI adapters, SocketBridge
├── src/Unison.Core           ViewModels, factories, presentation (no XAML; over Domain)
├── src/Unison.Domain         Contracts, models, state shared by Core, client and stores
├── src/Unison.WhatsAppClient    Facades + domain helpers (over Domain + Socket)
├── src/Unison.Voip              Call session + media ports (meowcaller map; engine scaffold)
├── src/Unison.Persistence       SQLite stores over IAppDataPaths (migration in progress)
├── src/Unison.Socket         WhatsApp session / protocol (netstandard2.0)
├── src/Unison.Baileys        Noise, Signal, binary XML, crypto
├── src/Unison.Proto          Generated WAProto (Google.Protobuf only)
└── src/Unison.Background     Out-of-process SocketActivity task
```

Build and deploy (ARM Release by default):

```powershell
.\scripts\build_sign.ps1
.\scripts\deploy.ps1 -IP <device>
```

Debug/ARM builds do not run on Windows Phone unless compiled with the .NET Native compiler.

## Publishing these pages to GitHub Wiki

The files in `docs/wiki/` are the source. Copy them into the repository wiki:

```powershell
git clone https://github.com/<org>/<repo>.wiki.git
copy docs\wiki\*.md <repo>.wiki\
cd <repo>.wiki
git add .
git commit -m "Sync architecture wiki from docs/wiki"
git push
```

GitHub Wiki page names match the file names (`Architecture.md` → **Architecture**). Keep `_Sidebar.md` so the left nav stays in sync.
