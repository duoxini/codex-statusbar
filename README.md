# CodexStatusbar

**English** · [简体中文](README.zh-CN.md) · **v1.0.19**

**A Windows companion for Codex Desktop** · fork: [duoxini/codex-statusbar](https://github.com/duoxini/codex-statusbar) · derived from [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar) · MIT

![Statusbar in the Codex title area](docs/images/header-statusbar.png)

CodexStatusbar is a separate companion process that reads Codex's local session and account data. It shows conversation throughput, cumulative tokens, cache hit rate, and remaining account limits beside the chat tab or title.

## What this fork adds

- **Adaptive top-header placement.** Metrics expand or condense with the space available in the chat toolbar as the side panel opens and closes. Upgrading from input-box display moves the strip to the top header.
- **Updated tray menu and icon.** The menu follows the Windows light or dark theme. The notification area uses a purple pulse icon.
- **Independent child-agent rows on hover**, with Desktop ID-seeded avatars. Approximate response throughput is marked `~`; it is based on observed output timing and official response token counts, not a decoder-speed measurement.
- **Clear metric definitions:** total tokens are cumulative input plus output (cached input is already included in input); cache hit rate is cached input divided by input; quota values are remaining account limits. Missing or unverified values stay unavailable rather than being guessed.
- **More conversation detail when space allows:** input, output and cached tokens, plus context used/capacity and percentage, separating cumulative consumption from current context occupancy.
- A per-user installer, tray controls, startup task, and status commands for checking startup registration and the live runtime.

![Child-agent hover panel](docs/images/agent-popup.png)

When start with Windows is enabled, a per-user logon task launches the installed app. The tray menu controls startup, appearance, and visible metrics. The installed executable also accepts these commands.

```powershell
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --startup-status
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --runtime-status
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --stop
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --restart
```

## Install

Download [CodexStatusbar-Setup.exe](https://github.com/duoxini/codex-statusbar/releases/download/v1.0.19/CodexStatusbar-Setup.exe) from the [v1.0.19 release](https://github.com/duoxini/codex-statusbar/releases/tag/v1.0.19) and run it on Windows 10 or 11 x64. The installer runs for the current user without administrator elevation or a separate .NET installation.

For an upgrade, run the new Setup over the existing installation. It preserves your settings and startup preference. Uninstall **CodexStatusbar** from Windows **Settings → Apps**. Your settings remain available for a reinstall.

To verify the download, compare the command output with `SHA256.txt` from the same release.

```powershell
Get-FileHash .\CodexStatusbar-Setup.exe -Algorithm SHA256
```

## Build from source

Build on Windows x64 with PowerShell 7 (`pwsh`) and the .NET 10 SDK. The fixture checks use Python.

```powershell
pwsh -File build.ps1
```

The build runs the application's self-checks and fixture expectations, then writes the self-contained `dist\CodexStatusbar.exe`.

With Inno Setup 7.1 installed, pass its command-line compiler to the packaging script.

```powershell
pwsh -File build-setup.ps1 -CompilerPath 'C:\Path\To\ISCC.exe'
```

The script writes `CodexStatusbar-Setup.exe` and `SHA256.txt` to `dist\`.

## Status and limitations

See the [v1.0.19 acceptance record](docs/STABLE_1.0.19_ACCEPTANCE.md) for the tested installation and upgrade paths. Real Windows reboot and logon-startup acceptance is **pending**.

## Attribution and license

This fork derives from [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar), itself retaining the original `codex-token-overlay` MIT attribution. See `THIRD-PARTY-NOTICES.md`, `LICENSE`, and `LICENSE-codex-token-overlay`. Codex Desktop avatar resources retain their upstream ownership and notices; this fork does not claim ownership of them. This project is not developed, endorsed, or supported by OpenAI.
