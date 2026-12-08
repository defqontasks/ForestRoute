# ForestRoute for Windows

WinUI 3 on .NET 10. Windows 10 21H2 (build 19044) or later, x64 and ARM64.

## Hardware temperatures (1.1.1)

System Health includes a Temperatures card below Drives. Basic shows the hottest
CPU, GPU, storage and board/system reading; Advanced adds per-hardware sensors,
session min/max, three-minute histories, and fans/voltages when reported.
Sampling runs approximately every two seconds only while System Health is open.
History and min/max survive navigation and reset when the app restarts.

LibreHardwareMonitorLib 0.9.6 reads local hardware, with PDH/WMI ACPI thermal zones
and Windows storage reliability counters as fallbacks. Missing/invalid readings
are **Not available**, never estimated. Recognised VMs show an explicit message
and do not open the hardware providers. Some real sensors need administrator
access; the optional restart action uses the existing Cancel-default confirmation
and UAC flow. The manifest remains `asInvoker`. CPU sensors on Intel/AMD may also
need the optional **PawnIO** driver, installed separately by the user. ForestRoute
does not bundle, install or download drivers. Temperature collection is offline.
Native ARM64 skips LHM's x86 CPU instruction provider; GPU, storage, board and
Windows fallbacks remain enabled. ARM64 CPU temperatures are reported unavailable.

The unmodified LHM/toolkit libraries use MPL-2.0; embedded PawnIO bytecode uses
LGPL-2.1, HidSharp uses Apache-2.0, and the other added dependencies use MIT.
See `documents/THIRD-PARTY-NOTICES.md`. Publishing includes these notices,
licence texts and PawnIO module source next to the executable.

## Building

Requirements: the .NET 10 SDK; Inno Setup 6 for the installer.

```powershell
cd windows
dotnet build ForestRoute.sln -c Release
dotnet test ForestRoute.sln -c Release
dotnet build ForestRoute.sln -c Release -p:Platform=ARM64   # ARM64 compile check
```

`VERSION` is the release version used by `Directory.Build.props`, publishing, the installer filename and the installed application.

## Unsigned Windows installer

```powershell
Scripts\publish.ps1 [-SkipArm64]            # self-contained output in publish\<VERSION>\win-x64 and win-arm64
Scripts\make-installer.ps1 [-SkipArm64]     # installers + SHA256SUMS-<VERSION>.txt in dist\
```

The Inno script is `Scripts\Installer\ForestRoute.iss`. It requires Windows 10 21H2 (build 19044), installs per user into `%LOCALAPPDATA%\Programs\ForestRoute` by default (the user can pick another folder; `PrivilegesRequired=lowest` with an all-users option), and includes an uninstaller, Start Menu and desktop shortcuts. A silent install needs `/CURRENTUSER`.

**Signing is not implemented.** Installers and ForestRoute binaries are unsigned; bundled vendor files may carry their own signatures. `Read Me First.txt` is shown by the installer and explains More info > Run anyway and Properties > Unblock. `Fix & Open ForestRoute.cmd` unblocks only files inside the installation, then launches the app. It needs no administrator rights and does not change SmartScreen or Defender settings.

## Licence

GPL-3.0-only WITH additional permission for QuestPDF, see the top-level `LICENSE` and `LICENSE-EXCEPTION`. Third-party notices: `documents/THIRD-PARTY-NOTICES.md` and the top-level `THIRD-PARTY-NOTICES.md`.
