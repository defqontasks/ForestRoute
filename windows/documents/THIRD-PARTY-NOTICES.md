# ForestRoute — temperature monitoring third-party notices

ForestRoute 1.1.1 uses the following unmodified libraries. This document ships
as `THIRD-PARTY-NOTICES.txt`, with full licence texts in `third-party-licenses/`.
The existing installer's recursive publish-payload rule includes these files.
The temperature feature bundles no kernel driver, performs no online licence
verification, and never automatically downloads anything.

| Component / version | Licence | Project / purpose |
| --- | --- | --- |
| LibreHardwareMonitorLib 0.9.6 | MPL-2.0; embedded module notice below | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor — local hardware readings |
| HidSharp 2.6.4 | Apache-2.0 | https://software.seekye.com/hidsharp — local USB/HID and serial devices; copyright 2010–2025 James F. Bellinger |
| DiskInfoToolkit 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit — local storage access; copyright Florian K. |
| RAMSPDToolkit-NDD 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit — LHM dependency, no-driver-download variant; copyright Florian K. Memory monitoring is disabled. |
| BlackSharp.Core 1.0.7 | MPL-2.0 | https://github.com/Blacktempel/BlackSharp — toolkit utilities; copyright 2025 Florian K. |
| Mono.Posix.NETStandard 1.0.0, including MonoPosixHelper where supplied for the RID | MIT; upstream notices retained | https://github.com/mono/mono — Unix interop dependency, not used for Windows sensor collection; copyright Microsoft, Novell and contributors |
| System.IO.Ports 10.0.3 | MIT | https://github.com/dotnet/runtime — local serial I/O |
| System.Management 10.0.2 | MIT | https://github.com/dotnet/runtime — local WMI |
| System.CodeDom 10.0.2 | MIT | https://github.com/dotnet/runtime — System.Management dependency |
| System.IO.FileSystem.AccessControl (package reference 5.0.0, supplied by the .NET 10 self-contained runtime) | MIT | https://github.com/dotnet/runtime — filesystem access-control APIs |
| PawnIO.Modules 0.2.2, bytecode embedded in LHM | LGPL-2.1-or-later | https://github.com/namazso/PawnIO.Modules — bytecode modules, **not** the optional PawnIO kernel driver |

`runtime.native.System.IO.Ports` 10.0.3 is an MIT dependency selection package;
its Linux/macOS native assets are not Windows publish payloads.
System.Security.AccessControl and System.Security.Principal.Windows resolve to
the included .NET runtime, not additional 5.0.0 package binaries.
Microsoft components retain their copyright and third-party notices. These
notices cover the temperature additions; pre-existing components, including
QuestPDF and WindowsAppSDK, retain their own licences and eligibility requirements.

## Source availability and recipient rights

The MPL-covered components are unmodified. Their source is available under
MPL-2.0 at these exact revisions (also obtainable with GitHub's Download ZIP):

- LibreHardwareMonitor: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701
- DiskInfoToolkit: https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea
- RAMSPDToolkit: https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce
- BlackSharp: https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0

MPL-2.0 permits these libraries to form part of a proprietary larger work.
ForestRoute's terms do not restrict recipients' rights to these sources or
their modifications under the applicable licences. Keep these notices and
source references when redistributing. Changed MPL files must remain available
under MPL-2.0. See `third-party-licenses/MPL-2.0.txt` for the complete licence.

All twelve LHM embedded module files were compared by SHA-256 with the official
PawnIO.Modules **0.2.2** release and match exactly. LHM's resource README still
mentions 0.1.6; the binary comparison establishes the actual source version.
Complete corresponding module source and build scripts accompany this distribution
in `third-party-sources/PawnIO.Modules-0.2.2.zip`:
https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.2 . The LGPL text is in
`third-party-licenses/PawnIO.Modules-LGPL-2.1.txt`. LHM's original notices are
preserved in `LibreHardwareMonitor-NOTICES.txt`, including the upstream
Aga.Controls BSD notice (that GUI component is not shipped here).

The hardware library is a separate replaceable DLL, not statically merged into
ForestRoute. Recipients may modify these library components for their own use
and reverse engineer the work to debug those modifications as permitted by
LGPL-2.1. No ForestRoute condition forbids those rights. The LHM source above
includes the resource integration and build files needed to rebuild the library
with module replacements. ForestRoute does not install PawnIO, extract a kernel
driver, enforce a library signature, or contact the module project.

## Offline temperature collection

Temperature reads use local hardware handles, PDH, local WMI namespaces and
the local registry. LHM's network, memory, battery, PSU and power-monitor groups
are disabled. The standalone LHM application's web server, updater and report
upload features are not included in LibreHardwareMonitorLib. Network/socket
types in framework or Unix interop libraries are not, by themselves, outbound
calls. Temperature collection does not invoke them. URLs here are references
for readers; ForestRoute never opens or downloads them automatically.

None of the reviewed temperature dependencies requires signing, payment,
publishing ForestRoute's own source, or online operation for this unmodified
library use, provided the included notices, source availability and recipient
rights are preserved. The libraries are supplied without warranty under their
respective licences.
