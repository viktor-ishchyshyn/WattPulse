# Changelog

All notable changes to **WattPulse** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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

[1.2.0]: https://github.com/viktor-ishchyshyn/WattPulse/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/viktor-ishchyshyn/WattPulse/compare/8735907...v1.1.0
[1.0.0]: https://github.com/viktor-ishchyshyn/WattPulse/commit/8735907
