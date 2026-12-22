# Rapoo Control (Uno Platform project)

The app itself: UI, device layer, and platform integration in one process.
See [the architecture notes](../../docs/ARCHITECTURE.md) for how the parts fit
together and [the protocol notes](../../docs/PROTOCOL.md) for the wire format.

| Target | Used for |
|:--|:--|
| `net10.0-windows10.0.26100` | Windows (WinAppSDK, unpackaged, win-x64) |
| `net10.0-desktop` | Linux (Skia, X11) |
| `net10.0` | The unit tests; no UI runtime starts |

- `Device/` — HID access, protocol, the device thread, presets
- `Services/` — localization, tray, sign-in entry, single instance, log
- `Localization/` — string keys and the English and Japanese catalogs
- `ViewModels/`, `Views/`, `Controls/` — the six pages and the settings card
- `*.Windows.cs` / `*.Other.cs` — platform halves of a partial class

## Run without a mouse

```bash
RAPOO_DEMO=1 dotnet run --project uno/RapooControl -f net10.0-desktop
RAPOO_DEMO=1 RAPOO_DEMO_PID=4612 dotnet run --project uno/RapooControl -f net10.0-desktop   # another catalog mouse
```

`RAPOO_DATA_DIR` redirects settings and `app.log` to another folder.
