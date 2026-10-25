# CodexStatusbar

[English](README.md) · **简体中文** · **v1.0.17**

**适用于 Windows Codex Desktop 的伴侣状态栏** · 本 fork：[duoxini/codex-statusbar](https://github.com/duoxini/codex-statusbar) · 衍生自：[dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar) · MIT

![状态栏显示在 Codex 顶部标题区域](docs/images/header-statusbar.png)

本 fork 根据新版 Codex Desktop 布局调整了上游状态栏。默认显示在顶部标签/标题区域的空余位置，并读取 Codex 本地会话与账户数据，显示对话吞吐速度、累计 token、缓存命中率和账户额度。它是独立伴侣进程，不会修改或注入 Codex。

## 本 fork 的功能

- **默认停靠在顶部标题栏**，并按可用宽度切换紧凑布局；宽度恢复后重新展开指标，减少遮挡原生按钮。
- **输入框内显示功能 Bug 较多，请酌情使用。** 可通过托盘切换；推荐使用默认顶部位置。
- **悬停查看独立子代理列表**，头像按 Desktop ID 固定。近似响应吞吐量带有 `~` 标记；它使用观测到的输出时间和官方响应 token 数计算，不代表模型解码速度。
- **明确指标定义：**累计 token 为输入加输出（缓存输入已包含在输入中）；缓存命中率为缓存输入除以输入；额度表示账户剩余比例。缺少或未经验证的数据会显示为不可用，不会猜测填充。
- **展开更多会话信息：**在空间允许时显示输入、输出、缓存 token，以及上下文已用/容量和占比，便于区分累计消耗与当前上下文占用。
- 提供当前用户安装程序、托盘控制、登录启动任务，以及用于检查启动注册和运行状态的命令。

![悬停显示子代理面板](docs/images/agent-popup.png)

登录计划任务会为当前用户启动已安装程序。托盘菜单可控制开机启动和位置。也可以通过以下参数检查或控制运行状态：

```powershell
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --startup-status
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --runtime-status
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --stop
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --restart
```

![托盘菜单](docs/images/tray-menu.png)

## 安装

从源码构建后，可直接运行 `dist\CodexStatusbar.exe`，或运行根目录的 `install.bat` 安装。若使用本地打包生成的 Windows x64 ZIP，请先解压，再运行其中的 `install.bat`。安装仅针对当前用户，无需管理员权限，也无需另装 .NET 运行时。卸载请运行 `install.bat -Mode Uninstall`。

## 从源码构建

需要 Windows x64、PowerShell 7（`pwsh`）、.NET 10 SDK；运行 fixture 检查还需要 Python。

```powershell
pwsh -File build.ps1
```

构建会运行应用自检和 fixture 断言，然后将自包含可执行文件生成到 `dist\CodexStatusbar.exe`。创建安装 ZIP 包：

```powershell
pwsh -File package-stable.ps1
```

ZIP 会生成在 `dist\`。打包不会上传或发布 GitHub Release。

## 验收状态与限制

真实 Windows 重启/自启验收仍为**待完成**。项目尚未证明在所有 Codex 窗口切换情形下都完全稳定。可选输入框位置存在已知显示问题，建议使用默认顶部位置。

## 归属与许可

本 fork 衍生自 [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar)，上游保留了原始 `codex-token-overlay` 的 MIT 归属。详情见 `THIRD-PARTY-NOTICES.md`、`LICENSE` 和 `LICENSE-codex-token-overlay`。Codex Desktop 头像资源保留其上游所有权和声明，本 fork 不主张拥有这些资源。本项目并非由 OpenAI 开发、认可或支持。
