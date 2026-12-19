# Rapoo update server notes

Last updated: 2026-11-22

## Confirmed findings

The official `RapooGameDev` software uses the following API:

- Base URL: `http://api.driver.rapoo.cn`
- Driver/version check: `POST /v1/driver/version`
- Cloud settings: `/v1/driver/config2/get`, `/v1/driver/config2/save`
- Macro settings: `/v1/driver/macro/config/get`, `/v1/driver/macro/config/save`
- User: `/v1/user/*`
- Upload: `/v1/file/upload`

When required parameters are missing, `POST /v1/driver/version` returns
`{"code":7,"data":null,"msg":"缺少必要的参数"}`. A signed request is required,
and the parameter format has not been analysed yet.

## Firmware packages

The official software installation includes the following files:

```text
C:\Program Files (x86)\Rapoo\RapooGameDev\Update\Local\
├── vt9pro\VT9PRO_Update.zip
├── V+4K\4K_Update.zip
└── V+Dongle\Dongle_Update.zip
```

Each ZIP uses the Nordic DFU format with `manifest.json`, `.bin`, and `.dat`
files. `Update\Clouds` is the cache for packages downloaded by the official
app.

## Unresolved

- The signing parameters for `api.driver.rapoo.cn` (timestamp, nonce, sign,
  etc.) have not been identified.
- The `rapooweb` S3 bucket cannot be listed, and guessed firmware URLs return
  403.
- Launching the official app over SSH could not reproduce its update-check
  traffic because it ran in session 0.

## Next steps

1. Run "Check for updates" in the official app from a Windows desktop session.
2. Capture requests to `api.driver.rapoo.cn` with `pktmon` or Fiddler.
3. Identify the signing parameters and firmware URL.
4. Automate only the download and hand flashing to the official updater.

This app currently displays the firmware version and launches the official
updater. It does not flash firmware itself.
