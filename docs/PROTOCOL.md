# Rapoo VT9 Pro 4K HID Protocol Specification (`MouseForRealtek` / Chip `0x0E`)

This document describes the vendor HID protocol used by the **Rapoo VT9 Pro 4K** wireless/wired gaming mouse family, reverse-engineered from Rapoo's official Windows software (`RapooDevice.dll` in **Rapoo A-HUB v1.0.19** and **RapooGameDev v1.6.29**).

---

## 1. USB / HID Device Identification

| Model | Connection | Vendor ID | Product ID | Official Class | Opcode Gen | Target Byte |
| :--- | :--- | :---: | :---: | :--- | :---: | :---: |
| **VT9 Pro 4K** | Wireless (4K Dongle) | `0x24AE` | `0x1211` | `QDeviceVT9PRO_4K_Wireless` | **Gen-A (`0xAx`)** | `0xA5` |
| **VT9 Pro 4K** | Wired (USB-C) | `0x24AE` | `0x4411` | `QDeviceVT9PRO_4K` | **Gen-A (`0xAx`)** | `0xFF` |
| **VT9 Pro 4K (Rev B / EU)** | Wireless (4K Dongle) | `0x24AE` | `0x1227` | `MouseForRealtek` | **Gen-B (`0xBx`)** | `0xA5` |
| **VT9 Pro 4K (Rev B / EU)** | Wired (USB-C) | `0x24AE` | `0x4427` | `MouseForRealtek` | **Gen-B (`0xBx`)** | `0xFF` |

> **Related (Non-Realtek) VT9 Pro PIDs** (Nordic `Mouse` class, different framing):
> - `0x418A` (VT9 Pro Wired), `0x185A` (VT9 Pro 1K Dongle), `0x1601` (V2M 4K Dongle).

---

## 2. HID Interfaces & Top-Level Collections

The USB composite device exposes two USB interfaces:

1. **`MI_00` (`InterfaceNumber == 0`) — Standard Boot/4K Mouse Input**
   - `UsagePage = 0x0001` (Generic Desktop), `Usage = 0x0002` (Mouse).
   - Carries up to **4000 Hz** motion and button input reports.
   - **Gaming Safety Rule**: Never open, query, or touch `MI_00` (not even for enumeration metadata when avoidable).

2. **`MI_01` (`InterfaceNumber == 1`) — Vendor Control & Telemetry Collections**
   - Exposes multiple top-level collections (`COL01`..`COL07` on Windows):
   - **Command Channel (`path`)**:
     - `InterfaceNumber == 1`, `UsagePage >= 0xFF00` (Vendor-Defined), **`Usage == 0x000E` (`14`)**.
     - Used for request/response commands (`Report ID 0xBA`).
     - Opened with `FILE_SHARE_READ | FILE_SHARE_WRITE` (`GENERIC_READ | GENERIC_WRITE`) so multiple apps can coexist without locking each other out.
   - **Async Notification Channel (`path_report`)**:
     - `InterfaceNumber == 1`, `UsagePage >= 0xFF00` (Vendor-Defined), **`Usage == 0x0002`** (specifically `COL05` on Windows when multiple `Usage == 0x0002` collections exist).
     - Streams unsolicited interrupt `Input` reports (`Report ID 0xBB` battery/online changes, `Report ID 0xBD` DPI/profile/key notifications).
     - Can be opened **read-only** (`GENERIC_READ`, `FILE_SHARE_READ | FILE_SHARE_WRITE`) for 100% passive telemetry with zero outbound USB packets.

---

## 3. Command Transport (`Report ID 0xBA`)

### 3.1 Packet Framing
All outbound commands on the `Usage == 0x000E` collection are **32-byte (`0x20`)** logical frames (zero-padded to the OS `OutputReportByteLength` if larger):

| Byte | Name | Value / Description |
| :---: | :--- | :--- |
| `0` | `ReportID` | Always `0xBA` |
| `1` | `Target` | `0xA5` = Remote Wireless Mouse (via 4K Dongle)<br>`0xFF` = Local Device (Wired USB Mouse, or the 4K Dongle MCU itself) |
| `2` | `Opcode` | **Gen-A (`0x1211`/`0x4411`)**: `0xA1`..`0xAA` (`0xA3`=FW, `0xA4`=ReadMem, `0xA5`=WriteMem, `0xAA`=Battery)<br>**Gen-B (`0x1227`/`0x4427`)**: `0xB1`..`0xBA` (`0xB3`=FW, `0xB4`=ReadMem, `0xB5`=WriteMem, `0xBA`=Battery) |
| `3..31` | `Payload` | Command-specific arguments, padded with `0x00` (no checksum is used) |

### 3.2 Control-Pipe Request / Response Handshake (`SET_REPORT` + `GET_REPORT`)
Crucially, the `COL04` (`Usage == 0x000E`) firmware processes `0xBA` commands on the **USB Control Pipe (`SET_REPORT (Output)` + `GET_REPORT (Input)`)**, **NOT** on the Interrupt OUT pipe (`WriteFile` is ignored and leaves the `0xBA` input buffer as `00 00...`!):

1. **Send Output Report via USB Control Pipe (`SET_REPORT (Output)`)**:
   - **Windows**: `HidD_SetOutputReport(h, buf, 32)` (`IOCTL_HID_SET_OUTPUT_REPORT`).
   - **Linux**: `ioctl(fd, HIDIOCSOUTPUT(32), buf)` (`_IOWR('H', 0x0B, 32)`).
2. Wait RF round-trip delay (`35–50 ms` wireless / `5 ms` wired).
3. **Read Input Report via USB Control Pipe (`GET_REPORT (Input)`, Report ID `0xBA`)**:
   - Prepare 32-byte buffer with `buf[0] = 0xBA`.
   - **Windows**: `HidD_GetInputReport(h, buf, 32)` on a synchronous (non-overlapped) handle.
   - **Linux**: `ioctl(fd, HIDIOCGINPUT(33), buf)` (`_IOWR('H', 0x0A, 33)`).
   - **OS Prefix Normalization**:
     - On Windows, `hidclass.sys` copies the firmware's raw USB report payload directly starting at `buf[0]` (`[status, b1, b2, ...]`, e.g. `01 01 1e ...` for 30% battery).
     - On Linux, `usbhid` preserves `buf[0] == 0xBA` and writes the USB payload at `buf[1..]` (`[0xBA, status, b1, b2, ...]`).
     - Stripping a leading `0xBA` byte (`if raw[0] == 0xBA { resp = raw[1:] }`) yields an identical normalized `resp` slice on both Windows and Linux.
5. **Status & Busy-Polling**:
   - `resp[0] == 0x01`: **Success** — payload follows in `resp[1..]`.
   - `resp[0] == 0x02`: **Pending / RF Timeout** — while the 4K dongle is waiting for an RF ACK from the wireless mouse, it initially returns `0x02`. Sleep `2 ms` and repeat `GET_INPUT_REPORT` (up to ~80–250 polls = `160–500 ms`). If it remains `0x02`, the wireless mouse is **asleep or powered off** while the 4K dongle remains plugged in.
   - Any other value: Transport/protocol error.

---

## 4. Command Reference

### 4.1 Read Battery & Charging State (`Opcode 0xBA`)
- **Request**:
  ```text
  [0xBA, Target, 0xBA, 0x00, ... 0x00]
  ```
- **Normalized Response (`resp`)**:
  - `resp[0]`: Status (`0x01` = Online, `0x02` = Wireless mouse asleep/offline)
  - `resp[1]`: `BatStatus`
    - `0x01` = Discharging (running on battery)
    - `> 0x01` (typically `0x02`) = Charging
  - `resp[2]`: `Electricity` — Battery percentage `0..100` (`uint8`, clamp to `100`).

### 4.2 Passive Async Notifications (`Usage == 0x0002`, Interrupt `ReadFile`)
Reading interrupt Input packets from the `Usage == 0x0002` (`COL05`) collection requires **zero writes**:

1. **Report ID `0xBB` — Battery / Online / Status Push**:
   | Byte | Field | Meaning |
   | :---: | :--- | :--- |
   | `0` | `ReportID` | `0xBB` |
   | `3` | `DeviceStatus` | Online/connection indicator (`0` = offline/sleep, non-zero = active) |
   | `4` | `SubStatus` | Auxiliary status byte |
   | `5` | `BatStatus` | `1` = Discharging, `> 1` = Charging |
   | `6` | `Electricity` | Battery percentage `0..100` |

2. **Report ID `0xBD` — Profile / DPI / Button Event Push**:
   - `raw[0] == 0xBD`, `raw[1] == 0x01`:
     - `(raw[2] >> 4) & 0x0F`: Active onboard profile index (`CurConfigID`).

### 4.3 Read Firmware Version (`Opcode 0xB3` Mouse / `Opcode 0xB1` Dongle)
- **Mouse Firmware (`0xB3`)**:
  - TX: `[0xBA, Target, 0xB3, 0x00, ...]`
  - RX (`resp[0] == 0x01`): `ver := binary.LittleEndian.Uint32(resp[1:5])`
    - Example: `ver == 222` (`0x000000DE`) displays as `2.22` (`V222` / `fwVersion: 222` in official config JSON).
- **Dongle Firmware (`0xB1`)**:
  - TX: `[0xBA, 0xFF, 0xB1, 0x00, ...]`
  - RX (`resp[0] == 0x01`): `ver := binary.LittleEndian.Uint32(resp[1:5])`

### 4.4 Read Onboard Memory (`Opcode 0xB4`)
- **Request**:
  ```text
  Byte 0:    0xBA
  Byte 1:    Target (0xA5 wireless / 0xFF wired)
  Byte 2:    0xB4
  Byte 3:    Count (number of bytes to read, e.g. 4, 8, 20, 24)
  Byte 4..7: Address (uint32 little-endian)
  Byte 8..31: 0x00
  ```
- **Normalized Response (`resp`)**:
  - `resp[0]`: `0x01` (OK)
  - `resp[1..3]`: Header / echo bytes
  - **`resp[4 : 4+Count]`**: Read memory bytes `[mem[Addr], mem[Addr+1], ...]`.

### 4.5 Write Onboard Memory (`Opcode 0xB5`)
- **Request**:
  ```text
  Byte 0:           0xBA
  Byte 1:           Target (0xA5 wireless / 0xFF wired)
  Byte 2:           0xB5
  Byte 3:           Count (number of data bytes, <= 24)
  Byte 4..7:        Address (uint32 little-endian)
  Byte 8..8+Count:  Data bytes to write
  Remaining..31:    0x00
  ```
- **Normalized Response (`resp`)**:
  - `resp[0] == 0x01` indicates write committed.
  - Note: Official software performs **read-modify-write** on 4-byte aligned words (e.g. reading 4 bytes, replacing 1 byte, writing 4 bytes back) to preserve adjacent flags in flash/SRAM.

### 4.6 Other Direct Opcodes (`MessageManager` Table)
| Key | Opcode | Purpose in `RapooDevice.dll` |
| :---: | :---: | :--- |
| `0x07D1` / `0x07E5` | `0xB1` | Read receiver/device ID / dongle firmware version |
| `0x07D2` | `0xB2` | Read RF pairing / address status |
| `0x07D3` | `0xB3` | Read mouse firmware version |
| `0x07D4` | `0xB4` | Read onboard memory (`[count, addr_le32]`) |
| `0x07D5` | `0xB5` | Write onboard memory (`[count, addr_le32, data...]`) |
| `0x07D7` | `0xB7` | Get active onboard profile (`CurConfig`) |
| `0x07D8` | `0xB8` | Set active onboard profile (`CurConfig`) |
| `0x07DA` | `0xBA` | Get battery percentage & charging status (`getElectricity`) |
| `0x07DF` | `0xD0` | Factory reset (`setReset`) |
| `0x0803`..`0x080A` | `0xC0`..`0xC7` | 4K pairing / RF channel / dongle LED control commands |

---

## 5. Onboard Memory Map (`MouseForRealtek`)

| Address | Size | Field / Layout | Encoding Details |
| :---: | :---: | :--- | :--- |
| `0x0880` | `4`–`8` B | **Polling Rate (`ReturnRate`)** | `mem[0x880]` & `mem[0x882]` = Rate code:<br>`0x08`=125 Hz, `0x04`=250 Hz, `0x02`=500 Hz, `0x01`=1000 Hz,<br>`0x84`=2000 Hz, `0x82`=4000 Hz, `0x81`=8000 Hz.<br>`mem[0x881]` = `Wireless8KSwitch` flag (preserve on RMW). |
| `0x0884` | `1` B | **Lift-Off Distance (`SilentHeight`)** | `1..11` -> Level `0..10` (`1.0 mm .. 2.0 mm` in `0.1 mm` steps). |
| `0x0885` | `1` B | **Motion Sync** | `0x00` = Off, `0x01` = On (RMW 4 bytes at `0x0884`). |
| `0x0888` | `24` B | **X-DPI Table & Stage Count** | `mem[0x888 + i*2]` (`i=0..6`): `uint16` LE X-DPI (`50..26000`, step `50`).<br>`mem[0x896]` (`+14`): `stageCount - 1` (`0..6` -> 1..7 stages).<br>`mem[0x898]` (`+16`): Current DPI stage (`0..6`). |
| `0x0898` | `4` B | **Current DPI Stage (`CurDPIGear`)** | `mem[0x898]`: `0..6` (0-based index for stages 1..7; preserve `0x899..0x89B` on RMW). |
| `0x08C0` | `1` B | **Key Press Debounce** | **Gen-A (`0x1211`/`0x4411`)**: `0.5 ms` units — `0x01`=0.5ms, `0x02`=1ms, `0x04`=2ms, `0x08`=4ms, `0x10`=8ms, `0x18`=12ms, `0x20`=16ms.<br>**Gen-B (`0x1227`/`0x4427`)**: `(raw - 2)` ms. |
| `0x08C1` | `1` B | **Key Release Debounce** | Same encoding as `0x08C0`. |
| `0x08C2` | `1` B | **Wireless Sleep Timeout** | Minutes (`uint8`, `2..120`, default `10`). |
| `0x08C3` | `1` B | **Sensor Correction Flags** | Bit 0 inverted (`(~b)&1`) = Ripple Control;<br>Bit 1 inverted (`((b>>1)^1)&1`) = Angle Snapping / Linear Correction (`0x03` = both OFF). |
| `0x08C4` | `1` B | **Sensor Angle** | `int8` degrees (`-30`..`+30`). |
| `0x08C5` | `1` B | **Glass Tracking Mode** | `0x00` = Off, `0x01` = On. |
| `0x08C6` | `1` B | **Dongle Indicator / Low-Battery LED Mode** | `0x00`..`0x01`. |
| `0x08C8` | `24` B | **Y-DPI Table** | `mem[0x8C8 + i*2]` (`i=0..6`): `uint16` LE Y-DPI for stages 1..7; `mem[0x8D6]` = `stageCount - 1`. |
| `0x0600`..`0x0637` | `56` B | **10 Physical Button Bindings (4B each)** | `0x0600`=Left (`key 0`), `0x0604`=Middle (`key 2`), `0x0608`=Right (`key 1`), `0x060C`=DPI+ (`key 5`), `0x0610`=DPI- (`key 6`), `0x0614`=Forward (`key 7`), `0x0618`=Back (`key 8`), `0x0624`=Wheel Up (`key 11`), `0x0628`=Wheel Down (`key 12`), `0x0634`=Bottom DIY (`key 13`).<br>4B action payloads: `[03 00 mask 00]` mouse click, `[03 00 01 01]` triple fire, `[08 00 03/05/06 00]` DPI cycle/+/-, `[09 00 01/03 00]` sniper/profile, `[0A 00 00/01 00]` receiver/polling switch, `[04 00 hi lo]` HID Consumer media, `[02 00 mod hidKey]` USB HID keyboard combo, `[FF FF FF FF]` wheel default, `[07 00 00 00]` disabled. |
| `0xAD` / `0xD0` | — | **Factory Reset Command** | Gen-A: `[0xBA, Target, 0xAD, 0x52, 0x3D, 0...]`; Gen-B: `[0xBA, Target, 0xD0, 0...]`. |

---

## Other Rapoo mice (A HUB 1.0.19)

`RapooDevice.dll` registers every device in code (name, wired/wireless PID, interface, usage, chip type), and
`DeviceFactory::getDevice` maps each name to an implementation class. `uno/RapooControl/Device/Catalog.g.cs` is
generated from that table plus the per-model layout files of A HUB and RapooGameDev.

| Class | Mice | Differences from this document |
| :--- | :--- | :--- |
| `MouseForRealtek` | 4K / HSDM line, revisions A and B | None. Revision B (`0x44 2x` / `0x12 2x`) answers Gen-B. |
| `MouseForNordic52` | VT9 Pro, VT9 Pro Mini, VT9 Air Lite, V300 Pro (`0x41xx` / `0x18xx`, 4K dongles `0x16xx`) | Same codecs and addresses; only the firmware query and profile storage differ. |
| `MouseForNordic54` | VT0–VT9, MAX, Air, V2, MASTER (`0x46xx` / `0x14xx`, `0x4Bxx` / `0x1Bxx`) | See below. |
| `MouseForTelink*`, `MouseForNearLink*`, `MouseForWCH`, `MouseForInternet*` | Office and internet-cafe mice | Not decoded; the app only recognises them. |

`MouseForNordic54` (static analysis only):

- Frames use report id `0x06` with 33-byte replies; opcodes are Gen-B.
- Addresses are relative to the active onboard profile base `0x600 + 0x400·(n−1)`; profile 1 equals the fixed addresses above.
- Polling rate writes byte 0 of `0x880` only.
- Debounce bytes are stored raw from the steps `3, 4, 5, 8, 16, 24, 32` (no `+2`).
- Shortcuts are `02 key mod key2`, or `0D key key2 key3` without modifiers; wheels are `0B/0C FF dir FF`.
- DPI range by name: `MAX V2` / `MASTER V2` / `PRO V2` / `ACE` 10–60000 step 1; other `MAX` / `Air` / `V2` 10–45000 (step 10, 50 from 10050); the rest 50–26000.
- The firmware query takes a one-byte record selector (`B3 00`); status notifications are report `0x07` (charge state at 7, percent at 8).
