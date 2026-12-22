# Architecture

## One process

`uno/RapooControl` is the only app. It hosts the WinUI layout on Windows
(`net10.0-windows10.0.26100`, WinAppSDK) and Linux (`net10.0-desktop`, Skia).

```
Views / ViewModels  ──►  DeviceService  ──►  MouseClient  ──►  IHidProvider
                         (one thread)        (protocol)        WindowsHid | LinuxHid | VirtualMouse
```

- `Device/Model.cs`, `Catalog.g.cs` — which mice exist, their limits, and how
  far each one is trusted. `Settings.cs` holds the decoded settings types and
  `DeviceError.cs` the failure type.
- `Device/Protocol.cs` — pure frame builders and decoders. Settings are one
  image of 0x0880..0x08DF; button actions are their four raw bytes, so a
  macro the official tool wrote survives unless the user changes that slot.
- `Device/MouseClient.cs` — paced SET_REPORT/GET_REPORT exchanges. Reads are
  retried; a write is never resent once it left the host (a lost reply is
  `ResultUnknown`). Only blocks that change are written, new Left Click
  targets first; a failure after the first block is `Partial`.
- `Device/DeviceService.cs` — owns the mouse on a single thread: polling,
  notifications, reconnects, demo switching, writes, and presets all run
  there, so nothing interleaves. A write names the `Snapshot.Generation` it
  was prepared against and is refused after a reconnect; afterwards only the
  touched region is re-read and compared with the request.
- Notifications are read by one more thread inside `MouseClient`. It only posts
  to the device thread, and it is stopped before its handle is closed.
- Timers use the monotonic clock; a wall-clock correction does not affect them.
- `Connection` is a closed union: `Searching(error)`, `Updating`,
  `Unsupported(model)`, or `Connected(...)`. Errors are one `DeviceError` enum.
- 0-TX (`PollingMode.Passive`) opens only the notification collection; the
  command handle does not exist, so nothing can be sent. Demo mode suspends it
  and restores it when the demo ends.
- UI text is keyed, never literal: XAML uses `Localize.*Key` attached
  properties and code uses `StringKey` values rendered from the English and
  Japanese catalogs in `Localization/`. Device failures carry a `DeviceError`
  (plus a language-neutral detail), feedback keeps its key for re-rendering,
  and unknown exceptions become a generic catalog message. The tests assert
  both catalogs cover every key with matching placeholders and scan the
  source for unkeyed user-visible text.
- Nothing is swallowed silently. A failure the app survives goes to
  `Services/AppLog.cs`; one the user caused or can fix is also shown.

## Persistent state

- `%AppData%\rapoo-vt9pro-4k` / `~/.config/rapoo-vt9pro-4k`: `presets.json`
  (format unchanged since v1.0) and `bridge-prefs.json` (only "low_freq" is
  remembered; the app never restarts into 0-TX).
- `%LocalAppData%\rapoo-vt9pro-4k` / `~/.local/share/rapoo-vt9pro-4k`: window
  and tray preferences, single-instance lock, and the saved UI language
  (`winui-prefs.json`; it wins over `RAPOO_LANG`, which only seeds a fresh
  profile), and `app.log` (256 KB, one older file; a repeated message is
  written once per ten minutes).
- Settings files are replaced atomically (`Services/AtomicFile.cs`). A
  `presets.json` that does not parse is reported and never overwritten.
- `RAPOO_DATA_DIR` redirects both for tests and release gates.

## Release checks

- `dotnet test uno/RapooControl.Tests`
- `dotnet build` for both heads (analyzers as errors).
- `uno/smoke-linux.sh` and `uno/smoke-windows.ps1` (desktop session).
