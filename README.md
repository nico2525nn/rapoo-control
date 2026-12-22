# Rapoo Control

Battery, DPI, polling rate, sensor, button, and profile control for Rapoo
gaming mice on Windows and Linux. One C# (Uno Platform) app; no vendor software.

<img src="docs/images/uno-linux-overview.png" width="560" alt="Overview">

## Supported mice

The model list, PIDs, and per-model limits come from the official A HUB and
RapooGameDev software. The Overview shows how far each mouse is trusted.

| Level | Mice |
|:--|:--|
| Verified | VT9 Pro 4K |
| Same protocol | VT9 Pro 4K Rev B, VT0 Pro 4K, VT0 Mini 4K, VT2 Pro 4K, V20/V30/V200 Pro 4K, VT9 Pro / VT9 Air / VT1 Pro / VT3 Pro HSDM, VT1 Pro MAX / VT1 Air MAX / VT3 Pro MAX HSDM (Rev A and B) |
| Experimental | VT9 Pro, VT9 Pro Mini, VT9 Air Lite, V300 Pro (incl. 4K dongles); VT0–VT9, MAX, Air, V2, PRO V2, MAX V2, MASTER series (onboard profile 1, wheels not remappable) |
| Recognised only | Telink / NearLink / WCH office mice (MT760, M360, C10, B10, M180, VT2 TL, VT7 Ultra NL, VT7SE, …) |

Every write is read back. An experimental mouse whose settings do not decode
as expected is treated as unsupported and never written.

## Download

[Releases](https://github.com/nico2525nn/rapoo-control/releases) — extract and run `RapooControl(.exe)`.

| Bundle | Requires |
|:--|:--|
| Windows portable | nothing |
| Windows slim | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), [Windows App Runtime 2.5.1+](https://aka.ms/windowsappsdk/2.5/2.5.1/windowsappruntimeinstall-x64.exe) |
| Linux portable | X11, OpenGL |
| Linux slim | [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (set `DOTNET_ROOT` if it is not in `/usr/share/dotnet`) |

## Notes

- The notification area shows the battery percentage (Windows). Close-to-tray,
  start-hidden, and sign-in start are in Settings.
- 0-TX mode sends nothing to the mouse; turn it off to change settings.
- Quit the official Rapoo software first; two programs cannot share the mouse.
- Factory reset is offered only for verified mice.
- Failures the app recovers from are written to `app.log` in
  `%LocalAppData%\rapoo-vt9pro-4k` (Linux: `~/.local/share/rapoo-vt9pro-4k`).
- Firmware updates launch the official updater you select; this app never flashes firmware.
- Linux needs access to `/dev/hidraw`; Settings shows a one-line udev rule
  limited to the supported mice' PIDs.
- Language: Settings. `RAPOO_LANG=ja` seeds the first launch; the saved
  choice wins afterwards.

## Build

```bash
dotnet test uno/RapooControl.Tests
dotnet build uno/RapooControl/RapooControl.csproj -f net10.0-desktop
./uno/package-linux.sh                                              # Linux bundles
powershell -ExecutionPolicy RemoteSigned -File uno/package-windows.ps1   # Windows bundles (on Windows)
```

`RemoteSigned` is enough for a locally cloned script; if Windows blocks it
because the sources came from a downloaded ZIP, unblock the file
(`Unblock-File uno/package-windows.ps1`) instead of bypassing the policy.

[Architecture](docs/ARCHITECTURE.md) · [Protocol](docs/PROTOCOL.md) · MIT
