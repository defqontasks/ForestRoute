# ForestRoute

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![QuestPDF exception](https://img.shields.io/badge/exception-QuestPDF%20additional%20permission-blue.svg)](LICENSE-EXCEPTION)
![Platforms: macOS | Windows](https://img.shields.io/badge/platforms-macOS%20%7C%20Windows-lightgrey)
![100% offline](https://img.shields.io/badge/network-100%25%20offline-brightgreen)

**ForestRoute is a free, open-source disk analyser and system toolkit for macOS and Windows.**
Scan a drive, see exactly where the space went, clean it up safely, and keep an eye on your machine's health, all without an account, telemetry or any network access.

Built by [Sam Smyth](https://github.com/defqontasks) / Vandata Studio. Licensed under **GPL-3.0-only WITH additional permission** (see [`LICENSE-EXCEPTION`](LICENSE-EXCEPTION)).

> **100% offline.** ForestRoute never phones home, never uploads scan data and never downloads anything. Everything runs locally on your machine.

## Repository layout

| Folder | What it is | Current version |
| --- | --- | --- |
| [`mac/`](mac) | Native macOS app: SwiftUI, Swift Package Manager, Apple frameworks only (macOS 14+) | 1.2.025 |
| [`windows/`](windows) | Native Windows app: WinUI 3 on .NET 10 (Windows 10 21H2 / build 19044 or later, x64 and ARM64) | 1.1.1 |

Branches:

- `main` has the stable Mac 1.2.025 and Windows 1.1.1 source.
- `vault-beta` adds the **encrypted Vault** (Mac only, 1.2.026-beta). It is beta software. Keep backups of anything important.

Prebuilt, **unsigned** installers are on the [Releases](../../releases) page, each with a SHA-256 checksum.

## Features

Every section has a **Basic** view for quick answers and an **Advanced** view for the detail. A permission gate (Full Disk Access on macOS, administrator access on Windows) explains why the access is needed before it is requested, and a setting lets you ignore cloud-storage folders (iCloud Drive, OneDrive, and so on).

- **Disk Cleaner**: a fast disk scanner with a tree sidebar and treemap/sunburst visual maps. It finds the largest files, old files, duplicates and leftovers from uninstalled apps, groups by file type, offers quick cleanups, exports reports, and compares two saved scans (Scan Compare). Every delete has a risk rating so system and personal files are protected.
- **System Health**: live CPU, memory, disk and network readings plus a process list. **Windows** also has hardware temperatures (CPU, GPU, storage, board/system) with min/max, a short history graph, and fans and voltages where the hardware reports them. Unavailable sensors are shown as "Not available" and are never estimated.
- **Startup & Apps**: see and manage what launches at login or boot, and the apps installed on the machine.
- **Battery**: charge, health, cycle count and power information. The section hides itself on machines without a battery.
- **Internet Booster**: network adapter and latency information with tuning actions.
- **Privacy**: find and clear caches, recent-item lists and other traces. On Windows this includes emptying the Recycle Bin.
- **Vault (Mac beta, `vault-beta` branch)**: encrypted folders built on macOS encrypted APFS sparse bundles. AES-256 by default (AES-128 optional), a one-time recovery key, auto-lock on idle, sleep or screen lock, and optional Keychain storage that is off by default.

Platform differences follow what each OS exposes: for example the Mac cannot read disk temperatures or per-app energy, and Windows CPU temperatures need the optional [PawnIO](https://pawnio.eu) driver, which you install yourself and which ForestRoute never bundles or installs.

## Building

### macOS

Requirements: macOS 14 or later, the Swift 6 toolchain (Xcode or the Command Line Tools).

```sh
cd mac
swift build -c release          # build
Scripts/swift-test.sh           # run the tests (works with Command Line Tools only)
Scripts/make-dmg.sh             # ad-hoc signed ForestRoute-<version>.dmg in mac/dist/
```

### Windows

Requirements: Windows 10/11, the .NET 10 SDK, and [Inno Setup 6](https://jrsoftware.org/isinfo.php) to build the installer.

```powershell
cd windows
dotnet build ForestRoute.sln -c Release
dotnet test ForestRoute.sln -c Release
Scripts\publish.ps1             # self-contained x64 (+ ARM64) output in windows\publish\
Scripts\make-installer.ps1      # unsigned installers and SHA256SUMS in windows\dist\
```

See [`windows/README.md`](windows/README.md) for details.

## Unsigned builds

The official builds are not code-signed or notarised, so your OS will warn you the first time:

- **macOS**: ad-hoc signed only. Drag ForestRoute to Applications, then double-click **Fix & Open ForestRoute** in the disk image (or right-click it > Open, or run `xattr -dr com.apple.quarantine /Applications/ForestRoute.app`).
- **Windows**: SmartScreen shows "Windows protected your PC". Choose **More info > Run anyway**, or right-click the `.exe` > Properties > **Unblock**. The installer also ships a **Fix & Open ForestRoute** helper. Verify the download against the published SHA-256 first.

Or build it yourself from this source, which needs no trust in a prebuilt binary.

## Licence

ForestRoute is free software under the **GNU General Public License v3.0 only** (SPDX: `GPL-3.0-only`). See [`LICENSE`](LICENSE).
The copyright holder, Sam Smyth, grants an additional permission under GPL-3.0 section 7 that allows ForestRoute to be combined and distributed with **QuestPDF** (used by the Windows PDF export) under QuestPDF's own licence. See [`LICENSE-EXCEPTION`](LICENSE-EXCEPTION).
Third-party components and their licences are listed in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

Copyright (C) 2026 Sam Smyth.
