<img width="1023" height="733" alt="image" src="https://github.com/user-attachments/assets/5fca56ce-b9f7-4bae-b39c-a0f03bf6576a" />


# Unison
UWP WhatsApp Multi-Device client, aimed mainly at Windows 10 Mobile. Built as a Baileys-style secondary device.


## Status

Works for day-to-day chat on a linked session:

- text/image/voice-note send & receive
- attach from gallery and in-chat microphone recording
- contact names & profile pictures
- on-demand image download + fullscreen viewer
- new chats by phone number; self-chat
- background socket
- real toast notifications for message envelopes
- UI localization

The client is still under development. Note: None of the early users who tested the app were banned. If you've been blocked, please let us know. 

## Layout

| Project | Role |
|---|---|
| `src/Unison.Uwp` | UWP app, views, DI adapters, SocketBridge |
| `src/Unison.Core` | Contracts, models, ViewModels |
| `src/Unison.Socket` | WhatsApp session / protocol (Baileys 7.0.0-rc14) |
| `src/Unison.Baileys` | Noise, Signal, binary XML, crypto |
| `src/Unison.Proto` | Generated WAProto (Google.Protobuf only) |
| `src/Unison.Background` | Out-of-process socket activity task |
| `src/Unison.Uwp.Media` | Native WRC — H.264 capture sink for video calls (`IMFMediaSink`) |

Solution: `Unison.slnx`. Docs: [`docs/wiki/`](docs/wiki/Home.md) (architecture) · [`Coding-Standards`](docs/wiki/Coding-Standards.md) (how to write code). Agents: [`AGENTS.md`](AGENTS.md).


<img width="2314" height="1136" alt="image" src="https://github.com/user-attachments/assets/6869747d-5ef8-47fb-9c04-bb2d3f81f2ca" />


## Build & deploy

```powershell
.\scripts\build_sign.ps1          # ARM Release by default
.\scripts\deploy.ps1 -IP <device>
```

### Video calls (`Unison.Uwp.Media`)

The UWP app references a native Windows Runtime Component. Build it for the **same** platform as the app (VS F5 on PC → `x64`; phone → `ARM`). If the winmd is missing you get *Cannot resolve Assembly or Windows Metadata file … Unison.Uwp.Media.winmd*.

```powershell
# From repo root (Developer PowerShell / VS MSBuild on PATH)
$msbuild = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"

# PC debug (x64)
& $msbuild src\Unison.Uwp.Media\Unison.Uwp.Media.vcxproj /m /p:Configuration=Debug /p:Platform=x64

# Phone / W10M (ARM)
& $msbuild src\Unison.Uwp.Media\Unison.Uwp.Media.vcxproj /m /p:Configuration=Debug /p:Platform=ARM
```

A full rebuild of `Unison.Uwp` for that platform should also build Media via the project reference. Output: `src/Unison.Uwp.Media/bin/<Platform>/Debug/Unison.Uwp.Media.winmd`.

> [!WARNING]
> Debug/ARM builds do not work on Windows Phone unless compiled with the .NET Native compiler. This project uses newer .NET Standard APIs that require runtime support unavailable in non-.NET Native builds.

## License

Source-available under the [PolyForm Noncommercial License 1.0.0](LICENSE).

You may use, modify, and share Unison for **non-commercial** purposes (personal, hobby, research, and the non-commercial organizations listed in the license). Selling Unison, or using it to provide a commercial product or service, is not allowed.

This is not an OSI-approved open-source license. The full terms are in [`LICENSE`](LICENSE).
