# Third-party notices

ForestRoute is licensed under GPL-3.0-only (see [`LICENSE`](LICENSE)). This file lists the third-party software used and how its licence relates to the GPL.

## macOS app (`mac/`)

No third-party code. The app uses Apple system frameworks only (SwiftUI, AppKit, Foundation, Swift Testing for tests). It shells out to the system tools `hdiutil` (Vault beta) and others that ship with macOS.

## Windows app (`windows/`)

| Component | Licence | Notes | GPL-3.0 compatibility |
| --- | --- | --- | --- |
| LibreHardwareMonitorLib 0.9.6 | MPL-2.0 | Unmodified, separate DLL. Source: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor | Compatible (MPL-2.0 section 3.3 secondary-licence provision) |
| DiskInfoToolkit 1.1.2, RAMSPDToolkit-NDD 1.4.2, BlackSharp.Core 1.0.7 | MPL-2.0 | LibreHardwareMonitorLib dependencies, unmodified | Compatible |
| PawnIO.Modules 0.2.2 (bytecode embedded in LibreHardwareMonitorLib) | LGPL-2.1-or-later | Modules only, **not** the PawnIO kernel driver. Source: `windows/documents/third-party-sources/PawnIO.Modules-0.2.2.zip` | Compatible (LGPL-2.1-or-later may be used under LGPL-3.0, which is GPL-3.0 compatible) |
| HidSharp 2.6.4 | Apache-2.0 | | Compatible with GPL-3.0 (not with GPL-2.0-only) |
| System.Management, System.CodeDom, System.IO.Ports, System.IO.FileSystem.AccessControl, .NET runtime | MIT | | Compatible |
| Mono.Posix.NETStandard 1.0.0 | MIT | | Compatible |
| Microsoft.WindowsAppSDK 2.7.0 and Windows SDK build tools | MIT / Microsoft licence terms | Self-contained runtime ships with the installer | Treated as a system/runtime component |
| **QuestPDF 2026.9.2** | **QuestPDF Community License v3.0** | Used for PDF report export. Source-available, **not** OSI-approved. Free for open-source projects under an OSI licence, individuals and small businesses. See https://www.questpdf.com/license/ | **Not GPL-compatible as a licence**, but covered by the copyright holder's GPL-3.0 section 7 additional permission. See [`LICENSE-EXCEPTION`](LICENSE-EXCEPTION) and the note below. |
| xunit, Microsoft.NET.Test.Sdk (tests only) | Apache-2.0 / MIT | Not shipped | Compatible |

Full licence texts and upstream notices for the hardware-monitoring libraries are in [`windows/documents/third-party-licenses/`](windows/documents/third-party-licenses) and [`windows/documents/THIRD-PARTY-NOTICES.md`](windows/documents/THIRD-PARTY-NOTICES.md).

### QuestPDF note

The QuestPDF Community License allows redistribution of QuestPDF only as a compiled component of your application, and it is not a free-software licence, so it is not formally compatible with the GPL's "no further restrictions" rule for combined binaries. This repository contains no QuestPDF code, only a package reference. If you redistribute a built Windows binary you must comply with both licences. The copyright holder, Sam Smyth, has granted a GPL-3.0 section 7 additional permission allowing ForestRoute to be combined and distributed with QuestPDF under QuestPDF's own licence. The full text is in [`LICENSE-EXCEPTION`](../LICENSE-EXCEPTION) at the repository root (link: [`LICENSE-EXCEPTION`](LICENSE-EXCEPTION)). Contributions that switch PDF export to a GPL-compatible library remain welcome.
