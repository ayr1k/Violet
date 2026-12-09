# Violet 1.1.2 调用菜单

本菜单覆盖 Violet 1.1.2 的 `schema` 中全部 **80 项**操作。实际版本和当前连接以会话可用工具、`tools/list` 或本机 `violet.exe schema` 为准。

| 菜单中的通道 | 工具来源 | 1.1.2 数量 |
| --- | --- | ---: |
| AI MCP | `violet.exe ai-mcp`，通过私有 Alpine 实例执行任务 | 6 |
| 管理 MCP | `violet.exe mcp` 默认能力，管理当前工作区 | 22 |
| 客体 MCP | 普通 MCP 设置 `VIOLET_EXEC` 后增加的工具。实际调用仍检查实例名 | 34 |
| 本地 CLI | `violet.exe <操作> --json-stdin`。涉及客体的操作仍服从相应实例授权 | 18 |

每项操作的必填、可选字段来自 1.1.2 的机器可读工具定义。有些操作还由程序检查互斥条件、当前状态、许可和参数值。用对应流程处理这些条件。

## AI 后台任务

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `ai_capabilities` | AI MCP | — | — | 检查 WHP、QEMU、Alpine ISO 与下载或联网选项。 |
| `ai_task_submit` | AI MCP | `request_id`、`title`、`command` | `artifact_name`、`cpu`、`input_base64`、`input_file`、`memory_mib`、`network`、`setup`、`timeout` | 分配临时 Alpine 任务，提交配置脚本、命令和可选输入。 |
| `ai_task_list` | AI MCP | — | — | 列出本工作区近期任务。 |
| `ai_task_status` | AI MCP | `task_id` | — | 查看阶段、日志尾部、退出码和产物元数据。 |
| `ai_task_cancel` | AI MCP | `task_id` | — | 请求取消指定任务。通过状态确认停止。 |
| `ai_task_artifact` | AI MCP | `task_id` | `limit`、`offset` | 按偏移读取单个任务产物的 Base64 分段。 |

## 主机诊断与运行状态

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `inventory` | 管理 MCP | — | `name` | 枚举当前工作区实例、磁盘、镜像、快照和引擎。传入实例名可额外读取该实例的实时暂停状态。 |
| `resource_usage` | 管理 MCP | — | — | 读取宿主 RAM、存储和各运行实例的累计 CPU 与 I/O。 |
| `host_probe` | 管理 MCP | — | — | 执行小型 WHP 虚拟 CPU 探针。 |
| `instance_plan` | 管理 MCP | `name` | — | 预检单个实例的启动参数与缺项。 |
| `instance_stats` | 管理 MCP | `name` | — | 采样实例 CPU、驻留内存、I/O 和 QMP 状态。 |

## 实例生命周期、资源与启动介质

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `instance_create` | 管理 MCP | `name`、`kind` | `avd`、`cpu`、`data_gib`、`graphics`、`installed_gib`、`iso`、`media_mode`、`memory_mib`、`minimum_gib`、`profile` | 新建 Linux 或 Android 实例。按类型选择 Alpine、Linux ISO、Android ISO 或 AVD。 |
| `instance_persist` | 管理 MCP | `name` | `data_gib` | 为已关机的 Android Live 实例创建新的空白持久化数据盘。 |
| `instance_start` | 管理 MCP | `name` | `display`、`if_disk_id` | 启动配置好的实例。可选后台 headless 模式。 |
| `instance_stop` | 管理 MCP | `name` | `if_birth` | 请求正常关机。Android Live 会结束并丢弃会话状态。 |
| `instance_pause` | 管理 MCP | `name` | `if_birth` | 暂停 QEMU 客体 CPU，保留进程和内存。 |
| `instance_resume` | 管理 MCP | `name` | `if_birth` | 恢复暂停的 QEMU 实例。 |
| `instance_clone` | 管理 MCP | `name`、`target` | — | 从停机实例复制独立系统盘或数据盘。 |
| `instance_configure` | 管理 MCP | `name` | `audio`、`cpu`、`graphics`、`memory_mib` | 调整停机实例的资源、音频或实验性图形模式。 |
| `instances_configure` | 管理 MCP | `names`、`cpu`、`memory_mib` | — | 一次性为多台已关机实例分配相同 vCPU 和内存。 |
| `instance_media` | 管理 MCP | `name`、`iso` | — | 为停机 Linux 更换 ISO。空字符串弹出。 |
| `instance_settings` | 本地 CLI | `name`、`cpu`、`memory_mib` | `after_install`、`audio`、`boot_order`、`clipboard`、`forwards`、`graphics`、`if_disk_id`、`iso`、`linux_cpu`、`linux_files`、`linux_video`、`media_mode`、`network`、`next_boot` | 统一设置停机实例的资源、启动策略、CPU 模式和桌面互通。 |
| `instance_optical` | 本地 CLI | `name`、`operation`、`if_disk_id` | `expected_iso`、`if_birth`、`iso`、`next_boot` | 查看或修改通用 Linux 的虚拟光驱和安装阶段。 |
| `instance_force_stop` | 本地 CLI | `name`、`confirm` | `if_birth` | 对 QEMU 执行紧急断电。 |
| `instance_remove` | 本地 CLI | `name`、`confirm` | `if_disk_id` | 移除停机实例及其专属盘，按接口要求确认名称。 |
| `linux_network` | 本地 CLI | `name`、`network` | `forwards` | 设置停机托管 Alpine 的离线或 NAT，支持本机端口转发。 |
| `android_network` | 本地 CLI | `name`、`network` | — | 设置停机 Android 的离线或 NAT。 |

## 快照、磁盘、备份与恢复

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `checkpoint_create` | 管理 MCP | `name`、`target` | — | 从停机实例建立包括专属盘与配置的快照。 |
| `checkpoint_restore` | 管理 MCP | `checkpoint`、`target` | — | 从快照创建新的独立实例。 |
| `checkpoint_remove` | 本地 CLI | `checkpoint`、`confirm` | — | 删除指定快照，按接口要求确认名称。 |
| `volume_create` | 管理 MCP | `volume`、`kind`、`size_gib` | `ext4_iso` | 创建独立数据盘或共享盘，可用 Alpine ISO 初始化 ext4。 |
| `volume_clone` | 管理 MCP | `volume`、`target` | — | 复制已停机释放的数据盘或共享盘。 |
| `volume_attach` | 管理 MCP | `name`、`volume` | `mode` | 将数据盘挂给停机 Linux。共享盘可只读多挂。 |
| `volume_detach` | 管理 MCP | `name`、`volume` | — | 从实例卸下非系统盘，保留磁盘。 |
| `volume_grow` | 管理 MCP | `volume`、`size_gib` | — | 扩大离线磁盘容量。客体文件系统的扩容另行处理。 |
| `volume_compact` | 本地 CLI | `volume` | `action`、`cursor`、`disk_id` | 按范围估算或回收磁盘零页，支持分页。 |
| `volume_remove` | 本地 CLI | `volume`、`confirm` | — | 永久移除未挂载磁盘，按接口要求确认名称。 |
| `backup_create` | 本地 CLI | — | `name`、`volume` | 将停机专属盘或离线数据卷保存为备份。 |
| `backup_verify` | 本地 CLI | `file` | — | 校验 backups 目录中的 .violet 备份。 |
| `backup_restore` | 本地 CLI | `file`、`target` | — | 将备份恢复到新的目标。 |
| `state_recover` | 本地 CLI | `confirm` | — | 从本地校验镜像恢复丢失或损坏的索引。 |

## 客体执行、画面与输入

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `guest_wait` | 客体 MCP | `name` | `timeout` | 等待托管 Alpine 或持久化 Android 的客体通道。 |
| `guest_exec` | 客体 MCP | `name`、`command` | `if_birth`、`if_disk_id` | 在已选定的客体通道内运行命令并取回输出。 |
| `guest_run` | 客体 MCP | `name`、`command` | `file` | 在已关机的 Alpine 实例离线执行批处理，完成后关机。 |
| `instance_screen` | 客体 MCP | `name` | — | 获取运行中 QEMU 客体的 PNG 截图。 |
| `guest_tap` | 客体 MCP | `name`、`x`、`y` | — | 按 0–10000 归一化坐标点击 QEMU 客体。 |
| `guest_key` | 客体 MCP | `name`、`key` | — | 向 QEMU 客体发送一个支持的键。 |

## Android 就绪、应用与 APK

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `android_wait` | 客体 MCP | `name` | `if_birth`、`if_disk_id`、`timeout` | 等待持久化 Android 完成启动。 |
| `android_status` | 客体 MCP | `name` | — | 查询 Android 就绪状态、ABI 和数据盘信息。 |
| `android_info` | 客体 MCP | `name` | `if_birth`、`if_disk_id` | 查询 SDK、原生桥接、安全模式、音频和显示能力。 |
| `app_list` | 客体 MCP | `name` | — | 列出已安装的第三方应用包。 |
| `app_catalog` | 客体 MCP | `name` | `details`、`if_birth`、`if_disk_id` | 列出 Android 应用，可附标签和图标。 |
| `app_info` | 客体 MCP | `name`、`package` | `if_birth`、`if_disk_id` | 查询应用版本、ABI、目标 SDK、分包和主进程。 |
| `apk_install` | 客体 MCP | `name`、`file` | `if_disk_id` | 安装或更新 inbox 中的单一 APK。 |
| `apk_install_set` | 客体 MCP | `name`、`files` | `if_disk_id` | 在同一安装会话中安装 base APK 和匹配分包。 |
| `app_open` | 客体 MCP | `name`、`package` | `disk_id`、`timeout` | 启动或复用持久化 Android，打开指定应用并确认前台。 |
| `app_start` | 客体 MCP | `name`、`package` | — | 在就绪的 Android 客体中启动指定应用。 |
| `app_foreground` | 客体 MCP | `name` | `details`、`if_disk_id` | 查看当前前台应用与 Activity。 |
| `app_wait` | 客体 MCP | `name`、`package` | `timeout` | 等待指定应用实际进入前台。 |
| `app_stop` | 客体 MCP | `name`、`package` | `if_birth`、`if_disk_id` | 停止指定 Android 应用。 |
| `app_remove` | 本地 CLI | `name`、`package`、`confirm` | `if_birth`、`if_disk_id` | 卸载指定应用并删除其应用数据。 |

## Android 界面与文本

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `android_ui` | 客体 MCP | `name` | — | 读取 UI Automator 界面树。 |
| `android_find` | 客体 MCP | `name` | `description`、`package`、`resource`、`text` | 按可见节点文本、资源 ID 或无障碍描述精确查找。 |
| `android_wait_for` | 客体 MCP | `name` | `description`、`package`、`resource`、`text`、`timeout` | 等待符合条件的界面元素。 |
| `android_click` | 客体 MCP | `name` | `description`、`index`、`package`、`resource`、`text`、`timeout` | 点击唯一匹配项或明确指定索引。 |
| `android_swipe` | 客体 MCP | `name`、`x`、`y`、`end_x`、`end_y` | `duration_ms` | 按 Android 逻辑坐标滑动。 |
| `android_key` | 客体 MCP | `name`、`key` | — | 发送 Android 返回、主页等系统键。 |
| `android_display` | 客体 MCP | `name`、`preset` | — | 设置 Android 分辨率和密度预设。 |
| `android_text` | 客体 MCP | `name`、`text` | — | 向已聚焦字段输入简单 ASCII。 |
| `android_set_text` | 客体 MCP | `name`、`text` | `if_disk_id` | 将 UTF-8 写入可编辑的非密码字段。 |
| `android_clipboard_get` | 本地 CLI | `name` | `if_birth`、`if_disk_id` | 单次读取 Android 客体剪贴板文本。 |
| `android_clipboard_set` | 本地 CLI | `name`、`text` | `if_birth`、`if_disk_id` | 单次写入 Android 客体剪贴板文本。 |

## Linux 桌面剪贴板

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `linux_clipboard_get` | 本地 CLI | `name`、`if_disk_id`、`if_birth` | — | 读取已登录 Linux 桌面的剪贴板文本。 |
| `linux_clipboard_set` | 本地 CLI | `name`、`text`、`if_disk_id`、`if_birth` | — | 写入已登录 Linux 桌面的剪贴板文本。 |

## 客体文件与共享目录

| 工具 | 通道 | 必填字段 | 可选字段 | 用途 |
| --- | --- | --- | --- | --- |
| `android_files` | 客体 MCP | `name` | — | 列出 Android Downloads 目录中的文件。 |
| `guest_files` | 客体 MCP | `name` | `if_disk_id` | 列出 Android 下载目录或托管 Alpine 的 Violet 目录。 |
| `guest_push` | 客体 MCP | `name`、`file` | `filename`、`if_disk_id` | 将 inbox 中的文件发送给客体并返回路径与摘要。 |
| `guest_pull` | 客体 MCP | `name`、`guest_path` | `if_disk_id` | 从支持的客体目录取回文件到 outbox。 |
| `guest_share_list` | 客体 MCP | `name` | `if_disk_id` | 列出 Violet/Shared 下的相对路径。 |
| `guest_share_push` | 客体 MCP | `name`、`file`、`relative` | `if_disk_id` | 复制 inbox 文件到客体共享目录，支持相对子目录。 |

## 本地程序入口

- `help` 显示 CLI 使用方式和工具名称。 `schema` 输出完整参数定义。 `mcp` 和 `ai-mcp` 启动相应的 stdio 服务。
- `fetch-media` 是桌面镜像下载的固定目录输入接口，向标准输出写二进制流。镜像的正常准备流程由镜像中心或受信任的本地准备脚本完成。
- `ai-worker`、`watch-boot`、`pointer`、`viewer` 和 `compositor` 分别服务后台进程、启动跟踪或桌面显示。本菜单中的任务请用相应上层工具启动。

VioDroid 桌面应用、Windows 快捷方式和安装关联通过 Violet 的 VioDroid 页面或其自身入口管理。这里的 Android 客体工具面向普通 Violet 的已登记实例。
