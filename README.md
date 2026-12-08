<h1 align="center">
  <img src="desktop/Violet.png" alt="" width="88" /><br />
  Violet
</h1>

<p align="center"><strong>在 Windows 上运行和管理 Android 与 Linux 虚拟机。</strong></p>

<p align="center">
  <a href="https://github.com/ayr1k/Violet/releases/tag/v1.1.0"><img src="https://img.shields.io/badge/Windows%20x64-1.1.0-7040DB?style=flat-square" alt="Windows x64 · Violet 1.1.0" /></a>
  <a href="https://github.com/ayr1k/VioDroid"><img src="https://img.shields.io/badge/VioDroid-1.1.8-286BE6?style=flat-square" alt="VioDroid 1.1.8" /></a>
</p>

<p align="center">
  <a href="https://github.com/ayr1k/Violet/releases/download/v1.1.0/Violet-1.1.0-setup-x64.exe">下载安装包</a> ·
  <a href="https://github.com/ayr1k/Violet/releases/download/v1.1.0/Violet-1.1.0-windows-x64.zip">下载便携包</a> ·
  <a href="https://github.com/ayr1k/Violet/releases/download/v1.1.0/Violet-1.1.0-run-violet-skill.zip">下载 AI Skill</a> ·
  <a href="USER-GUIDE.md">使用指南</a> ·
  <a href="https://github.com/ayr1k/Violet/releases">版本发布</a>
</p>

## 界面预览

<table>
  <tr><th>镜像中心</th><th>VioDroid 应用列表</th></tr>
  <tr>
    <td width="50%"><a href="docs/images/image-center.png"><img src="docs/images/image-center.png" alt="Violet 镜像中心的 Linux 镜像列表" width="100%" /></a></td>
    <td width="50%"><a href="docs/images/viodroid-page.png"><img src="docs/images/viodroid-page.png" alt="Violet 内的 VioDroid 管理页面" width="100%" /></a></td>
  </tr>
</table>

截图分别来自 0.9.4 与 1.0.0b1 R2 的演示环境。点击可放大。

## 1.1.0 · AI 后台任务

通过本机 MCP 给 AI 一次授权后，可以在聊天里交代任务。Violet 按任务创建一台独立的 Alpine 虚拟机，无窗口启动，运行配置脚本和命令，再回传日志和产物。已提交的任务可以从桌面托盘或「命令台 → AI 任务」查看和取消。接入方法见[连接 Codex 与提交 AI 任务](USER-GUIDE.md#连接-codex-与提交-ai-任务)。

随附 [`run-violet` Skill](skills/run-violet/SKILL.md)，包含 78 项操作的菜单、参数和常用流程。在 Codex 中输入「`$run-violet`，打开 Violet 功能菜单」即可查看。安装包与便携包均在 `examples/run-violet.zip` 提供该 Skill。

## Violet 可以做什么

- **管理多台虚拟机**。创建 Android 或 Linux 实例，在标签页和独立窗口中切换，按实例配置 CPU、内存和磁盘。
- **准备镜像与安装系统**。在镜像中心下载或导入镜像，校验文件完整性。支持自定义 Linux ISO、Live 环境、虚拟光驱和启动设备选择。
- **备份与恢复**。管理虚拟磁盘、快照与便携备份，在系统升级或实验前保存可恢复的状态。
- **使用 Android**。在完整虚拟机里安装 APK、传输文件和配置键鼠映射，也可通过 VioDroid 在 Windows 桌面上单独打开 Android 应用。
- **通过脚本操作实例**。Rust 命令行与本地 MCP 接口可查询实例、管理磁盘并运行授权的客体操作，仓库提供 Python 示例。

Violet 使用 WPF 桌面、Rust 引擎，以及由 Windows 虚拟机监控程序平台加速的 QEMU。

## 安装与开始使用

1. 运行 [Windows x64 安装包](https://github.com/ayr1k/Violet/releases/download/v1.1.0/Violet-1.1.0-setup-x64.exe)，或解压[便携包](https://github.com/ayr1k/Violet/releases/download/v1.1.0/Violet-1.1.0-windows-x64.zip)并打开 `VioletDesktop.exe`。发布页提供 [SHA-256 校验清单](https://github.com/ayr1k/Violet/releases/download/v1.1.0/Violet-1.1.0-SHA256SUMS.txt)。
2. 在 Windows 功能中启用 **Windows 虚拟机监控程序平台**并重启。准备 7-Zip，然后在「镜像中心」运行硬件自检。
3. 下载或导入 QEMU 和所需系统镜像，返回「实例」点击「新建实例」。首次启动 Violet 时，实例列表为空。

Violet 1.1.0 支持 Windows x64。本版通过 Release 安装包手动升级。升级前请备份重要数据、停止实例并从托盘退出 Violet。安装程序未做 Authenticode 签名。

## 在 Violet 中使用 VioDroid

- **首次配置**。打开侧栏「VioDroid → 一键下载并配置」。Violet 会校验 VioDroid 1.1.8，并准备 QEMU 和 Android 13。全新下载约 **2.4 GiB**，请预留至少 **6 GiB** 空间，以及后续安装应用所需的空间。配置完成后点击「启动并同步」。
- **连接已有环境**。可连接正在运行的管理器，也可用「选择本地程序」指定 `VioDroid.exe`。从旧版测试环境升级时，请在 VioDroid 内将运行环境升级到 **OS 1.0 R5**，以使用新版键盘和粘贴功能。
- **启动应用**。点击「安装 APK」，再从应用列表打开应用或添加桌面快捷方式。也可以在此设置 VioDroid 开机自启动。

## 文档与项目

| 入口 | 内容 |
| --- | --- |
| [使用指南](USER-GUIDE.md) | 镜像管理、实例设置、备份恢复、VioDroid 配置与构建 |
| [构建时验证记录](VALIDATION.md) | 自动化测试、安装升级检查与各版本的验证范围 |
| [自动化示例](examples/) | CLI、MCP 和 Python 调用示例 |
| [AI Skill 工具菜单](skills/run-violet/references/tool-menu.md) | Violet 1.1.0 各接口的完整操作列表 |
| [VioDroid](https://github.com/ayr1k/VioDroid) | 可独立运行的 Android 应用管理器，负责 APK、应用窗口和桌面快捷方式 |
| [反馈问题](https://github.com/ayr1k/Violet/issues) | 报告 Violet 的实例、镜像和桌面管理问题 |
