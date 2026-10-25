# CodexStatusbar — Windows x64 package

This package is built from the [`duoxini/codex-statusbar`](https://github.com/duoxini/codex-statusbar) fork of [`dongyue-19/codex-statusbar`](https://github.com/dongyue-19/codex-statusbar). It places a read-only metrics strip in the Codex Desktop top header by default. Input-box display has many bugs; use it at your discretion. The default top-header position is recommended.

**输入框内显示功能 Bug 较多，请酌情使用；推荐默认顶部显示。**

## Install

1. Extract the downloaded ZIP to a folder you can keep.
2. Run `install.bat` to install for the current Windows user. No administrator elevation or separate .NET runtime is required.
3. Use the tray menu to change position or startup behavior.

To uninstall, run `install.bat -Mode Uninstall`. User settings and installer backups are preserved.

The app starts through a per-user Windows logon task. Tray controls can disable startup. `--startup-status` reports the startup registration; `--runtime-status` reports the running process and UI heartbeat.

## Build from source

On Windows x64 with PowerShell 7, .NET 10 SDK, and Python, run `pwsh -File build.ps1` from the repository root. This runs self-checks and fixture expectations, then publishes `dist\CodexStatusbar.exe`. Run `pwsh -File package-stable.ps1` to assemble the ZIP package locally.

Package creation writes the ZIP to `dist/`; it does not upload a GitHub Release.

## Acceptance

Windows reboot/autostart acceptance is pending. Do not treat the build as a claim of complete stability across all Codex window transitions.

## Attribution

This fork derives from `dongyue-19/codex-statusbar` and retains upstream MIT attribution. See `LICENSE`, `LICENSE-codex-token-overlay`, and `THIRD-PARTY-NOTICES.md`. Included Codex Desktop avatar resources retain their upstream ownership and notices; this project does not claim ownership of them. Not developed, endorsed, or supported by OpenAI.
