# WirelessBatteryWidget

**English** | [简体中文](README.zh-CN.md)

[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D6?logo=windows11)](https://github.com/Tianjiao-Shi/wireless-battery-widget-win11/releases)
[![Runtime](https://img.shields.io/badge/.NET-8.0%20Desktop-512BD4)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Size](https://img.shields.io/badge/Single--File%20EXE-~255%20KB-10B981)](https://github.com/Tianjiao-Shi/wireless-battery-widget-win11/releases)
[![License](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A minimalist, ultra-lightweight (**~255 KB** single-file `.exe`) Windows 11 taskbar battery indicator for **Bluetooth (BLE & Classic)** and **2.4G wireless** keyboards and mice.

Built in pure C# (.NET 8 WPF) with native Win32 APIs (`hid.dll`, `setupapi.dll`, `BluetoothAPIs.dll`, `cfgmgr32.dll`). No Electron, no Python runtime, no background services, and 100% offline.

<p align="center">
  <img src="assets/preview.png" alt="WirelessBatteryWidget seamless Windows 11 taskbar preview" width="560" />
</p>

---

## Features

- **Seamless Win11 Taskbar Integration**: Dual-row micro battery bars (keyboard + mouse) that blend directly into the taskbar, with subtle hover highlight, automatic fullscreen hiding, and a pulsing low-battery alert pill (`≤ 20%`, not charging).
- **Flexible Docking & Auto-Theme**:
  - Automatically adapts to Windows Light / Dark taskbar theme in real time;
  - Right-click menu → **Dock Position (`停靠位置`)** supports **Primary Taskbar**, **Secondary Taskbar** (default, with auto-fallback), and **Primary Bottom-Right**;
  - One-click **Launch at Startup (`开机启动`)**.
- **Universal Bluetooth Support (Out of the Box)**:
  - **BLE GATT (`0x180F` / `0x2A19`)**: Native Win32 `BluetoothAPIs.dll` reads live battery levels for modern BLE keyboards and mice.
  - **Windows BT PnP Fallback (`DEVPKEY_Bluetooth_Battery`)**: Covers Classic Bluetooth and any peripheral whose battery Windows tracks, while filtering out headsets, speakers, watches, and gamepads.
- **2.4G Wireless Support**:
  - **Logitech HID++ 2.0 (Built-in)**: Native support for Unifying, Logi Bolt, and Lightspeed receivers/devices (`0x1004` Unified Battery, `0x1000` Battery Status, `0x1001` Battery Voltage).
  - **Declarative `devices.json` Rule Engine**: Add new 2.4G proprietary HID keyboards/mice with a short JSON rule — built-in rules are embedded in the `.exe`, and external overrides are supported in the app folder or `%LocalAppData%\WirelessBatteryWidget\devices.json`.
- **Battery-Friendly Polling**: Silent background refresh every 10 minutes; left-click anytime for an instant animated refresh. Shows `—` on read failure and never fabricates battery levels.

---

## Quick Start

1. Download `WirelessBatteryWidget.exe` from the [Latest Release](https://github.com/Tianjiao-Shi/wireless-battery-widget-win11/releases/latest).
2. Make sure [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) is installed (already present on many Windows 11 machines).
3. Double-click `WirelessBatteryWidget.exe` — it docks cleanly into your taskbar with no installation required.
4. **Left-click** to refresh immediately; **Right-click** to change dock position, toggle startup, or exit.

---

## Privacy & Security Guarantee

1. **Read-Only Battery Channels — Never Touches Keystrokes or Mouse Input**:
   - The 2.4G HID layer hard-blocks all standard HID input collections (`UsagePage < 0xFF00`). It **never** opens standard keyboard (`0x01 / 0x06`) or mouse (`0x01 / 0x02`) input streams.
2. **Zero Input Hooks**:
   - Registers no `WH_KEYBOARD_LL`, `WH_MOUSE_LL`, or Raw Input hooks.
3. **100% Local & Offline**:
   - Zero network requests, zero telemetry, zero cloud sync, and never accesses browser cookies, credentials, or clipboard.

---

## Supported Devices

| Transport | Coverage | Notes |
|---|---|---|
| **Bluetooth LE (BLE GATT)** | ~95% of modern BLE keyboards & mice | Auto-detected via `0x180F` / `0x2A19` + `DeviceContainer_Category` (e.g. RK R75 Pro BLE) |
| **Bluetooth Classic / Windows PnP** | Fallback for legacy & system-tracked BT | Read-only `DEVPKEY_Bluetooth_Battery` |
| **Logitech 2.4G (HID++ 2.0)** | Unifying / Logi Bolt / Lightspeed | Built-in `LogitechHidppProvider` (e.g. G502 X LIGHTSPEED) |
| **Ticktype / NuPhy 2.4G (`0x19F5`)** | `EVO75s` (verified) & NuPhyIO 2.4G family | Built-in `devices.json` |
| **YJX / K-snake 2.4G (`0xA8A5`)** | `K-snake X9` (verified) & YJX mouse family | Built-in `devices.json` |

---

## Device Not Detected? Adapt It with an AI Agent & Open a PR!

Community contributions for new keyboards and mice are **warmly welcomed**! Even if you don't write C#, you can let an AI coding agent (such as **Antigravity, Claude Code, Cursor, or Windsurf**) diagnose your hardware, add compatibility, and prepare a PR in minutes.

### Step 1: Clone the Repo Locally

```powershell
git clone https://github.com/Tianjiao-Shi/wireless-battery-widget-win11.git
cd wireless-battery-widget-win11
```

Open this folder in your AI Agent / IDE. (The repo ships with `AGENTS.md` and `Docs/ROUTER.md`, so the agent automatically knows the architecture and safety rules.)

### Step 2: Copy-Paste This Prompt to Your AI Agent

> My wireless keyboard/mouse (`<your model name>`, connected via `<2.4G / Bluetooth>`) is not showing its battery in `WirelessBatteryWidget.exe`.
> Please read `AGENTS.md` and `Docs/ROUTER.md` first, then run `--probe` and `--scan-hid` to diagnose my device, add compatibility if the hardware exposes a read-only battery interface, rebuild `WirelessBatteryWidget.exe`, and verify with real hardware output.

### Step 3: Key Troubleshooting Points for AI Agents

1. **Always start with built-in CLI diagnostics (no GUI launched)**:
   ```powershell
   # Run a one-shot battery probe across all providers (prints JSON)
   .\WirelessBatteryWidget.exe --probe

   # List vendor-defined HID interfaces (UsagePage >= 0xFF00 only)
   .\WirelessBatteryWidget.exe --scan-hid
   ```
2. **If your device is on Bluetooth (BLE / Classic)**:
   - Confirm Windows Settings shows the device as **Connected** (not merely paired/offline).
   - Check `DEVPKEY_DeviceContainer_Category` (`Input.Keyboard` / `Input.Mouse`), `DEVPKEY_Bluetooth_ClassOfDevice`, and the keyword fallback list in `BleGattProvider.cs` & `WindowsBluetoothBatteryProvider.cs`.
3. **If your device is on a 2.4G USB receiver**:
   - Inspect only vendor HID channels (`UsagePage >= 0xFF00`) from `--scan-hid`.
   - **Prefer declarative rules**: add a hardware-verified entry to `WirelessBatteryWidget/devices.json` (you can test locally first by placing a `devices.json` next to `WirelessBatteryWidget.exe` or in `%LocalAppData%\WirelessBatteryWidget\devices.json`). Only add a new `IDeviceBatteryProvider` if the protocol requires multi-packet framing or dynamic checksums.
   - **Know when stock 2.4G firmware doesn't report battery**: some tri-mode QMK/VIA 2.4G receivers (e.g. RK R75 Pro `342D:E487` on `0xFF60:0x0061`) run stock VIA protocol for keymapping/RGB only and reply `0xFF` (`id_unhandled`) to battery queries. In that case, switch the keyboard to **Bluetooth (BLE)** mode rather than adding a broken rule.
4. **Non-negotiable safety rules**:
   - **Never** open standard keyboard/mouse input HID interfaces (`UsagePage < 0xFF00`) or register input hooks.
   - **Never** fabricate battery levels or commit unverified rules — every PR must be verified on real hardware with `--probe`.

### Step 4: Verify & Submit a PR

1. Confirm `.\WirelessBatteryWidget.exe --probe` returns your device's real battery percentage.
2. Rebuild the single-file `.exe` (see below) and confirm the taskbar widget launches cleanly.
3. Fork this repo on GitHub, commit your changes (e.g. `devices.json` or provider fix — note that `WirelessBatteryWidget.exe` is gitignored), push to your fork, and open a **Pull Request** including:
   - Device model & connection mode (`2.4G` or `BLE`)
   - Your `--probe` JSON output (hardware verification)

---

## Build from Source

Requires Windows 10/11 and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (compatible with .NET 8/9/10 SDK):

```powershell
# Debug build
dotnet build .\WirelessBatteryWidget\WirelessBatteryWidget.csproj -c Debug

# Publish single-file Release executable (~255 KB)
dotnet publish .\WirelessBatteryWidget\WirelessBatteryWidget.csproj -c Release -r win-x64 --no-self-contained -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\WirelessBatteryWidget\bin\publish
Copy-Item .\WirelessBatteryWidget\bin\publish\WirelessBatteryWidget.exe .\WirelessBatteryWidget.exe -Force
```

---

## License

[MIT](LICENSE)
