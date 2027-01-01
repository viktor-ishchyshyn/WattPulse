# Changelog

All notable changes to **WattPulse** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.2.2] - 2027-01-02

### Fixed
- **Sustained stress-test stability (`PowerCalculator` + `App`)**:
  - Separated heavy-load polling stalls (`5–30 s` during 100% CPU/GPU stress tests) from real sleep/hibernation gaps (`> 45 s`), preventing false `Reset()` calls that wiped `BatteryTrend` sign correction and reset the 15-second discharge alert timer under full load.
  - Moved the sensor polling loop to a dedicated `AboveNormal`-priority background thread (`WattPulse.Monitor`) with non-blocking UI dispatch (`BeginInvoke`) and interval-compensated timing so 100% CPU/GPU workloads do not starve telemetry polling.
- **ASUS EC sign-inversion hardening (`BatteryTrend`)**:
  - Stopped clearing energy history when `Charging` flag flickers to `Unknown` for a single tick while battery energy is dropping.
  - Added prompt sign-flip detection for a single large coarse capacity drop (`≥ 150 mWh`) contradicting an active high charge claim.
  - Added a verbatim real-hardware replay regression test captured from an ASUS Vivobook 16X `K3605ZC` (`A32-K55`) power-bank stress test.
- **Settings calibration UX (`OffsetCalibration` + `AppStyles.xaml`)**:
  - Tuned on-battery stability window (`14–18 s`) and real desktop idle tolerance so `BaseSystemOffset` calibration activates reliably after opening Settings on battery.
  - Added a proper disabled visual state to `SecondaryButtonStyle` so inactive buttons (such as **Apply** while calibrating) look clearly disabled, and clarified the on-battery calibration waiting message.
- **Sensor Diagnostics table layout (`DiagnosticsWindow.xaml`)**:
  - Switched all five columns to proportional star widths with wider value column and `860×560` default window size so long values (`PowerOnline | Charging (0x5)`, `mWh / Wh`) fit without clipping and all columns scale together on resize.

## [1.2.1] - 2027-01-01

### Fixed
- **Settings close-on-save crash**: Deferred `Close()` via WPF `Dispatcher.BeginInvoke` after saving from the unsaved-changes prompt so `SettingsWindow.OnClosing` never triggers `InvalidOperationException`.
- **Hidden battery discharge detection (`BatteryTrend`)**:
  - Quantized reported sign using `BatteryBalanceDeadbandWatts` so `±0.1 W` controller noise no longer resets trend history on every poll.
  - Compared window-integrated reported battery rates against physical `ΔWh` over the same window so healthy dynamic load steps and varying gaming loads are never overwritten with stale 60 s history, while persistently under-reporting (including combined wrong-sign + under-reported) controllers are still caught.
  - Preserved energy history across rapid `0 W / -X W` controller flicker while requiring post-stop `Wh` movement before releasing the zero-transition gate so a final quantized capacity step on load stop never triggers a false alert.
  - Tracked last non-zero reported sign so transitions through `0 W` (`-10 W -> 0 W -> +6 W`) without direction flags reset stale history immediately.
  - Added adaptive rate-regime trimming so sharp load drops (`25 W -> 2 W`) clear inferred alerts promptly (~8–14 s instead of 50+ s) and short bursts (< alert delay) do not trigger false alerts.
  - Immediately cleared inferred discharge when controller direction flags switch to `Charging`, even if remaining `mWh` lags.
  - Extended plateau tolerance and regression window (up to 90 s) for coarse `24 mWh` battery capacity step reporting.
- **Discrete vs. integrated GPU classification**: Recognized discrete Intel Arc (`A###`/`B###`/`Pro A`/`Iris Xe MAX`) and excluded AMD APU integrated graphics (`Radeon 680M/780M/890M`, `Vega N`, etc.).
- **Estimated system power display**: Prefixed estimated AC system draw (`CPU + GPU + Offset`) with `~` while keeping exact battery discharge measurements unprefixed.
- **Overlay live preview persistence**: Isolated Settings visual preview from background polling updates so live toggles (including CPU/GPU breakdown) stay visible until saved or cancelled.
- **Concurrent `config.json` safety**: Added `ConfigService.Update(...)` to re-read the latest valid `config.json` from disk before saving UI changes so prior manual edits are preserved across overlay drag, tray actions, and Settings saves.
- **Portable autostart upgrades**: `StartupService` now detects, disables, and migrates active same-directory portable tasks (including legacy v1.1 `WattPulse` tasks pointing to a deleted executable) across version updates, and never reports a deleted binary as active startup.
- **Responsive Sensor Diagnostics**: Moved hardware diagnostics collection off the WPF UI thread (`Task.Run`).
- **Installer process stop**: Scoped `WattPulse.iss` process termination strictly to `{app}\WattPulse.exe` instead of killing unrelated portable copies.
- **WPF test isolation**: Extracted shared XAML styles into `Resources/AppStyles.xaml` and isolated UI tests in a dedicated `WpfTestHost` (`Application` subclass with empty `OnStartup`) so tests never invoke `App.OnStartup`.

## [1.2.0] - 2026-12-31

### Added
- Synchronized smoothing window for CPU, GPU, and battery readings on external AC/PD power.
- `BatteryTrend`: 60-second linear regression over remaining battery energy (`mWh`) with reversal reset to catch inverted controller signs and detect hidden discharge when the EC reports `0 W`.
- `OffsetCalibration`: steady-load median `BaseSystemOffset` calibration requiring 15–20 seconds of stable battery load.
- `BatteryTelemetry`: multi-pack aggregation with capacity-weighted wear and filtering for `BATTERY_CAPACITY_RELATIVE` and non-system battery devices.
- `HotkeyRegistration`: reserve-before-release global hotkey updates so conflicts never drop the active shortcut.
- `AppLog`: bounded diagnostic log written to `%LocalAppData%\WattPulse\WattPulse.log`.
- `ConfirmDialog`: dark Windows 11 confirmation modal for unsaved Settings changes.
- Remaining battery runtime (`ETA`) display during normal battery operation (not only on AC drain alerts).
- Live visual preview in Settings (overlay size, opacity, CPU/GPU breakdown) without closing on **Save**.
- Custom dark cyan opacity slider and crisp vector tray logo rendering (`DrawingImage`).
- Smooth Precision Touchpad scrolling in Settings and Sensor Diagnostics.
- Expanded automated test suite from 31 to 80 xUnit tests.

### Changed
- Unavailable CPU, GPU, or battery sensors now display `—` instead of silently falling back to `0 W`.
- Failed hardware package updates invalidate stale readings; sensors are re-evaluated on every poll.
- Per-directory COM Task Scheduler autostart prevents portable and installed builds from overwriting each other's startup entries.
- Settings save now merges concurrent tray edits instead of overwriting them, and corrupted `config.json` files are backed up as `.invalid` before restoring defaults.
- Streamlined Sensor Diagnostics footer (removed redundant `Open config.json` button) and clean whole-number watt formatting (`~58 W`, `38 W`, `+20 W`, `-12 W`).

### Fixed
- Fixed overlay position shifting on startup across mixed-DPI and multi-monitor setups.
- Fixed delayed discharge-to-charge transitions where battery direction remained inverted after heavy load ended.
- Fixed stale discharge history carrying over after power source switches, sampling gaps, or sleep/resume (`WM_POWERBROADCAST`).

## [1.1.0] - 2026-12-31

### Added
- Direct Win32 kernel battery telemetry (`IOCTL_BATTERY_QUERY_STATUS`) reading `BATTERY_STATUS.PowerState` flags to eliminate inverted charging/discharging signs on ASUS and similar controllers.
- Modern Windows 11 native Win32 system tray integration (`Shell_NotifyIconW`, zero `System.Windows.Forms` overhead) with dark WPF tray flyout, live mini-dashboard, quick PD presets (`65W / 100W / 120W`), and instant Ukrainian / English localization.
- Customizable global hotkey recorder, multi-resolution application icons (`16–256 px`), RAM optimizations (`ValuesTimeWindow = TimeSpan.Zero`, Workstation GC), and Sensor Diagnostics window.
- Release pipeline (`scripts/build-release.ps1`) producing a bilingual EN/UK Inno Setup 6 installer, self-contained single-file portable executable, and `SHA256SUMS.txt`.

## [1.0.0] - 2026-12-29

### Added
- Initial `.NET 10` WPF implementation of WattPulse with `LibreHardwareMonitorLib 0.9.6`, elevated `app.manifest`, click-through borderless gaming overlay (`Alt` drag + `Alt+W` toggle), sustained battery-drain alert, `config.json` hot reload, Task Scheduler autostart, and core unit tests.

[1.2.2]: https://github.com/viktor-ishchyshyn/WattPulse/compare/v1.2.1...v1.2.2
[1.2.1]: https://github.com/viktor-ishchyshyn/WattPulse/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/viktor-ishchyshyn/WattPulse/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/viktor-ishchyshyn/WattPulse/compare/8735907...v1.1.0
[1.0.0]: https://github.com/viktor-ishchyshyn/WattPulse/commit/8735907
