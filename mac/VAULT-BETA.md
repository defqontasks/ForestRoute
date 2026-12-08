# ForestRoute Vault beta

Vault uses macOS encrypted APFS sparse bundles. A fresh random 256-bit image passphrase is encrypted twice in `vault-keys.json` within the bundle: once by a PBKDF2-HMAC-SHA256-derived password key and once by a recovery-key-derived key, using AES-GCM. No password, recovery key, or plaintext image passphrase is persisted by ForestRoute.

This is beta software. A mounted vault is visible to the user and other apps, so use backups and consider Time Machine, Spotlight, APFS snapshots, and other copies of mounted data when assessing privacy.
