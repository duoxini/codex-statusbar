# CodexStatusbar

[![declauded](https://raw.githubusercontent.com/delip/declauded/main/declauded.svg)](https://github.com/delip/declauded)

**English** · [简体中文](README.zh-CN.md)

A Windows status bar for Codex Desktop. See response speed, token usage, cache hits, context occupancy, and remaining account limits next to the conversation title.

[Download for Windows x64](https://github.com/duoxini/codex-statusbar/releases/latest) · [Build from source](#build-from-source)

![TPS overview with the latest speed, a filled staircase trend, sample mean, peak, and first-token latency](docs/images/tps-overview.png)

*TPS overview from `main`, shown with sample data. See the release notes for the version and features in the downloadable installer.*

## What you can see

- **Response speed.** Hover over TPS for the latest measured rate and a filled staircase of recent samples. The average and peak use the available samples from the past 10 minutes. First-token latency is shown when a measurement belongs to the same turn as the latest speed sample.
- **10-minute history.** Open the history view from the speed card to inspect individual samples by time. Long gaps between samples are left blank.
- **Token usage and cache.** Hover over a usage metric for exact input and output counts, cache reads, uncached input, and cache hit rate.
- **Context and account limits.** See the current conversation's context occupancy and the account's remaining limits and reset times when available.
- **Responsive layout.** The title-bar strip condenses as space narrows and keeps hover targets for the core metrics when it has room for icons. Child agents have their own measured speeds and history.

TPS is approximate response throughput based on measured output time and official token counts. Unknown values are left blank or marked unavailable.

## Install or upgrade

1. Open the [latest CodexStatusbar Release](https://github.com/duoxini/codex-statusbar/releases/latest) and download **CodexStatusbar-Setup.exe**.
2. Run Setup on Windows x64 and open Codex Desktop. CodexStatusbar installs for the current user.
3. For an upgrade, run the new Setup over the existing installation to keep your settings and startup preference.

The notification-area menu controls appearance and start with Windows. The installed status bar runs as a separate process alongside Codex Desktop.

## Build from source

Run the build script in PowerShell 7 on Windows x64 with the .NET 10 SDK installed.

```powershell
pwsh -File build.ps1
```

The script runs the self-tests and writes a self-contained `dist\CodexStatusbar.exe`. The following command opens a standalone preview of the speed card with sample data.

```powershell
.\dist\CodexStatusbar.exe --tps-hover-interaction
```

## Acknowledgements and license

This project builds on [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar) and retains attribution to [codex-token-overlay](https://github.com/soleillevant0125/codex-token-overlay). The TPS overview takes design inspiration from [Antigrative Dashboard](https://github.com/ATtacK030130/antigrative-dashboard).

Original contributions controlled by duoxini are licensed under [MIT + NO CLAUDE (MITNC-1.0)](LICENSE). Section 2 excludes Anthropic and preserves independent users’ choice of tools. Upstream code remains under MIT. See the [original overlay license](LICENSE-codex-token-overlay) and [third-party notices](THIRD-PARTY-NOTICES.md) for the relevant attributions and asset rights.
