# 现有客体、Android 和文件

用普通 `violet.exe mcp` 并确认当前工作区与 `VIOLET_EXEC` 授权。通过 `inventory` 获得实例名、运行状态和可用磁盘标识。接口支持时，给针对运行进程的操作带上当前 `if_birth`，给针对专属盘和应用数据的操作带上当前 `if_disk_id`。

## 现有客体命令和画面

| 任务 | 入口 | 适用范围 |
| --- | --- | --- |
| 运行命令并取回输出 | `guest_wait` 或对应就绪检查，然后 `guest_exec` | 运行中的托管 Alpine、持久化 Android、已接入的 AVD，或事先配置 SSH 的普通 Linux |
| 离线批处理一台已关机的客体 | `guest_run` | 托管 Alpine 或 Alpine virt Live。离线执行后关机，附加的可写盘可能保留修改 |
| 截图和输入 | `instance_screen`、`guest_tap`、`guest_key` | 运行中的 QEMU 客体，具体依赖监控通道和显示模式 |
| 一次性新建一台机器来执行任务 | [AI 任务](ai-tasks.md) | 临时 Alpine，专用端点负责生命周期 |

- `guest_exec` 单次命令上限 8192 字节，标准执行超时 60 秒。遇到 ADB 或 SSH 超时，先确认客体内命令是否还在运行，再决定是否重试。
- 普通 Linux 的 SSH 需先配置局限于本机回环的转发、持久的客体公钥和已核验的主机密钥。按工作区惯例保存 `access/ssh-<实例名>.json` 和配套密钥，避免共享其他实例端口。
- `guest_run` 可用 inbox 中的一个至多 16 MiB 的输入，通过 `$VIOLET_INPUT` 访问。向 `$VIOLET_OUTPUT` 写入最多 256 KiB 的产物。通过实际返回的退出码和摘要确认结果。
- `instance_screen` 返回 PNG 路径。支持的 MCP 响应也可附带图片。先获取最新画面，`guest_tap` 用 0–10000 范围的归一化坐标，`guest_key` 发送支持的单键。操作后重新截图确认结果。

## Android 和应用

1. 用 `inventory` 找到已授权实例，核对它是持久化 Android、Live 还是 SDK AVD。持久化客体用 `android_wait`、`android_status` 或 `android_info` 确认就绪。AVD 按其已配置的 ADB 通道进行可用性检查。
2. 用 `app_list` 或 `app_catalog` 确认包名。用 `app_info` 核对目标版本、分包和 ABI。需要打开应用时，`app_open` 可以启动或复用持久化 Android 并确认前台，已就绪的客体可用 `app_start` 再用 `app_wait`。
3. 安装单 APK 用 `apk_install`。一个匹配的分包集合用 `apk_install_set`，传入 inbox 中 2–32 个文件名，包含 base 和对应 splits。安装后用 `app_info` 核对结果。桌面拆包功能通过 Violet 桌面入口使用。
4. 指定应用可以通过 `app_stop` 停止。卸载会移除应用数据，通过 [工具菜单](tool-menu.md#android-就绪应用与-apk)中的本地 CLI 操作处理，按用户确认的包名和对应实例操作。

## Android 界面操作

- 从 `android_ui` 或 `android_find` 定位元素。`android_find`、`android_click` 和 `android_wait_for` 使用当前界面中可见条件。文本、资源 ID 和描述按精确匹配，可用包名缩小范围。同条件有多个元素时，先确认目标或用 0 起始索引。点击后用界面树、前台查询或截图验证。
- 触控用 `android_swipe` 的 Android 逻辑像素。需要返回、主页或音量键时用 `android_key`。调整大小用 `android_display` 的预设，恢复原生大小用 `native`。
- 聚焦可编辑字段后，普通 ASCII 用 `android_text`，UTF-8 写入用 `android_set_text`，上限 3072 字节并要求非密码字段。确有用户指定的剪贴板任务时，用对应本地 CLI 工具进行一次性客户机剪贴板读写。

## Linux 桌面剪贴板

在实例关机时用 `instance_settings` 设置 `clipboard=shared`，提交当前 CPU、内存和目标磁盘身份。启动后等待用户登录并让剪贴板助手自启动。对明确授权的实例用本地 CLI 调用 `linux_clipboard_get` 或 `linux_clipboard_set`。传入当前 `if_disk_id` 和 `if_birth`，单次最多 64 KiB UTF-8 纯文本。

## 文件和共享目录

1. 发送前检查用户授权的文件、实际 `VIOLET_HOME` 和 inbox 中的文件名。用 `guest_push` 发送普通文件，用 `guest_share_push` 将文件放到共享目录中的相对路径，记录工具返回的客体路径和 SHA-256。
2. 用 `guest_files`、`android_files` 或 `guest_share_list` 根据目标范围列出文件。持久化 Android 的普通路径在 `/sdcard/Download/` 下。托管 Alpine 使用 `/root/Violet/`。共享目录是在 Violet 目录下的 `Shared`。
3. 用 `guest_pull` 传入完整客体路径。实际 outbox 文件由 Violet 新建，可能以随机 `.bin` 命名。按工具返回的路径读取实际文件，核对 SHA-256，按用户要的文件名交付。

桌面 Linux 启用 `linux_files=shared` 并登录后，可以用同一组工具访问 `~/Violet/Shared`。用 `guest_share_list` 取得相对路径，取回时使用 `guest_files` 返回的 `/Violet/Shared/文件名`。单文件最多 512 MiB。

Violet 中的 VioDroid 页面负责发现或连接 VioDroid 管理器和配置桌面入口。用上述 Android 流程前先确认目标出现在普通 Violet 的 `inventory` 中。
