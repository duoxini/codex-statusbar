# CodexStatusbar 1.0.20 acceptance

## Build and checks

- The self-contained Windows x64 executable passed 1,117 application self-tests and all fixture expectations. The positioning probe passed 48 checks.
- The TPS popup passed 28 checks, including view switching, non-activation, missing samples, and first-token timing. The renderer produced 36 overview and history previews.
- Windows PowerShell 5.1 passed seven installer readiness checks and four startup preference checks. Inno Setup 7.1.1 built the installer.

## In-place upgrade on Windows 11 x64

The final Setup executable upgraded a current-user installation running a local 1.0.19 build to 1.0.20 on November 23, 2026.

- The settings file matched byte for byte, verified by matching SHA-256 checksums before and after the upgrade.
- The enabled logon task kept its executable path and launch arguments and started the new process.
- The installed executable matched the built binary. Windows Apps registered version 1.0.20, and the running status bar attached to the same Codex Desktop process.
- Setup backed up the previous executable and settings. The installed license and third-party notice files matched the source copies.

The release checksum covers `CodexStatusbar-Setup.exe`.
