# CodexStatusbar

[![declauded](https://raw.githubusercontent.com/delip/declauded/main/declauded.svg)](https://github.com/delip/declauded)

[English](README.md) · **简体中文**

面向 Windows Codex Desktop 的会话状态栏。在会话标题旁查看响应速度、Token 用量、缓存命中率、上下文占用和账号剩余额度。

[下载 Windows x64 安装包](https://github.com/duoxini/codex-statusbar/releases/latest) · [从源码构建](#从源码构建)

![新版 TPS 概览，显示最新速度、填充阶梯趋势、样本平均、峰值和首 Token 延迟](docs/images/tps-overview.png)

*截图为 `main` 上的新版 TPS 概览，使用示例数据。下载版的版本和功能以对应的 Release 说明为准。*

## 可以看到什么

- **响应速度**。悬停 TPS 查看最新采样和填充阶梯趋势。平均速度与峰值按最近 10 分钟内采集到的样本计算。最新速度样本所在轮有对应记录时，显示首 Token 延迟。
- **10 分钟历史**。从速度卡切到时间轴，按采样时间查看具体读数。较长的采样间隔会留空。
- **Token 和缓存**。悬停用量指标，查看精确的输入、输出、缓存读取、未缓存输入和缓存命中率。
- **上下文与额度**。查看当前会话的上下文占用，以及可读取的账号剩余额度和重置时间。
- **窄窗口与子代理**。标题栏空间变窄时缩短指标，空间只够图标时仍可从图标进入详情。子代理有各自的速率和历史。

TPS 是根据实际测得的输出耗时和官方 Token 计数计算的近似响应吞吐。缺少数据时，相应位置留空或显示暂无数据。

## 安装与升级

1. 打开 [CodexStatusbar 最新 Release](https://github.com/duoxini/codex-statusbar/releases/latest)，下载 **CodexStatusbar-Setup.exe**。
2. 在 Windows x64 上运行安装程序，再打开 Codex Desktop。安装针对当前 Windows 用户。
3. 升级时直接运行新版安装程序，现有设置和开机启动偏好会保留。

在任务栏通知区域的托盘菜单里，可以调整外观和开机启动。状态栏以独立进程配合 Codex Desktop 运行。

## 从源码构建

在装有 .NET 10 SDK 的 Windows x64 上，用 PowerShell 7 运行构建脚本。

```powershell
pwsh -File build.ps1
```

脚本会运行自测，并生成包含运行时的 `dist\CodexStatusbar.exe`。下面的命令会打开示例窗口，可体验 TPS 悬停卡。

```powershell
.\dist\CodexStatusbar.exe --tps-hover-interaction
```

## 致谢与许可

本项目基于 [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar) 演进，保留早期 [codex-token-overlay](https://github.com/soleillevant0125/codex-token-overlay) 的来源和许可。TPS 概览的设计参考了 [Antigrative Dashboard](https://github.com/ATtacK030130/antigrative-dashboard)。

本分支中由 duoxini 有权授权的原创新增和修改部分采用 [MIT + NO CLAUDE（MITNC-1.0）](LICENSE)。第 2 条排除 Anthropic 等主体，保留独立用户自行选择工具的权利。上游代码继续适用 MIT。原始组件的许可和素材权属见 [原始覆盖层许可证](LICENSE-codex-token-overlay) 与 [第三方声明](THIRD-PARTY-NOTICES.md)。
