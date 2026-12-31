# Third-Party Notices

WattPulse uses or integrates with the following third-party software:

## LibreHardwareMonitorLib
- **Project:** https://github.com/LibreHardwareMonitor/LibreHardwareMonitor
- **License:** Mozilla Public License 2.0 (MPL-2.0) — https://www.mozilla.org/en-US/MPL/2.0/
- **Usage:** Bundled as a NuGet dependency (`LibreHardwareMonitorLib`) to read CPU and GPU power sensors on Windows.

## PawnIO (Optional External Driver)
- **Project:** https://pawnio.eu/
- **Usage:** Not bundled with WattPulse. Optionally installed separately by the user to enable signed kernel-level MSR access for Intel/AMD CPU Package Power readings under `LibreHardwareMonitorLib 0.9.6+`.

## Inno Setup (Build Tool)
- **Project:** https://jrsoftware.org/isinfo.php
- **Usage:** Used at release build time (`installer/WattPulse.iss`) to package the Windows installer.
