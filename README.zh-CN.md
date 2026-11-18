# CodexStatusbar

[English](README.md) · **简体中文** · **v1.0.19**

**适用于 Windows Codex Desktop 的伴侣状态栏** · 本 fork：[duoxini/codex-statusbar](https://github.com/duoxini/codex-statusbar) · 衍生自：[dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar) · MIT

![状态栏显示在 Codex 顶部标题区域](docs/images/header-statusbar.png)

CodexStatusbar 是独立运行的伴侣程序。它读取 Codex 本地会话与账户数据，在顶部聊天标签或标题旁显示对话吞吐速度、累计 token、缓存命中率和账户剩余额度。

## 本 fork 的功能

- **随顶部空间调整显示。** 侧栏开合时，按聊天工具栏的可用宽度展开或精简指标。旧版选用输入框显示的用户，升级后会回到顶部。
- **新版托盘菜单和图标。** 菜单跟随 Windows 浅色或深色外观，通知区使用紫色脉冲图标。
- **悬停查看独立子代理列表**，头像按 Desktop ID 固定。近似响应吞吐量带有 `~` 标记；它使用观测到的输出时间和官方响应 token 数计算，不代表模型解码速度。
- **明确指标定义：**累计 token 为输入加输出（缓存输入已包含在输入中）；缓存命中率为缓存输入除以输入；额度表示账户剩余比例。缺少或未经验证的数据会显示为不可用，不会猜测填充。
- **展开更多会话信息：**在空间允许时显示输入、输出、缓存 token，以及上下文已用/容量和占比，便于区分累计消耗与当前上下文占用。
- 提供当前用户安装程序、托盘控制、登录启动任务，以及用于检查启动注册和运行状态的命令。

![悬停显示子代理面板](docs/images/agent-popup.png)

启用开机启动后，登录计划任务会为当前用户启动状态栏。托盘菜单可控制开机启动、外观和显示指标。已安装的程序也支持以下命令。

```powershell
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --startup-status
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --runtime-status
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --stop
& "$env:LOCALAPPDATA\Programs\CodexStatusbar\CodexStatusbar.exe" --restart
```

## 安装

在 Windows 10 或 11 x64 上，从 [v1.0.19 发布页](https://github.com/duoxini/codex-statusbar/releases/tag/v1.0.19) 下载并运行 [CodexStatusbar-Setup.exe](https://github.com/duoxini/codex-statusbar/releases/download/v1.0.19/CodexStatusbar-Setup.exe)。安装仅针对当前用户，无需管理员权限或另装 .NET。

升级时运行新版 Setup 覆盖安装，原有设置和开机启动选择会保留。卸载可在 Windows **设置 → 应用**中选择 **CodexStatusbar**，设置会保留下来供以后安装使用。

如需校验下载文件，把下面命令的结果与同一发布页的 `SHA256.txt` 对照。

```powershell
Get-FileHash .\CodexStatusbar-Setup.exe -Algorithm SHA256
```

## 从源码构建

在 Windows x64 上使用 PowerShell 7（`pwsh`）和 .NET 10 SDK 构建。测试数据检查需要 Python。

```powershell
pwsh -File build.ps1
```

构建会运行应用自检和测试数据检查，然后生成自包含的 `dist\CodexStatusbar.exe`。

安装 Inno Setup 7.1 后，把编译器路径传给打包脚本。

```powershell
pwsh -File build-setup.ps1 -CompilerPath 'C:\Path\To\ISCC.exe'
```

脚本会将 `CodexStatusbar-Setup.exe` 和 `SHA256.txt` 写入 `dist\`。

## 验收状态与限制

安装、升级和卸载的核验结果见 [v1.0.19 验收记录](docs/STABLE_1.0.19_ACCEPTANCE.md)。实际 Windows 重启后的登录自启验收仍为**待完成**。

## 归属与许可

本 fork 衍生自 [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar)，上游保留了原始 `codex-token-overlay` 的 MIT 归属。详情见 `THIRD-PARTY-NOTICES.md`、`LICENSE` 和 `LICENSE-codex-token-overlay`。Codex Desktop 头像资源保留其上游所有权和声明，本 fork 不主张拥有这些资源。本项目并非由 OpenAI 开发、认可或支持。
