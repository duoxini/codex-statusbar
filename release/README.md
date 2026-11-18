# CodexStatusbar — Windows x64 package

This package comes from the [`duoxini/codex-statusbar`](https://github.com/duoxini/codex-statusbar) fork of [`dongyue-19/codex-statusbar`](https://github.com/dongyue-19/codex-statusbar). It displays session metrics beside the Codex Desktop chat title. Upgrading from input-box display moves the strip to the top header.

## Install

Download [CodexStatusbar-Setup.exe](https://github.com/duoxini/codex-statusbar/releases/download/v1.0.19/CodexStatusbar-Setup.exe) and `SHA256.txt` from the [release page](https://github.com/duoxini/codex-statusbar/releases/tag/v1.0.19). Run Setup on Windows 10 or 11 x64. It installs to `%LOCALAPPDATA%\Programs\CodexStatusbar` for the current user, without administrator elevation or a separate .NET runtime.

Run the new Setup over the existing installation to upgrade. Setup preserves user settings and the current startup preference. Uninstall **CodexStatusbar** from Windows **Settings → Apps**. Settings stay in `%LOCALAPPDATA%\CodexStatusbar` for a future reinstall.

If you built the legacy ZIP package, extract it and use `install.bat` to install or `install.bat -Mode Uninstall` to uninstall. The [project README](../README.md) describes the source build.

## 安装与升级

在 Windows 10 或 11 x64 上，从 [发布页](https://github.com/duoxini/codex-statusbar/releases/tag/v1.0.19) 下载并运行 `CodexStatusbar-Setup.exe`。程序安装到当前用户的 `%LOCALAPPDATA%\Programs\CodexStatusbar`，无需管理员权限或另装 .NET。

升级时运行新版 Setup 覆盖安装，原有设置和开机启动选择会保留。旧版输入框显示设置会迁移到顶部。卸载入口位于 Windows **设置 → 应用**，用户设置保留在 `%LOCALAPPDATA%\CodexStatusbar`。源代码构建及许可详见 [项目 README](../README.zh-CN.md)。

## Attribution

The project retains the upstream MIT attribution. See `LICENSE`, `LICENSE-codex-token-overlay`, and `THIRD-PARTY-NOTICES.md` for code and asset credits.
