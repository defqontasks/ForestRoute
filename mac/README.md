# ForestRoute for macOS

SwiftUI app, built with Swift Package Manager. macOS 14 or later, Apple silicon. No third-party dependencies.

```sh
swift build -c release
Scripts/swift-test.sh      # unit tests (Swift Testing; works with Command Line Tools only)
Scripts/make-dmg.sh        # ad-hoc signed DMG in dist/ (set NOTARY_PROFILE / SIGN_IDENTITY to notarise)
```

Layout: `Sources/App` (entry point), `Sources/Shell` (window, sidebar, theme), `Sources/Core` (models and helpers), `Sources/Engine` (scanners and collectors), `Sources/Modules/<Name>` (one folder per sidebar section), `Tests/CoreTests`.

Licensed under GPL-3.0-only WITH additional permission for QuestPDF, see the top-level `LICENSE` and `LICENSE-EXCEPTION`.

## Vault beta

This branch (`vault-beta`, version 1.2.026-beta) adds the encrypted **Vault** section. See [`VAULT-BETA.md`](VAULT-BETA.md). It is beta software: keep independent backups. Losing both the vault password and the recovery key permanently loses access, and ForestRoute cannot recover it.
