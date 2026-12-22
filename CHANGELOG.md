# Changelog

## v2.0.2 — 2026-12-22

### Fixed

- A button slot holding `00 00 00 00` no longer crashes the Buttons page.
- Leaving demo mode restores 0-TX if it was on before. It used to come back in
  normal mode and start sending to the mouse. Ending the demo without a mouse
  attached is no longer reported as an error.
- Factory reset in Settings is limited to Verified mice, as the v2.0.0 notes
  already said.
- A mode change that cannot be saved is reported, but no longer leaves the
  mouse locked.
- A tray or window setting that could not be saved goes back to its old value.
- Tray menu failures are shown as a notification; toggling sign-in start used
  to fail silently.
- Declining the updater's elevation prompt is not an error, and the mouse is
  taken back at once.
- A damaged `presets.json` is named in the message and never overwritten.
  Out-of-range button bytes and unknown debounce encodings are refused instead
  of being converted to something else.
- A wall-clock correction can no longer stall the battery polling.
- Sensor writes keep the undecoded bits of the correction flags.
- The notification reader stops before its handle closes, and an unexpected
  error in it no longer ends the app.

### Changed

- Failures the app recovers from are written to `app.log` (256 KB, one older
  file). A repeated message is written once per ten minutes.
- Settings shows one button for the official software; the two before did the
  same thing.
- `Protocol.cs` is split into the codec, the settings types, and the error type.

## v2.0.1 — 2026-12-19

### Fixed

- Localization is now keyed instead of matching Japanese text. Every UI
  string, dialog, tray item, dynamic format, and error message goes through
  the English/Japanese catalogs, so editing a string can no longer make the
  English UI silently fall back to Japanese. Missing keys and placeholder
  mismatches fail tests instead of shipping.
- The language choice is saved atomically and only applied after the save
  succeeds; a failed save no longer switches the UI until the next restart.
- Unknown device errors are shown as a generic localized message instead of
  leaking untranslated exception text.
- Onboard macro numbers and custom raw button bytes are preserved in both
  languages.
- The README screenshot shows the English UI, and the server documentation
  is in English.

## v2.0.0 — 2026-12-16

The repository is now `nico2525nn/rapoo-control` (the old URL redirects).
Settings and profiles stay where they were.

### Added

- Other Rapoo mice. The model list, PIDs, and per-model limits (DPI range and
  step, polling rates, buttons) come from the official A HUB 1.0.19 and
  RapooGameDev software: 118 models in three protocol families.
  - **Verified**: VT9 Pro 4K.
  - **Same protocol** (Realtek 4K/HSDM): VT9 Pro 4K Rev B, VT0/VT2 Pro 4K,
    VT0 Mini 4K, V20/V30/V200 Pro 4K, HSDM and MAX HSDM models.
  - **Experimental** (Nordic52/54): VT9 Pro, VT9 Pro Mini, VT9 Air Lite,
    V300 Pro, and the VT MAX / Air / V2 / MASTER series (onboard profile 1;
    the wheel is not remappable).
  - Telink, NearLink, and WCH office mice are recognised and shown as
    unsupported.
- The Overview shows the connection and how far the mouse is trusted.
- DPI: separate X/Y DPI. X and Y are linked by default; the toggle turns on by
  itself when the mouse already has different values.
- The Linux udev rule in Settings covers every supported PID.

### Safety

- Before the first write to a mouse that is not Verified, its settings and
  button table must decode to plausible values; otherwise the mouse is shown
  as unsupported and nothing is written.
- An endpoint that keeps failing to answer is dropped after three tries
  instead of being probed every five seconds.
- Factory reset is offered only for Verified mice.
- A profile carries debounce only to a mouse with the same debounce encoding;
  buttons it does not list keep their current action.

### Changed

- Windows 11 Settings layout: one card per setting with a description,
  section headers, and a fixed page title with Reload and Apply.
- Narrower navigation pane with the standard selection indicator; the DPI
  icon now exists in Segoe Fluent Icons (it rendered as a box on Windows).
- The window cannot be made smaller than 760 × 560 (scaled with the display).

## v1.7.0 — 2026-12-07

### Changed

- One process. The Go sidecar is gone: HID and the vendor protocol now live in
  `uno/RapooControl/Device` (C#). No JSON-over-stdio bridge, session or
  restart bookkeeping, or sidecar packaging checks remain.
- Removed the legacy WinUI, Wails, Go tray, and `vt9ctl` sources (their
  releases stay available under their tags) and the one-time migrations from
  them.
- Faster device I/O with the same dongle pacing: a settings read takes 7
  round trips instead of 11 (750 → 476 ms), a settings write 7 instead of
  14–15 (≈950 → 476 ms), and applying a profile 13 instead of 21
  (1.4 → 0.9 s). Settings are read as one image, the firmware version once
  per connection, and a write re-reads only what it touched.
- Errors are one `DeviceError` union and are translated in the UI; the
  connection is `Searching | Updating | Connected`.
- The official updater is launched directly; while it or FirmwareExe runs, no
  HID handle is open.
- Analyzers run as errors (`latest-recommended`, cyclomatic complexity ≤ 15,
  exhaustive switch expressions).
- Code size: about 33k lines → 7k lines.

## v1.6.1 — 2026-11-25

### Fixed

- Windows: the app crashed during startup while creating
  `XamlControlsResources` (`0x802B000A`). `Microsoft.WindowsAppSDK` is now a
  direct package reference so the WinUI resource PRI is merged (27 KB -> 2.2
  MB). The Windows smoke verifies the PRI, the rendered demo firmware,
  single instance, the sidecar child, and clean shutdown.
- Hardware writes require a positive device generation; zero is rejected
  instead of acting as a wildcard. The connection lease is held across the
  write and the readback, and the demo-mode transition is serialized with
  reconnects.
- Windows HID: the command lease uses named-mutex handle lifetime.
  `CreateMutex`'s `ERROR_ALREADY_EXISTS` was previously discarded, so two
  processes could both believe they owned the device. Sharing violations map
  to `ErrDeviceBusy`.
- Async battery/wake telemetry from a replaced client is dropped, and a
  `LastError`-only change now publishes a state update.
- The tray setup is guarded end to end. A failed icon update no longer
  advances the cached spec or crashes the dispatcher, hiding failure lets the
  close proceed, and the tray does not force efficiency mode.
- Autostart ignores a stale Run value whose executable no longer exists and
  only removes legacy entries after the Uno command is usable.
- Tray and DPI Reload ask the device through a new `refresh` RPC that performs
  a strict read: no cached settings are returned in active modes, and
  busy/asleep/deadline errors surface to the UI, and a partial read without
  DPI/sensor data is rejected. 0-TX stays cache-only, and a disconnected
  refresh never starts discovery after its deadline.
- The endpoint stays sticky while the client is healthy; a periodic priority
  scan no longer tears down a working receiver when the preferred wired path
  cannot be opened. A presence check compares the exact opened path, ignores
  stale results after a client switch, and notices an unplugged endpoint
  without waiting for the 60 s battery poll.
- The Windows gate runs in a smoke mode that skips legacy autostart/preference
  migrations, forces in-memory defaults, suppresses tray promotion, disables
  the autostart menu action, and points both the app and the sidecar at a
  disposable data root that is removed afterwards.
- Windows permission errors show a Windows message instead of the Linux udev
  hint.
- Packaging: Windows validates the project version and writes an LF checksum
  fragment; Linux refuses a dirty tree or a sidecar not built from `HEAD`; the
  Linux smoke requires the GUI's own sidecar child and its cleanup.

### Downloads

| Bundle | 7z / tar.xz | zip / tar.gz |
|:--|--:|--:|
| Windows slim | 8.4 MiB | 13.6 MiB |
| Windows portable | 47.4 MiB | 75.9 MiB |
| Linux slim | 15.3 MiB | 21.7 MiB |
| Linux portable | 20.9 MiB | 30.2 MiB |

## v1.6.0 — 2026-11-24

### Changed

- Replaced the Uno template logo with the application icon: a geometric R
  monogram on a rounded dark tile, drawn as vectors in `Assets/Icons/` (plate
  in `icon.svg`, glyph in `icon_foreground.svg`).
- Windows executables embed a multi-size ICO (16–256 px) generated by
  `uno/make-icon.sh` instead of the 64 px template icon.

### Fixed

- The application ICO keeps per-pixel alpha: transparent rounded corners, AND
  masks on the BMP frames, and a PNG-compressed 256 px frame.
- The Linux smoke check reads `_NET_WM_ICON` as CARDINALs and requires a
  visible icon, a live window at capture, and a non-blank screenshot.
- `build-sidecars.sh` derives the VCS stamp from the binaries
  (`go version -m`), so an untracked file can no longer produce a clean stamp
  that Windows packaging rejects.
- Corrected stale icon comments, the Windows packaging command in the Uno
  readme, and the Linux slim runtime name.

### Downloads

| Bundle | 7z / tar.xz | zip / tar.gz |
|:--|--:|--:|
| Windows slim | 8.4 MiB | 13.6 MiB |
| Windows portable | 47.4 MiB | 75.9 MiB |
| Linux slim | 15.3 MiB | 21.7 MiB |
| Linux portable | 20.9 MiB | 30.2 MiB |

## v1.5.1 — 2026-11-24

### Fixed

- Bound every device write to the sidecar session and generation captured when
  the dialog/page action started; a bridge restart or device swap now aborts
  before sending.
- Added request deadlines to the bridge protocol. Queued writes are skipped,
  multi-step writes stop between steps, and expired writes report
  `deadline_exceeded` instead of running after the UI timed out.
- Preserved `PartialWriteError` through profile/DPI/sensor/button writes and
  verified readback values against the requested polling rate, DPI slots,
  sensor fields, and button actions.
- Distinguished a sent-but-unconfirmed write (`result_unknown`) from a rejected
  write for lost, malformed, pending, and uninitialized HID replies.
- Windows: paired command/report endpoints by container ID, rejected ambiguous
  same-model pairs when the container ID is unavailable, and verified the
  firmware-updater Job Object/signature path.
- Linux: serialized writable hidraw handles with `flock` on the device fd,
  independent of TMPDIR, UID, and network namespaces.
- DPI writes preserve hidden raw slots (including `0xffff`) and refuse to write
  when hidden slots cannot be read; readback checks every supplied slot after
  encoder normalization.
- Preset saves now require a fresh, complete read from the current generation;
  battery wake-ups no longer save a stale display cache, and an expired save
  does not touch disk.
- Demo startup opens the virtual provider before `ready` without making real
  HID startup synchronous.
- Bounded the bridge notification channel, rotated diagnostic logs, surfaced
  preset-store errors, persisted `DOTNET_ROOT` in Linux autostart, and tightened
  the legacy Wails/WinUI state ordering.
- Added bridge/service/profile regression tests and a demo-asserting Linux smoke
  script.

### Downloads

| Bundle | 7z / tar.xz | zip / tar.gz |
|:--|--:|--:|
| Windows slim | 8.9 MB | 14.1 MB |
| Windows portable | 47.8 MB | 76.4 MB |
| Linux slim | 15.6 MB | 22.1 MB |
| Linux portable | 21.2 MB | 30.6 MB |

## v1.5.0 — 2026-11-24

### Changed

- Release bundles are split into **slim** (framework-dependent) and
  **portable** (self-contained) variants for Windows and Linux
- Windows slim requires the .NET 10 Desktop Runtime and Windows App Runtime 2.x (2.5.1 or later, x64)
- Linux slim requires the .NET 10 Runtime
- Windows portable and Linux portable need no runtime installation
- Removed the unused Windows ML payload (ONNX Runtime and DirectML, ~40 MB)
  from both Windows bundles
- Disabled ReadyToRun images, removed PDBs, and limited satellite resources to
  English
- Linux portable is published with IL trimming; the bridge protocol now uses
  source-generated `System.Text.Json` metadata
- Added `uno/package-linux.sh` and `uno/package-windows.ps1`

### Fixed

- Corrected the Windows slim prerequisite to Windows App Runtime 2.x with a
  2.5.1 minimum (x64); the first draft documented 1.8, which the bootstrap does
  not accept
- Rebuilt the Windows bundles with the sidecar from the release commit so its
  VCS stamp is clean
- DPI stage serialization under trimming now writes a JSON array instead of
  failing on an `IReadOnlyList` to `List` cast
- Added a bridge regression test for the DPI request payload

### Download sizes

| Bundle | 7z / tar.xz | zip / tar.gz |
|:--|--:|--:|
| Windows slim | 8.8 MB | 14.0 MB |
| Windows portable | 47.8 MB | 76.3 MB |
| Linux slim | 15.6 MB | 22.1 MB |
| Linux portable | 21.2 MB | 30.6 MB |

The Windows slim `.7z` is about 12.7× smaller than the v1.4.0 Windows zip
(111.7 MB); the Linux slim `.tar.xz` is about 3.8× smaller than the v1.4.0
Linux tarball (58.9 MB).

## v1.4.0 — 2026-11-24

### Added

- Uno Platform single-project port of the WinUI UI for Windows and Linux
- Go sidecar packaging, single-instance ownership, autostart migration, bridge
  session/generation ordering, tray integration, and close-to-tray behavior

## v1.3.0 — 2026-11-23

### Added

- WinUI and Wails "Start in the notification area" setting
- Auto-start registry commands now carry `--hidden` when that setting is enabled
- Wails uses its own `RapooControlWails` Run entry so it cannot overwrite the WinUI auto-start
- Wails can read UTF-8 BOM preference files written by Windows PowerShell

### Changed

- Version bumped to 1.3.0

### Fixed

- Closing WinUI no longer kills an in-flight official firmware updater child process
- Hidden startup falls back to a visible window when the notification icon cannot be created
- WinUI and Wails use separate auto-start Run values and migrate legacy values only when they belong to that app
- Wails tray auto-start includes `--hidden`; startup-setting failures are reported instead of silently ignored
- Single-instance show requests are queued until the window is ready; hidden second launches do not force a show
- 0-TX reconnects and polls are serialized under one owner; the official updater locks out normal mode changes
- The writable HID command endpoint is owned by one process through a named mutex
- The sidecar restarts with per-process state, timeout-aware writes, embedded-sidecar hash/protocol checks, and publish-time validation
- Presets record the hardware generation, validate Gen-A steps vs. Rev B milliseconds, and use a cross-process lock file
- WinUI waits for a valid sidecar handshake before the first RPC and isolates restarts from old read loops
- Auto-start migration recognizes the documented v1.2.0 filenames and new per-app markers
- Early second-launch requests use a manual-reset event and synchronized Wails state
- Firmware updates run under a detached, console-less guard process that holds every supported device's HID command mutex and waits for existing handles to close
- The guard reports readiness only after the official updater actually starts, so the UI no longer claims success on a failed launch
- Polling mode is restored before the updater guard is cleared, so a rejected/retried update cannot leave 0-TX behind
- WinUI serializes bridge startup, waits for the handshake before any RPC, and retries after a launch failure
- Early show requests use a locked handoff; the Wails tray auto-start toggle goes through the app's migration and legacy cleanup
- WinUI uses an explicit sleeping state, respects an explicit `IsPromoted=0`, writes preferences atomically, and clamps wired DPI rates
- Wails preference files with a UTF-8 BOM are accepted

## v1.2.0 — 2026-11-22

### Added

- WinUI notification-area icon with the live battery percentage, tooltip, and menu
- WinUI close-to-tray and Start with Windows settings
- WinUI battery row on the Overview page
- Tray menu for polling modes, demo mode, reload, open, and quit

### Fixed

- Both apps retry transient dongle-busy replies and debounce sleep reports, so the UI no longer flashes "sleeping" while the mouse is online
- WinUI draws the same transparent, pixel-aligned battery icon as the Wails tray instead of a dark generated square
- Wails and the standalone tray promote the notification icon in Windows 11
- Wails and WinUI default close-to-tray to off and migrate old preferences to an explicit opt-in
- Wails only hides to the tray after the notification icon has been created

### Changed

- The notification icon is rendered at the system small-icon size as a transparent 7-segment battery with a level bar
- Version bumped to 1.2.0

## v1.1.0 — 2026-11-22

### Added

- English is the default UI language; Japanese is available in Settings → Language
- `RAPOO_LANG=en|ja` environment variable support for both UIs and the WinUI sidecar
- Language preference persistence; a saved Settings choice takes precedence over the environment default

### Changed

- README, changelog, and release notes are now in English
- Version bumped to 1.1.0

## v1.0.0 — 2026-11-22

### Added

- Native WinUI 3 app (`winui/RapooControl`) backed by the Go `rapoo-bridge` sidecar
  - Overview, DPI, sensor, buttons, profiles, and settings pages
  - 10-button remapping, keyboard assignments, and left-click protection
  - Profile save / apply / delete
  - Firmware version display and official updater launch (this app never flashes)
  - 0-TX (passive) mode, demo mode, factory reset
  - Icon-only Reload/Apply actions at the bottom-right of the sidebar
- Single-file WinUI distribution: the sidecar is embedded and extracted to `%LOCALAPPDATA%\rapoo-vt9pro-4k\bin` on first launch
- Wails palette aligned with WinUI 3 in dark and light themes
- `rapoo-bridge` sidecar package

### Fixed

- Windows HID close now waits for in-flight I/O
- Linux HID rejects invalid `HIDIOCGINPUT` lengths and only falls back on `ENOTTY`
- Linux command/report collections pair by physical device ID
- 0-TX closes the active HID client synchronously
- Polling mode is persisted and applied before the first HID open
- The official updater runs with HID in passive mode and restores the previous mode
- Button writes validate all 10 slots, protect left click, and read back
- Presets are validated before apply, saved atomically, and report load errors
- Presets persist the LED low-power setting

### Known limitations

- WinUI and Wails/tray cannot own HID at the same time.
- WinUI is unpackaged; the single-file executable extracts the sidecar on first launch.
- Some Linux hidraw multi-collection layouts are not supported.
- The official update server signature parameters are not known; use the official software.
- Macros are not supported. The onboard memory stores one 4-byte action per button.
