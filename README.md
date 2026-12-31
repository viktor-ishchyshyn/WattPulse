# WattPulse

**Lightweight Windows 11 desktop HUD for real-time laptop power monitoring and USB-C Power Delivery (PD) battery-drain protection.**

Built with C# (.NET 10, WPF), the Windows battery API and LibreHardwareMonitorLib. WattPulse helps detect battery drain while a laptop is running from an external charger or power bank. It cannot identify the negotiated USB-C PD contract or measure power at the cable.

---

## Screenshots

<table>
  <tr>
    <td align="center" valign="top">
      <img src="docs/screenshots/overlay-ac.png" alt="WattPulse Overlay on AC/PD Power" width="240" /><br />
      <sub><b>Overlay (AC / USB-C PD)</b></sub>
      <br /><br />
      <img src="docs/screenshots/overlay-battery.png" alt="WattPulse Overlay on Battery" width="240" /><br />
      <sub><b>Overlay (Battery Mode)</b></sub>
    </td>
    <td align="center" valign="top">
      <img src="docs/screenshots/tray-flyout.png" alt="WattPulse Windows 11 System Tray Flyout" width="300" /><br />
      <sub><b>Windows 11 System Tray Flyout</b></sub>
    </td>
  </tr>
</table>

---

## Reading the numbers

| Display | Meaning |
|---|---|
| Input (AC/PD) | Estimated external input, calculated as system power plus signed battery flow. Zero on battery. |
| System | Battery draw when unplugged and available. Otherwise the estimate is CPU package + discrete GPU + calibrated offset. |
| Battery | Positive during charging, negative during discharge. The default ±0.5 W deadband counts as balanced. |
| `~` | Estimate, capacity-derived rate, corrected direction or projected runtime. |
| `—` | Missing or inconsistent telemetry. An arrow can indicate direction when the driver supplies only a status flag. |

The configured PD rating is a reference. Input turns amber from 92% of this value. The estimate can exceed the rating. Conversion losses and power used by the display, fans and accessories vary. A USB-C power meter can verify cable input. The ETA is for the **internal battery** at recent load and does not predict power bank runtime.

### Changes in 1.2.0

- CPU, GPU and battery measurements use the same averaging window on external power. Missing readings never become zero watts. A failed package update invalidates its sample. Sensors are reselected on each update.
- Charge and discharge flags, signed rate and changes in remaining energy determine battery flow. Two or more consistent changes can identify a sign error or estimate flow if the rate is zero or missing. The capacity slope uses a linear fit over up to 60 seconds of actual sample times. Estimates take time to establish and depend on the resolution of the battery controller.
- Relative capacities are kept out of watt calculations. Multiple system batteries use complete pack totals and capacity-weighted wear. The app discards history when batteries, power source or monitoring conditions change, after gaps, and on resume.
- Sustained drain over 3 W on external power for at least 15 seconds triggers a red border and optional notification. This warns about battery drain without assuming a specific cause. Runtime is also visible when unplugged.
- Calibration requires at least 15 seconds of stable, simultaneous observations. The proposed offset is the median of the individual discharge-minus-components values. Variation, unavailable sensors or a negative residual prevent calibration.
- Settings preserve concurrent tray edits. A shortcut conflict keeps the previous shortcut active. A damaged configuration is backed up with an `.invalid` extension before replacement. A bounded error log is stored in `%LocalAppData%\WattPulse\WattPulse.log`.
- Overlay and tray placement use the nearest monitor work area and persist exact startup coordinates across mixed-DPI displays. Task Scheduler entries are scoped to the user and executable directory. Only a matching legacy task is migrated when enabling startup.
- Redesigned dark UI polish: whole-number watt display, live visual preview in Settings without closing on Save, dark Windows 11 unsaved-changes confirmation dialog, custom opacity slider, smooth Precision Touchpad scrolling in Settings and Diagnostics, and crisp vector tray logo rendering.

## Desktop features

- **Unobtrusive Borderless Gaming Overlay**
  - Frameless, translucent, `Topmost` HUD engineered to stay visible above **Windowed Borderless** games without stealing focus (`WS_EX_NOACTIVATE`) or cluttering `Alt+Tab` (`WS_EX_TOOLWINDOW`).
  - **Click-through by default** (`WS_EX_TRANSPARENT`). Hold **`Alt`** and hover over the overlay to drag it (with magnetic edge snapping), or toggle Move Mode from the system tray.
  - **Customizable global hotkey** (default `Alt + W`, interactive shortcut recorder with conflict detection).
  - Three overlay size presets (**Compact / Normal / Large**) and configurable background opacity.
- **Modern Windows 11 Tray Flyout & Dark UI**
  - Native Win32 `Shell_NotifyIconW` tray integration (zero `System.Windows.Forms` overhead, survives Explorer restarts) paired with a modern dark WPF tray flyout showing a live mini-dashboard, toggle switches, quick PD limit presets (`65W / 100W / 120W`), and instant **English / Ukrainian** language switching.
  - **BaseSystemOffset calibration** while running on battery with stable load.
  - **Elevated Autostart without UAC prompts** via Windows Task Scheduler (`RunLevel=HighestAvailable`, configured to run even when booting on battery).
- **Low Resource Footprint**
  - Disables `LibreHardwareMonitorLib` sensor history ring buffers (`ValuesTimeWindow = TimeSpan.Zero`), avoids software `DropShadowEffect` blur bitmaps, uses low-memory Workstation GC, and trims working set automatically.

---

## Download & Installation

Local release builds are written to `dist/`. Published builds are available from [Releases](https://github.com/viktor-ishchyshyn/WattPulse/releases).

| Package | File | Description |
|---|---|---|
| **Windows Installer** *(recommended)* | `WattPulse-v1.2.0-win-x64-setup.exe` | Standard Windows 11 setup (`Program Files\WattPulse`), Start Menu / optional Desktop shortcuts, optional no-UAC autostart, clean uninstaller. Stores settings in `%LocalAppData%\WattPulse\config.json`. |
| **Portable Single-File** | `WattPulse-v1.2.0-win-x64-portable.exe` | Self-contained single `.exe`—no installation and no .NET runtime required. Stores `config.json` right next to the executable. |

> **System Requirements:** Windows 10/11 (64-bit, `x64`), Administrator privileges (required for hardware MSR telemetry). No separate `.NET 10` runtime installation is required for the release binaries.

### Optional Prerequisite for CPU Package Power: PawnIO

Starting with `LibreHardwareMonitorLib 0.9.6`, the legacy `WinRing0` kernel driver (frequently blocked by Windows Defender) was replaced with the signed **[PawnIO](https://pawnio.eu/)** driver.

- **Battery and GPU** power readings depend on the hardware and drivers. Some devices only expose battery percentage.
- To read **Intel/AMD CPU Package Power**, install the signed driver from **[pawnio.eu](https://pawnio.eu/)**.
- You can verify driver status and inspect every live sensor anytime via **Tray Icon → Sensor Diagnostics...**.

---

## Usage & Controls

| Action | How |
|---|---|
| **Show / Hide Overlay** | Press **`Alt + W`** (customizable in Settings) or double-click the tray icon |
| **Move Overlay** | Hold **`Alt`**, hover over the HUD, and drag with left mouse button (or enable *Move Overlay Mode* in the tray menu; right-click the HUD to lock) |
| **Open Quick Menu** | Left- or right-click the lightning icon in the system tray |
| **Calibrate `BaseSystemOffset`** | Unplug power, keep brightness and load steady, and open **Settings**. Once the estimate is ready, click **Apply** and **Save** |
| **Switch Language** | Toggle **UA / EN** instantly in the tray flyout or Settings |

---

## Configuration (`config.json`)

WattPulse creates `config.json` automatically and hot-reloads manual edits on the fly:

- **Installed build:** `%LocalAppData%\WattPulse\config.json`
- **Portable build:** `config.json` next to `WattPulse.exe`

```json
{
  "Language": "uk",
  "ToggleHotkey": "Alt+W",
  "BaseSystemOffset": 10,
  "PdLimitWatts": 65,
  "RefreshIntervalSeconds": 2,
  "SmoothingWindowSeconds": 6,
  "DischargeAlertThresholdWatts": 3,
  "DischargeAlertDelaySeconds": 15,
  "BatteryBalanceDeadbandWatts": 0.5,
  "OverlayLeft": null,
  "OverlayTop": null,
  "OverlayPixelLeft": null,
  "OverlayPixelTop": null,
  "OverlayOpacity": 0.88,
  "OverlayScale": "Normal",
  "ShowComponentBreakdown": false,
  "SnapToScreenEdges": true,
  "NotifyOnDischargeAlert": true,
  "StartHidden": false
}
```

---

## Building from Source

**Prerequisites:** `.NET 10 SDK` (or newer) on Windows; **Inno Setup 6** for building the setup installer.

```powershell
# Build & run unit tests
dotnet build WattPulse.sln -c Release
dotnet test WattPulse.sln -c Release

# Build both release artifacts (portable EXE + Inno Setup installer + SHA256SUMS.txt) into dist/
.\scripts\build-release.ps1 -Version 1.2.0
```

---

The release script preserves existing versions, running processes and user settings. Pass `-Offline` to use an already populated NuGet cache. The standard test suite runs on Windows without changing real scheduled tasks. Set `WATTPULSE_VERIFY_LAPTOP=1` for additional checks on a laptop with a discrete GPU, a supported battery and access to Task Scheduler. CPU telemetry in that check requires administrator privileges and PawnIO.

## Project Structure

```text
WattPulse/
├── src/WattPulse/
│   ├── Assets/                # Multi-resolution app & alert icons (16–256 px)
│   ├── Models/                # AppConfig, HardwareSnapshot, PowerStatus
│   ├── Services/              # HardwareMonitorService, WindowsBatteryReader, BatteryTelemetry,
│   │                          # PowerCalculator, BatteryTrend, OffsetCalibration, PowerDisplay,
│   │                          # settings, startup, hotkeys, localization, Win32 and logging
│   └── Views/                 # OverlayWindow, TrayMenuWindow, SettingsWindow, DiagnosticsWindow, ConfirmDialog
├── tests/WattPulse.Tests/     # xUnit calculation, telemetry, WPF, settings, startup and hardware tests
├── installer/WattPulse.iss    # Bilingual (EN/UK) Inno Setup 6 script
└── scripts/build-release.ps1  # End-to-end release build & SHA-256 packaging script
```

---

## License & Acknowledgments

- Licensed under the [MIT License](LICENSE).
- Uses [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (`MPL-2.0`) and [PawnIO](https://pawnio.eu/) for CPU/GPU sensor telemetry.
