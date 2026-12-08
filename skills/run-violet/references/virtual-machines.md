# Violet 工作区、虚拟机和存储

## 诊断与连接

1. 找到用户实际使用的 Violet 安装及工作区。便携版的程序目录带 `portable.flag` 时默认使用其 `data`，其余使用 `VIOLET_HOME` 或默认的 `%LOCALAPPDATA%\Violet`。以 `inventory.root` 和桌面的实际设置确认实例列表。
2. AI 端点由 `violet.exe ai-mcp` 启动。Violet「命令台 → AI 任务 → 复制 Codex 配置」可复制实际程序和工作区的配置。普通端点由同一安装的 `violet.exe mcp` 启动。
3. 需要已有实例的客体工具时，检查普通端点的 `VIOLET_EXEC`，它接受逗号分隔的实例名。只有在已获准配置的客户端和工作区内使用，相同工作区可分别注册 AI 与管理端点。
4. 已登记工具优先。用本机 stdio 客户端时依次执行 MCP `initialize`、`notifications/initialized`、`tools/list`、`tools/call`。按 JSON-RPC 响应的 `id` 匹配请求，读取 `structuredContent` 或错误文本。把实际暴露的工具范围告诉用户。
5. 本地 CLI 支持 `violet.exe schema` 查看所有工具定义，和 `violet.exe <操作> --json-stdin` 读取一个参数对象。通过已确认的二进制绝对路径调用。含中文、数组或复杂参数时使用 UTF-8 JSON。显示具体连接错误时，给出已验证的环节和所用入口。

PowerShell 示意，`$violet` 为已核对的程序路径，环境变量沿用用户确认的配置。

```powershell
'{}' | & $violet inventory --json-stdin
'{"name":"alpine-dev"}' | & $violet instance_plan --json-stdin
```

`inventory.host` 与 `instance_plan` 用于查缺的 QEMU、镜像和 AVD 依赖。需要验证 Windows Hypervisor Platform 时用 `host_probe`。查看全局宿主资源用 `resource_usage`，查看单个运行实例用 `instance_stats`。要计算变化量，对比同一 PID 与出生时间的两次样本。

## 实例流程

| 系统 | 创建参数 | 启动和后续能力 |
| --- | --- | --- |
| 托管 Alpine | `kind=linux`、`profile=alpine`、images 中的 Alpine virt ISO。按需指定资源和系统盘大小 | `instance_plan`、`instance_start`、`guest_wait`。可通过客体通道执行命令和交换文件 |
| 普通 Linux 或 Live | `kind=linux`，选择本地 ISO 和 `media_mode=install` 或 `live` | 按安装或 Live 方式启动。需要远程命令时使用已配置的 SSH。需要图形观测时使用支持的 QEMU 显示路径 |
| 持久化 Android | `kind=android`、支持的 Android ISO、`data_gib` | `instance_start`、`android_wait` 后使用 APK、系统信息与客体工具 |
| Android Live | `kind=android`、支持的 Android ISO，省略 `data_gib` | 会话结束后 Live 状态丢弃。需要持久化时，仅对停机实例调用 `instance_persist` 创建新数据盘 |
| 现有 Android SDK AVD | `kind=android` 加 `avd` 名称 | AVD 管理它自己的数据和网络。通过实际发现的 ADB 能力执行对应任务 |

1. 用 `inventory` 核对 ISO 名称、实例名和现有资源。创建时选择未占用的名字。对已存在目标先检查运行状态和磁盘身份。
2. `instance_plan` 预检后用 `instance_start` 启动。QEMU 的 `display=headless` 用于无窗口任务。启动返回后，再检查对应客体的就绪状态。
3. `instance_configure` 修改停机实例，`instances_configure` 批量分配相同 CPU 和内存。需要端口、启动顺序或虚拟光驱时，用[菜单](tool-menu.md)中的本地 CLI 工具核对字段。普通 Linux 停机更换 ISO 用 `instance_media`。
4. `instance_pause` 暂停 QEMU 并保留进程与内存。继续执行前用 `instance_resume`。正常关机使用 `instance_stop`，再查 `inventory` 确认完成。强制关机只在对应操作获准且正常关机确实受阻时使用。

## 磁盘、快照和备份

- **新增存储**。先从清单确认目标实例停机以及磁盘名未占用，再 `volume_create`、`volume_attach`。选择 `kind=data` 或 `shared`。共享盘多挂时用只读，读写挂载须独占。使用 `ext4_iso` 初始化新盘时，按托管 Alpine 的挂载规则验证。
- **卸载与扩容**。用 `volume_detach` 卸下非系统盘，再用 `inventory` 检查关联。扩容离线使用 `volume_grow`，在客体内核对分区与文件系统是否还需扩展。克隆独立数据盘用 `volume_clone`。
- **复制实例或保存快照**。先关机并确认状态。用 `instance_clone` 创建独立副本。用 `checkpoint_create` 快照专属盘和实例配置，用 `checkpoint_restore` 恢复到新的实例名。单独安排外接数据盘的备份。
- **备份与索引恢复**。本地 CLI 先 `backup_create`，收到备份路径后 `backup_verify`，需要恢复时用 `backup_restore` 到新目标。索引丢失或损坏、且用户授权恢复时用 `state_recover`，传 `confirm=restore`。
- **清理**。在明确获准的目标上调用菜单对应删除操作。先核对磁盘关联、运行状态和确认字段。估算零页可用 `volume_compact action=estimate`。实际回收用 `reclaim`，传匹配的 `disk_id`，需要继续时沿用 `next_cursor`。

## 网络

现有托管 Alpine 和 Android 的网络配置在停机后经本地 CLI 修改。托管 Alpine 的 `linux_network` 可配置回环监听的 TCP 转发。持久化 Android 用 `android_network` 选择离线或 NAT。根据用户批准的模式配置网络，并在重启后验证。AI 临时任务的 NAT 另按[AI 任务](ai-tasks.md#依赖与网络)配置。
