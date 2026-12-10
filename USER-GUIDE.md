# Violet 使用指南

[返回项目首页](README.md) · [开始使用](#开始使用) · [连接 Codex](#连接-codex-与提交-ai-任务) · [配置 VioDroid](#配置-viodroid) · [构建和复核](#构建和复核)

Violet 是一个中文桌面虚拟机管理器。它使用 Rust、WPF、QEMU 和 Windows 虚拟机监控程序平台，支持在多个窗口中运行 Android、Linux，管理磁盘和快照，以及通过 VioDroid 打开独立的 Android 应用窗口。

[获取安装包、便携包和 SHA-256](https://github.com/ayr1k/Violet/releases/tag/v1.1.3) · [开源许可](LICENSE)

## 1.1.3 · 浏览发行版

从侧栏打开「发现中心」。选择大类，再依次展开家族和发行版。例如「Linux → Arch 系 → Manjaro」会列出 KDE Plasma、Xfce 和 GNOME。

- 「全部发行版」提供跨家族的发行版索引。输入「Arch 系 Plasma」可直接匹配版本，清空搜索可回到刚才浏览的层级。
- 可按大类筛选，也可只显示已就绪、可应用内下载或提供官网入口的条目。排序支持目录顺序、名称、版本号和大小。
- 应用内下载和导入使用目录中的固定摘要。官网条目会在浏览器打开原项目。下载外部 ISO 后，将文件放入本地镜像目录，按 F5 刷新，再通过「新建实例 → 高级创建」选择它。
- 「环境依赖」提供 QEMU、7-Zip、硬件自检和托管维护镜像的入口。托管 Linux、离线维护和 AI 私有任务仍使用 Alpine virt，普通 Linux 继续使用各自的安装器。

Bliss OS 16 的「分辨率与缩放」预设会对当前实例启用原始分辨率传输。选「还原默认」可恢复 Android 默认分辨率，并重新使用「显示设置」中的传输模式。Android 9 通过 RFB 传输物理画面，仍可使用客体的逻辑分辨率和缩放预设。

## 1.1.2 · Fedora 快速兼容与 Linux 桌面集成

Fedora 安装完成后，Violet 会在首次从系统盘启动前设置 `nousershstk`，关闭该客户机的用户态 Shadow Stack，并继续使用 WHPX 硬件加速。使用「安装后自动弹出」时，安装器请求重启会触发 Violet 自动继续启动。现有 Fedora 可在关机后选择「实例设置 → 硬件 → Linux CPU 模式 → Fedora 快速兼容 · WHPX」。需要手动调整或恢复时，打开「实例设置 → Fedora 兼容设置」查看命令。

在 Violet 桌面打开的 Fedora 快速兼容实例中，客体发起重启时，Violet 会等待旧 QEMU 进程退出，再启动新的 WHPX 进程。这样可以避开 QEMU 11.1.0 在原地重启时停在启动画面的故障。

桌面 Linux 的虚拟磁盘使用独立 I/O 线程。嵌入式 RFB 画面优先使用无损 Hextile，重连时可回退为原始像素。Bliss Android 13 默认以最高 1280 长边传输连续画面，客户机内部的分辨率保持所选预设。需要查看完整像素时，从「设置 → 内嵌显示 → Android 13 画面传输」选择「原始分辨率」。旧版启动的 Android 重启后即可使用均衡模式。

持久化 Android 默认启用共享剪贴板。聚焦实例画面，用 `Ctrl+C`、`Ctrl+X`、`Ctrl+V` 复制、剪切和粘贴，每次最多 3 KiB UTF-8 纯文本。可在关机时从实例设置关闭。原有的 `Ctrl+Shift+V` 直接输入仍可使用。

桌面 Linux 在「实例设置 → 硬件 → 共享剪贴板」开启，保存后启动实例并登录桌面。Violet 会安装 `violet-clipboard.py` 并设置自启动。使用普通复制粘贴快捷键，Linux 终端也可用 `Ctrl+Shift+C` 和 `Ctrl+Shift+V`。每次最多 64 KiB UTF-8 纯文本。

新建的桌面 Linux 实例默认启用「Linux 文件互通」。已有实例可从同一设置页启用。登录后，可以把 Windows 文件拖进实例窗口，或用工具栏的「发送文件」和「取回文件」。Linux 端的目录是 `~/Violet/Shared`，单文件上限 512 MiB。同名文件保留原件。Linux 端放入该目录的文件可在 Violet 中选择取回。

自动准备使用校验过的 Alpine 维护镜像，首次使用可能需要下载。加密或无法识别的系统盘会显示提示。Fedora 首次配置后可能需要重新标记文件的 SELinux 安全上下文。也可用 Linux 客户机内的终端手动运行包内的 `python3 examples/violet-clipboard.py --install`。

如果旧版显示未找到 Linux 根目录，更新后关机再启动原实例，Violet 会自动重试。若仍失败，提示框会给出具体原因和日志位置。每个实例的日志位于 Violet 数据目录下的 `logs/linux-setup-<实例名>.log`。

首次安装没有预建实例。Windows 程序尚无 Authenticode 签名。升级前请备份数据，停止实例并从托盘彻底退出 Violet，运行新版安装程序。使用过早期联合测试包时，请将 Violet 装到独立目录。

## 配置 VioDroid

进入侧栏的蓝色 VioDroid。只有点击「一键下载并配置」才会开始下载。页面可见时每 5 秒刷新状态和应用列表，轮询不会启动虚拟机。

- **首次配置**　启用 Windows 虚拟机监控程序平台并重启，安装 7-Zip，预留至少 6 GiB 可用空间及后续应用空间。点击「一键下载并配置」后，Violet 会校验 [VioDroid 1.1.8](https://github.com/ayr1k/VioDroid/releases/tag/v1.1.8)，准备 QEMU 和 Bliss OS 16.9.7 FOSS，生成独立的 VioDroid OS 1.0 R5 和数据盘。全新下载约 2.4 GiB，可切换页面或收起到托盘。完成后点「启动并同步」。新环境默认断网，在 VioDroid 环境设置中按需开启网络。
- **文件位置**　管理器安装在 %LOCALAPPDATA%\Programs\VioDroid\1.1.8-R5，应用和环境保存在 %LOCALAPPDATA%\VioDroid。QEMU 位于 Violet 的 runtime\qemu 下，移动或卸载 Violet 前请先检查管理器所用的 QEMU 路径。下载失败时可以在镜像中心本地导入依赖，再重试。
- **已有环境**　程序会保留原数据盘。旧版 1.1.8 测试包也需要升级到 R5 才能使用输入修复。先从蓝色托盘图标选择「停止环境并退出」，备份后更新管理器，在「环境设置」中升级运行环境并保存。首次从 Windows 粘贴需允许文本互通。
- **开机自启动和桌面图标**　可在页面切换 VioDroid 开机自启动，或点击应用旁的「添加到桌面」。解除关联不会取消已设置的登录启动。

- **已经在运行**　页面会查找当前 Windows 用户会话中的 VioDroid 1.x 管理器。无需指定路径即可使用已打开的管理器。仅查看页面不会启动管理器或 Android。
- **从本地启动**　点「选择本地程序」，选中可信的 VioDroid.exe 并确认。将完整解压的 VioDroid 保存在独立目录中，保留它配套的 violet.exe，切勿与 Violet 的引擎混放。更换或升级这两个文件后，请重新选择。
- **使用应用**　点「启动并同步」，首次配置由 VioDroid 引导。「安装 APK」会打开管理器的本地文件选择器。同步后可直接点应用旁的「打开」。列表来自本地缓存，切换系统盘后需要重新同步。
- **断开与停止**　「解除关联」保留程序、应用和数据，且不会关闭正在运行的环境。可用「连接运行中的管理器」恢复发现。「停止环境」把关机请求交给 VioDroid 确认。Violet 与 VioDroid 分别管理自己的进程和托盘。

## 开始使用

从 0.8.0 起，新安装的实例和磁盘列表为空。安装程序、便携包和准备脚本都不预建实例，也不捆绑 QEMU、ISO、Android SDK 或 Google 服务。升级保留已有实例。本文的 android13、alpine-dev 等为示例名称，请替换成自己创建的名称。

1. 运行 Windows x64 安装程序并选择可写目录，安装后点「打开 Violet」。也可以解压便携包并双击 `VioletDesktop.exe`。
2. 打开「镜像中心」，检查 Windows 虚拟机监控程序平台（WHP）。未启用时可以进入 Windows 功能，启用后重启系统。执行硬件自检。
3. 下载或从本地导入 QEMU 和需要的系统镜像。QEMU 解包需要 7-Zip。下载或导入过程中会校验固定摘要，失败时保留原文件。引擎损坏时，先关闭所有实例，再点「本地修复」并选择对应 QEMU 安装包，旧引擎将备份到 runtime 子目录。
4. 点击「新建实例」，选择已下载或导入的目录镜像，输入名称并确认配置。也可通过「高级创建」使用其他 ISO、Live 或 AVD。确认后分配磁盘。
5. 在实例页启动，单击画面获取键盘焦点。F11 切换全屏，F5 刷新。主窗口点击 × 收到托盘，独立窗口点击 × 会将标签移回主窗口。要完全退出，右键托盘中的 Violet → 关闭全部实例并退出。等实例停止后再操作磁盘。

Android 首次启动可能需要几十秒。Bliss 首次初始化选择 Launcher3，后续保留用户设置。Android 9 如果出现启动器选择，可点 Quickstep。自动安装 Alpine 后，控制台初始使用 root 登录，无密码，请执行 passwd。默认无网卡，也未启用 SSH。

### 实例排序和镜像搜索

从 1.1.1 起，在「我的实例」点「编辑顺序」，拖动卡片或列表行到目标位置，再点「完成」。两种视图共用已保存的顺序，后续新建的实例排在已排序的实例之后。普通模式可照常搜索和操作实例。

在「镜像中心」输入镜像名称、版本、用途或文件名即可筛选。搜索可与 Android、Linux 和已导入分类一起使用。1.1.1 增加 Ubuntu Desktop 24.04.5.1 LTS、Linux Mint 22.3 Cinnamon、Linux Mint 22.3 Xfce 和 LMDE 7。

## 0.9.6 · Linux 安装、虚拟光驱与启动恢复

- **Xubuntu** 在安装器提示移除介质时，打开「运行窗口 → … → 设备 → 虚拟光驱」，选择「弹出镜像 · 从系统盘启动」并应用，回到客户机按 Enter。全局捕获下先按 Esc，全屏下按 F11。若光驱被锁定，请先在客户机内卸载光盘，或正常关机后再弹出。
- **已有 Arch 等实例** 升级后若显示「待确认」，确认安装器已完成再选「完成安装并弹出镜像」。未出现提示时可在关机后打开「实例卡片 → … → 虚拟光驱与启动恢复」，手动弹出安装盘。镜像中心的文件会保留，原系统盘不会被格式化。若启动失败，在同一入口挂回原 ISO，从安装环境检查系统分区和 BIOS 引导程序。
- **自动判断** 默认只询问。桌面监听安装过程中的客户机重启和光驱打开事件，也会在实例停止或旧版实例首次迁移时检查系统盘首扇区。引导代码、分区记录和签名只能提示可能已安装。安装未完成请选择「继续安装」，需要反复启动镜像可选「始终从此镜像启动」。如果没有检测到引导记录，仍可手动弹出。
- **启动策略** 在关机后的「实例设置 → 启动与固件」选择自动、系统盘或光驱，另可指定仅下次开机使用的设备。仅下次开机在关闭实例后重新启动时生效，客户机内的重启不会重新读取这个设置。自动模式下，安装盘首次从光驱启动，同一个进程内的重启转向系统盘。安装完成后可选询问、自动弹出或始终保留。自动弹出遇到光驱被锁时保留待确认状态。
- SystemRescue 默认 Live。自行导入的 ISO 可在高级创建时选择安装或 Live。Android 和托管 Alpine 保留原来的启动流程。本版使用 BIOS，不会安装或修复引导程序，暂不支持 UEFI。

## 0.9.5 · 后台下载、Linux 显示和实例封面

打开「镜像中心 → 下载任务」或右键托盘图标选择「下载任务」。切换页面、运行实例或收起到托盘后，下载和普通导入会继续。最多同时处理两项，其余排队。可取消、查看失败原因或重试。彻底退出或更新时，确认后会取消未完成任务并清理临时文件。取消后重新下载会从头开始。手动修复 QEMU 涉及运行环境替换，保留独占对话框。

大文件下载先检查服务器对 HTTP Range 的支持。支持时使用最多四路 HTTPS 请求，按 8 MiB 分段，单段遇到暂时性读取错误可重试两次。不能可靠分段的源退回单连接。下载中显示速度和已收数据量，能够确定总量时显示百分比。校验完整文件的摘要后才会发布到镜像目录。安装器不下载镜像。

Linux 画面按变化区域合并提交。界面繁忙时保留最新像素，切换分辨率时丢弃旧尺寸的待显示数据。Xubuntu 24.04 系列和 Fedora Workstation 44 的目录镜像默认选择 VirtIO 2D 显示。其他通用 Linux 可在关机后到「实例设置 → 硬件 → Linux 显示适配器」尝试 VirtIO。若出现黑屏或图形异常，切换至「标准 VGA · 兼容模式」。VirtIO 2D 不提供宿主机 3D 加速。F8 可查看接收和提交帧率。

实例卡片和列表共享 12 款封面，覆盖 Android、Alpine、Debian、Ubuntu、Arch、通用 Linux、Mint、Fedora、Xubuntu、SystemRescue、openSUSE 和 Kali。识别依据为实例类型、ISO 文件名和可用的历史文件名，缺少这些信息时尝试实例名。保留发行版名称有助于自动识别。未匹配的 Linux 显示企鹅封面。从本版本开始，弹出 ISO 会保留其文件名用于显示和自动选择适配器，不会重新挂载。旧版本中已弹出且没有历史记录的 ISO 无法追溯。

## 0.9.4 · 拖出窗口和镜像中心

拖出一个标签时，松开鼠标后新窗口会在主窗口前面显示。需要时只在拖动完成后校正一次窗口顺序。随后仍可点击主窗口或用 Alt+Tab 切换。后台恢复固定分组时不主动抢焦点。

镜像中心可按 Android、Linux 或已导入筛选。每个系统标明用途，悬停可查看文件名、下载地址和校验值。仅在手动点击下载时获取文件，安装及升级都不会预取镜像。

| 新增镜像 | 主要用途 | 使用提示 |
| --- | --- | --- |
| Android 12L · Bliss OS 15.9.2 FOSS | 大屏布局适配 | 使用软件渲染与独立数据盘 |
| Android 8.1 · Android-x86 8.1-r6 | 旧应用兼容测试 | 默认离线，建议仅用测试数据 |
| Ubuntu Server 24.04.5 LTS | 服务器 | 在客户机内运行安装向导 |
| Xubuntu 24.04.5 LTS | 日常桌面 | 可先试用桌面再安装 |
| Fedora Workstation 44 | 开发工作站 | 可从 Live 桌面启动安装 |
| SystemRescue 13.03 | 系统维护 | 保留 ISO，每次从维护环境启动 |

新增 Linux 向导默认使用 NAT。安装系统时将系统写入实例的虚拟系统盘。0.9.4 需要关机后清空启动 ISO，0.9.6 可直接使用虚拟光驱。SystemRescue 的空白工作盘不包含其他实例的数据，维护前请做好备份。原有 Alpine 仍使用专用自动安装流程。

## 0.9.3 · 实例标签页和独立窗口

启动后，实例会出现在标题栏。绿点表示运行中，黄点表示暂停，灰点表示已关机。单击标签即可进入画面，点 Violet 标识回到实例列表。原侧栏「运行窗口」入口及多开下拉框已移除。窗口控制按钮从托盘恢复后不会显示焦点框。

- **切换与归组** 按 Ctrl+Tab 或 Ctrl+Shift+Tab 切换当前窗口中的标签。全局捕获时先按 Esc。横向拖动标签调整顺序，向下拖出标题栏并松开可拆成独立窗口，拖到另一扇 Violet 窗口的标题栏即可合并。拖动过程中按 Esc 可取消。标签过多时可用滚轮横向滚动，或用右侧「+」菜单切换、启动和移入实例。
- **固定** 右键标签选择「固定到此窗口」。也可在实例卡片「…」中固定关机的实例，再拖到希望的窗口。固定标签在关机后仍保留，点「启动实例」可原位启动。重开 Violet 会恢复固定分组、顺序及独立窗口的位置和大小，不会自动开机。固定会跟随标签移动。对应磁盘被替换时旧固定关系会失效。
- **关闭** 独立窗口的 × 将整组标签送回主窗口，固定关系一起迁回，虚拟机继续运行。主窗口的 × 默认只收起主窗口，独立窗口继续可用。关机请用标签右键菜单或「… → 实例与电源」。录制期间请先按 F9 停止录制，再拖动标签。外部 AVD 和无界面实例仍使用原显示方式。
- **性能** 每个窗口只连接当前标签的画面，最小化空闲窗口释放画面连接，还原后重连。RFB 小面积刷新优先只写变化的区域，位图忙时保留整帧回退。超过 400 万像素的显示位图池上限为两张。
- **高清** 持久化 Android 在「实例设置 → 运行时显示」或「… → 画面与录制 → 分辨率与缩放」选择预设。Bliss Android 13 可在内嵌显示设置中选择「原始分辨率」查看完整像素。按 F8 查看实际接收到的像素尺寸和提交帧率。Android 9 和兼容模式的画面取决于原生输出。
- **升级** 右键托盘图标选择「关闭全部实例并退出」，运行安装包并选择原目录。重启实例后加载新版 Android 画面服务。0.9.2 的偏好和实例保留。

## 0.9.2 · 全局捕获、维护与恢复

- **全屏** 右上角常驻「按 F11 退出全屏」，提示不会挡住鼠标点击。想在全屏里捕获键鼠，先按 F11 再按 F10。退出时按 Esc 释放键鼠，再按 F11。
- **全局捕获** 在内嵌 QEMU 画面按 F10，或选「键鼠与输入 → 全局捕获」。此时指针限制在画面内，键盘按物理键位发给客户机，包括可拦截的 Win 键组合、Alt+Tab、Alt+F4 和 F1–F12。Esc 留给 Violet。捕获期间暂停应用键盘映射和 Violet 本地快捷键，Windows 保留的 Ctrl+Alt+Del 等安全序列仍由系统处理。独立窗口和外部 AVD 不适用。
- **窗口** 「设置 → 窗口与操作 → 窗口控制按键」可切换左侧红黄绿或右侧黄绿红，立即生效并记住。默认沿用 Mac 排布。侧栏选中项只显示浅紫底和紫色图文。
- **诊断** 「设置 → 运行环境 → 故障诊断」可查看组件、实例和磁盘数量、缺失镜像、恢复副本状态。报告在本地生成，点「复制报告」才写入剪贴板。
- **恢复** 工作区的 state.recovery 保存带 SHA-256 的最近一次有效实例索引。若启动时索引缺失或不是有效 JSON，先检查目录权限、备份工作区并关闭其他管理器，选择「恢复实例索引…」并确认。Violet 校验副本、磁盘长度和挂载关系，原损坏文件保存在 backups 下。副本不能修复丢失的磁盘或撤销误删，也不能替代独立备份。请勿交替使用不同版本写入同一工作区。
- **升级** 0.9.1 及更早版本需手动安装这次更新。先右键托盘图标选择「关闭全部实例并退出」，再选原目录安装。0.9.2 保留旧版公钥并支持 v2 更新清单。没有预设公共更新地址。

## 0.9.1 · 桌面控件与 Android 兼容性

- **窗口** 左上角红色关闭、黄色最小化、绿色最大化或还原。移入按钮组查看符号，键盘焦点也会提示操作。红键沿用「点击关闭按钮时」偏好。双击标题栏空白区域仍可切换最大化。固定大小的对话框只显示关闭按钮。
- **选择与输入** 选择框、弹出列表、分组菜单和子菜单、复选框、输入框、垂直滚动条统一使用 Violet 样式。选中项有勾号，长列表可滚动，可编辑的镜像框仍可输入名称。Windows 托盘菜单、文件选择器、系统消息框和安装器保留系统控件。
- **安装 APK** 确认前读取 APK 内 lib 目录的原生库架构。仅有 ARM 库时会提示转译需求。直接选择的 APK 不解压文件，嵌套 APK 最多检查单个 32 MiB、合计 64 MiB，超限或无法检查时提示识别不完整。此检查不判断应用是否安全、是否一定能运行，也不增装转译库。
- **兼容性检查** 持久化 Android 运行时打开「运行窗口 → … → 实例与电源 → 兼容性检查」，查看系统报告的架构、转译库、图形驱动、分辨率和声卡。
- **画面恢复** Android 13 内嵌主画面连续传输中断后先重连，若重试连接再次断开，临时切换至按需取帧（VirGL）或 RFB（软件渲染）。不修改保存的偏好。按 F5 可重试原模式。VirGL 仍为实验选项。
- **声音** 关机后打开「实例设置 → 声音输出」。标准输出不变，声音断续时可尝试「扬声器 · 增大缓冲」。该模式向 DirectSound 请求 48 kHz 双声道与 80 毫秒缓冲，可能增加延迟。默认仍关闭，不连接麦克风。

## 0.9.0 · 工作区和系统托盘

- **运行窗口** 默认显示返回、主屏幕、最近使用、文件互通和全屏。工具会根据客户机类型自动筛选。齿轮打开实例设置，「…」按用途列出全部操作。
- **自定义** 打开「… → 自定义工具栏」或「设置 → 运行窗口工具栏」。勾选常用操作，选择顶部或右侧，决定是否显示底部画面信息。可清空勾选或恢复默认。隐藏按钮后快捷键仍然有效。
- **实例设置** 从实例卡片或运行窗口的齿轮进入。按机型提供处理器、内存、图形、声音、网络、端口映射、启动介质及磁盘入口。关机后可一次保存配置，任一项目无效则整组不写入。支持的 Android 实例可在运行时切换分辨率。
- **收起与唤回** 主窗口点 × 或按 Alt+F4 时，默认收起管理器，独立窗口继续显示。单独点独立窗口的 × 会把标签移回主窗口。左键托盘图标或再次启动同一份 Violet 可恢复窗口。右键可打开主界面、指定实例或设置。选择已关机的实例会启动它。
- **真正退出** 右键托盘图标 → 关闭全部实例并退出。存在运行中的实例时，请先保存工作并按提示确认。程序会等待关机完成，超时则保留窗口并说明原因。在「设置 → 窗口与操作 → 点击关闭按钮时」可手动切换为「退出 Violet」。对话框的 × 仍然取消对话框，外部模拟器窗口由对应程序管理。
- **安装** 图形安装在当前用户开始菜单创建快捷方式，桌面快捷方式可选。安装结束可选「打开 Violet」或「完成」。静默安装不弹窗、不自动打开。升级前请彻底退出原管理器。

## 0.8.7 · 文件互通

先关机再升级，重新启动原实例以加载新版文件服务。无需重装 Android 或 Alpine。在「运行窗口」上方打开「文件互通」。也可从「… → 应用与文件」进入。

| 操作 | 用法 |
| --- | --- |
| 共享文件夹 | 打开 Windows 共享目录，将文件放入其中，或在客户机共享目录内保存文件。点「查看待传文件」，预览两个方向的清单后确认。 |
| 拖入文件夹 | 把目录拖至已启动实例的卡片、内嵌画面或多开小窗，确认后发到客户机共享目录，保留文件夹层级。里面的 APK 只复制。 |
| 双向文本剪贴板 | 持久化 Android 可选 Windows → Android 或 Android → Windows。预览后确认覆盖目标剪贴板，再到应用内粘贴。单次最多 3072 个 UTF-8 字节，不读图片或文件，不后台监听。 |
| APK 混合拖放 | APK 和普通文件一起拖入时，会先询问是否全部按文件发送。仅拖入安装包仍走安装确认。 |

Windows 的 shared 子目录按系统盘 ID 分开。Android 使用 /sdcard/Download/Violet/Shared，托管 Alpine 使用 /root/Violet/Shared。首次查看会创建目录。只在确认后复制另一端缺少的文件。相对路径同名（含大小写差异）即跳过，即使内容已变也不会覆盖。修改后请另存为新文件名。删除不传播，空目录不会单独复制。请勿在共享目录存放敏感内容。

单次最多 256 个待传文件，发送总量上限 2 GiB。单个发送文件须为 1 字节至 512 MiB。最多 16 层路径，跳过隐藏项、链接和不安全的名称。接收仅保留常见文本、PDF、图片与音视频，其他类型使用「取回文件」接收为随机 .bin。单独发送普通文件仍沿用原下载目录。

CLI 可通过 guest_share_list 查询相对路径，guest_share_push 以 file 和 relative 从 inbox 发送，guest_pull 按完整路径接收。android_clipboard_get 和 android_clipboard_set 仅用于单次读写 Android 文本，未向 MCP 暴露。均须通过 VIOLET_EXEC 授权对应实例，建议传 if_disk_id。不要在命令行传递秘密。

## 0.8.6 · 多开管理与退出

- 在「实例 → 多开管理」勾选多台实例。页面显示选中总量、主机逻辑处理器和可用内存。批量启动依次处理未运行的实例，内存不足时需要再次确认。部分启动失败不影响其他实例。
- 「分配资源」统一设置每台的 vCPU 和内存，须全部关机。只更新这两项配置。任一项校验失败则整批不保存。CLI 和 MCP 支持 instances_configure，传入 names 字符串数组（1–256 个不重复名称）、cpu 和 memory_mib。
- 「排列窗口」为运行中的内嵌实例打开独立交互窗口，按主屏工作区自动网格、横向并排或纵向排列。独立窗口使用同一套显示与工具栏偏好。暂停、外部窗口和无画面实例会跳过。离开多开管理页，已排列的窗口仍然保留。
- 从 0.9.0 起，点击 × 保持实例运行，托盘退出时可关机或取消。请先保存工作。暂停实例将先恢复再请求关机，Android Live 会结束并丢弃本次会话。Violet 会核对进程号和创建时间，等待实例真正退出。无响应时保留进程并提示处理，可进入客户机手动关机。Linux Live 如未响应电源事件，请在客户机执行 poweroff。
- 从旧版升级时先退出原管理器，运行新版图形安装程序并选择原目录。若发现该目录 data 下记录的后台 QEMU，可确认关机后继续。独立 Android Emulator 请手动关闭。自定义 VIOLET_HOME 的用户请在对应管理器中关机。静默安装、卸载和自动更新的文件替换阶段均不会代为结束进程。

## 0.8.5 · Android 键鼠映射

升级前先在 Violet 中关停虚拟机，再退出管理器。启动原有 Android 实例时会加载新的多点触控服务。只关闭运行窗口不会重新加载服务。无需重装 Android，也无需向应用安装插件。

1. 在持久化 Android 实例的内嵌运行窗口打开目标应用，进入需要操作的界面。按 **F7** 或打开「… → 键鼠与输入 → 键鼠映射」。编辑器使用打开时的画面快照，应用仍在后台运行。
2. 在目标位置单击，按要绑定的键，或在右栏选择鼠标左键、右键、中键或侧键。拖动标记可重新定位。右键单击标记或按 Delete 删除，Esc 放弃本次修改。
3. 点击「添加 WASD 摇杆」，把圆心拖到应用摇杆中心。用滑块调整半径，范围为画面短边的 3% 至 35%。WASD 支持斜向与反向抵消，按住移动时仍能同时操作其他触点。单个应用最多保存 48 个键位，同一时刻最多 10 个触点。
4. 保存后单击运行画面获取焦点。按住映射键会持续按住相应触点，松开会抬起。按 **F6** 暂停或恢复此应用的映射。输入文字前可先暂停。F5 至 F11 及 Esc 保留给运行窗口。
5. 按 **F10** 开启全局捕获，按 **Esc** 释放。捕获时再次按 F10 会送入客户机。失焦、移动窗口、收起到托盘或画面重连也会解除捕获。鼠标仍使用绝对坐标。

映射按 Android 数据盘标识和应用包名保存在数据目录的 keymaps 子目录中。已有配置时，管理器约每 1.1 秒检查一次前台应用，切换应用后请稍等片刻再操作。识别不到前台应用时会撤销上一组映射。模拟触控通过实例专用的本地 virtio 通道传递。配置不会自动传到其他实例。

触点坐标以 Android 逻辑画面的宽高为基准，窗口缩放与等比黑边不影响位置。应用在横竖屏下重新排列按钮时，可再次按 F7 微调。Android Live、外部 AVD 和 Linux 不提供这套触控映射。

## Android 桌面与性能面板

在「运行窗口」按 F8 或点右侧「显示性能面板」，可在窗口和全屏下查看最近一秒的显示情况。面板不拦截点击，也不会出现在保存的截图和录制里。再按 F8 即可隐藏。

- **接收**表示每秒收到的完整连续帧数。**提交**表示每秒交给 Windows 窗口的位图更新数。RFB 按增量更新批次统计。两者均无法直接代表游戏帧率或显示器实际刷新率。
- **替换**表示新画面到达时被舍弃的旧帧数，**等待**表示尝试提交时所有位图均被占用的次数。MiB/s 表示进入窗口的像素数据速率。静止时没有新画面，数字会降至零。
- 动画时接收和提交都低，可试「显示设置 → 流畅」。接收高而提交约 30 时，请检查是否启用了 30 帧上限。连续显示会按需使用最多 8 块可复用位图，只保留最新一帧待显示。兼容和轻量路径维持 4 块上限。

## Android 自适应显示与连续录制

升级前请先完全关闭虚拟机，再退出管理器。升级后重新启动原来的实例即可加载新版画面和输入服务，无需重新创建实例或重装 Android。单纯关闭运行窗口会让虚拟机继续运行。

在「运行窗口 → … → 画面与录制 → 分辨率与缩放」切换手机、平板、桌面或还原默认时，管理器会重新连接画面并刷新指针坐标。切换时会暂时锁定输入，保留最近一帧，等新画面就绪后再恢复操作。切换同一实例的显示设置、重新连接或按 F5 可继续录制。保留宽高比产生的黑边不响应新点击，拖动到画面外会在边缘释放。

Android 13 的连续画面会在连接时按当前显示比例选择输出尺寸。下表列出 Violet 的三个预设。在 Android 内部自行更改方向后，如仍显示旧比例，请点击「重新连接」。截图保存当前收到的画面，录制沿用开始时的画幅。

| 预设 | Android 逻辑分辨率 | 连续显示 | 流畅 |
| --- | --- | --- | --- |
| 手机 | 720 × 1280 | 720 × 1280 | 540 × 960 |
| 平板 | 1280 × 800 | 1280 × 800 | 960 × 600 |
| 桌面 | 1600 × 900 | 1280 × 720 | 960 × 540 |
| 手机高清 | 1080 × 1920 | 1080 × 1920 | 540 × 960 |
| 桌面 FHD | 1920 × 1080 | 1920 × 1080 | 960 × 540 |
| 桌面 QHD | 2560 × 1440 | 2560 × 1440 | 960 × 540 |
| 平板高清 | 2560 × 1600 | 2560 × 1600 | 960 × 600 |
| 桌面 UHD | 3840 × 2160 | 3840 × 2160 | 960 × 540 |

持久化 Android 的内嵌窗口通过实例专属的本地 virtio 串口读取当前逻辑宽高，发送鼠标移动、点击、拖动和滚轮事件。服务在本次启动的临时系统覆盖层中运行，无需安装 APK，不开放 TCP 端口。Linux、Live 和 Android 启动早期沿用 QEMU 路径。外部窗口、AVD 以及脚本调用的坐标约定保持原样。

## 镜像下载与 TLS

0.8.1 使用 Windows 系统默认 TLS 协商。镜像中心在握手或连接失败时可通过独立的 rustls 通道重试，只允许访问内置目录中的资源及其 HTTPS 重定向。如果 Windows 要求使用代理，或证书验证失败，不会改用直连重试。更新检查沿用 Windows TLS 和更新签名验证。

下载失败后会在 %USERPROFILE%\Downloads 查找同名文件，暂存并核对长度和完整摘要后才会使用。QEMU 使用 SHA-512，系统镜像使用 SHA-256。若保存到了其他目录，点击「本地导入」选择文件。无需更改系统 TLS 设置。

## 离线准备

Windows 11 x64 需要 .NET Framework 4.8、可用的 Windows Hypervisor Platform、系统 tar.exe、7-Zip 和可写 NTFS 目录。可从以下来源准备安装包和所需镜像，使用脚本时请保留文件名。

- [QEMU Windows 20260811](https://qemu.weilnetz.de/w64/2026/qemu-w64-setup-20260811.exe)
- [Alpine virt x86_64 3.25.0](https://dl-cdn.alpinelinux.org/alpine/v3.25/releases/x86_64/alpine-virt-3.25.0-x86_64.iso)
- [Android-x86 9.0-r2 x86_64 ISO](https://sourceforge.net/projects/android-x86/files/Release%209.0/android-x86_64-9.0-r2.iso/download)
- [Bliss OS 16.9.7 FOSS Generic x86_64](https://sourceforge.net/projects/blissos-x86/files/Official/BlissOS16/FOSS/Generic/Bliss-v16.9.7-x86_64-OFFICIAL-foss-20241011.iso/download)（可选，保留完整文件名；SHA-256 为 735cb962ec6bd92b62eb82a812831a38d79a0dfdf12b7973d2d0f7ab001ba68e）

~~~powershell
.\prepare-local.ps1 -Downloads "$HOME\Downloads" -Images Android13
.\VioletDesktop.exe
~~~

不指定 -Images 时只准备 QEMU。可指定 -Images Android13,Android12L,Android9,Android81,UbuntuServer,Xubuntu,Fedora,SystemRescue,Alpine 中所需的项目，或用 -SkipEngine 单独导入镜像。-SevenZip 指定 7z.exe，-RepairEngine 备份后重新解包本地引擎。脚本不更改 Windows 功能。

## 安装、升级与卸载

运行同一安装程序并选择已有目录，升级时仅替换清单里的程序文件。若旧文件有本地修改则中止。卸载保留 data、runtime 及无关文件，重新安装可继续使用。命令行参数为 --install 或 --remove 加绝对目录。安装前退出管理器并停止所有实例，保留重要数据备份。安装程序尚未进行 Windows 代码签名。

「设置 → 版本更新」支持本地目录或 HTTPS 目录，需同时提供 Violet-update.json 和对应的安装程序。默认未配置公共更新源，可选择每次启动时检查。管理器验证内置 RSA 公钥签名和安装包 SHA-256，发现更高版本后需用户确认才会更新。发布端使用 scripts/sign-update.ps1 在 dist/updates-v2 下生成带 keyId 的清单及配套安装包，旧目录保持独立。部署时将这两个文件放在同一目录。私钥由签名账户使用 Windows DPAPI 保护，未随源码或运行版本分发。自行维护版本需另行建立自己的签名密钥，并在构建前替换嵌入公钥。

安装版和便携版均通过 portable.flag 定位程序旁的 data 目录。移除标记后默认使用 %LOCALAPPDATA%\Violet。可用 VIOLET_HOME 指定数据根目录，VIOLET_QEMU 指定 qemu-system-x86_64.exe 的绝对路径。临时目录下的 QMP 路径必须短于 108 个 UTF-8 字节。设置页可检查引擎路径和 WHP。VioletClassic.exe 是保留的简版 Win32 管理器。

升级前关闭原实例，备份整个数据目录。新版可读取旧版状态，Android Live 不会被自动转为持久化。请勿用旧版覆盖新版状态。将 VIOLET_HOME 指向备份副本可隔离试用。ISO 文件和 access 下的密钥不包含在快照内。

## Android 应用与文件

在「应用」页点击应用卡片的更多菜单，可以创建带图标的 Windows 桌面快捷方式。首次读取后，已关机的实例也能查看上次同步的应用。打开应用会自动开机、等待服务、启动应用并检查前台窗口。暂停的实例需先恢复。快捷方式校验原磁盘身份，移动程序、替换磁盘或重建同名实例后请重新创建。首次运行可能显示系统授权窗口。

~~~powershell
$env:VIOLET_EXEC = 'android13'
.\violet.exe app_open --name android13 --package com.android.settings
.\violet.exe app_wait --name android13 --package com.android.settings --timeout 10
.\violet.exe app_foreground --name android13
.\violet.exe app_catalog --name android13 --details labels
~~~

app_open 返回 started、ready_ms、foreground、activity 和 confirmed，保留实例运行。权限弹窗或跨包跳转可能使 confirmed 为 false。UI 根据应用包名识别目标。app_catalog 默认返回基本信息，labels 或 icons 选项最多丰富 256 个包的元数据。icons 还会附带 72 × 72 的 PNG，自动化场景建议优先使用 labels。

推荐先试 Android 13。桌面「应用」页从选中的运行实例读取可启动的系统包和第三方应用。可按名称或包名搜索、收藏、启动、停止、查看版本及主 ABI、卸载第三方应用。优先读取系统提供的应用名和图标，无法读取时使用内置名称或包名。搜索也支持常见中文别名。应用列表保存在 data/catalog 下，以磁盘 ID 隔离。收藏和显示偏好保存在当前工作区 desktop.json。

### 安装应用

在「应用」页选择实例，点击「安装应用」，也可把文件拖到持久化 Android 实例卡片、应用页或运行画面。确认前会列出目标实例、文件名和大小。已关机的实例可直接选择「启动并安装」，系统就绪后继续，完成后保持运行。已暂停的实例需要先恢复。

| 选择的文件 | 安装方式 |
| --- | --- |
| 单个 APK | Android 安装或更新应用 |
| 同一应用的 2 至 32 个 APK | 主包和匹配的配置包通过一次 PackageInstaller 会话提交 |
| 单个 APKS、XAPK 或 APKM | 支持普通 ZIP 格式。优先使用根目录的 universal.apk，否则提交同一目录中的一组 APK |

每个 APK 不超过 512 MiB。外层压缩包及解包后的 APK 合计分别限 2 GiB。压缩包目录最多 1024 项、2 MiB。Violet 使用随机暂存名，逐个校验传输的 SHA-256。系统负责检查签名和分包兼容性。只安装可信来源的应用。

暂不解析 bundletool 的设备选择规则，不自动下载缺失分包。含 OBB、多组变体、分卷、加密或 ZIP64 的包需要另外处理。多架构或多密度包如果不能直接安装，请手动选择匹配的 APK。桌面端负责拆包，CLI 和 MCP 的 apk_install、apk_install_set 仍接收 inbox 中的 APK 文件名。

### 文字和文件

- 在 Android 中选中普通输入框，打开「… → 键鼠与输入 → 替换输入框文字」。按 Ctrl + Shift + V 可把 Windows 剪贴板文字放入预览框，编辑并确认后**替换整个字段**。取消不会发送。支持中文、表情和多行文字，最多 3072 个 UTF-8 字节。仅在主动按快捷键或使用剪贴板传输时读取，不后台同步。临时 DEX 通过 Android 辅助功能写入非密码字段，部分应用会拒绝。不要传入敏感信息。
- 在运行中的持久化 Android 或托管 Alpine 中，点击发送文件或一次拖入 1 至 64 个普通文件，每个 1 字节至 512 MiB。同名文件放在独立子目录。如果想把 APK 当普通文件发送，使用发送按钮。混合拖入时可确认将所有项目作为普通文件发送。
- 在 Android 或 Alpine 打开「… → 应用与文件 → 取回文件」。可按名称和路径搜索，选择可见项，或补充一个完整路径。目录范围为 Android 的 /sdcard/Download/ 或 Alpine 的 /root/Violet/，列表最多 200 项。筛选时保留已勾选的文件。传输期间可在当前文件完成后停止，已完成的文件保留。
- 接收文件保存在 outbox。勾选保留原名时，常见文本、PDF、图片、音视频使用原名，重名自动添加编号。可执行文件、快捷方式、特殊名称、其他未识别类型仍使用随机 .bin 名称。请先核实来源。CLI 和 MCP 的 guest_pull 保持随机 .bin 输出。
- 应用安装、等待 Android、替换文字和文件操作支持可选 if_disk_id。桌面端自动传入所选实例的系统盘 ID，避免同名重建后误操作。

- 原有 Android 13 和 Android 9 两个预设镜像实测均为 SELinux Permissive。仅建议装可信应用并使用测试账号。Bliss OS 的 ARM64 和 ARMv7 最小原生测试通过，Android 9 的 ARMv7 加载失败。不同应用还受图形、授权服务和系统完整性要求影响。

~~~powershell
$env:VIOLET_EXEC = 'android13'
.\violet.exe apk_install_set --name android13 --file base.apk --file split_config.en.apk
.\violet.exe app_catalog --name android13
.\violet.exe app_info --name android13 --package com.android.settings
.\violet.exe android_find --name android13 --text Search
.\violet.exe android_click --name android13 --resource com.android.settings:id/search_bar_title
.\violet.exe android_wait_for --name android13 --resource android:id/search_src_text --timeout 15
.\violet.exe android_set_text --name android13 --text '中文测试'
~~~

以上示例假设已打开 Android 设置，分包文件放在 inbox。查询可以组合 text、resource、description 和 package，前三者至少提供一个，精确匹配。点击使用逻辑区域中心，多项命中必须缩小范围或指定从 0 开始的 index。轮询超时是等待匹配的预算，最后一次系统查询可能额外耗时。

~~~powershell
.\violet.exe instance_create --kind android --name phone --iso android-x86_64-9.0-r2.iso --data-gib 16 --memory-mib 3072
.\violet.exe instance_start --name phone --display embedded
$env:VIOLET_EXEC = 'phone'
.\violet.exe android_wait --name phone --timeout 100
# 先把测试包放在工作区 inbox 中
.\violet.exe apk_install --name phone --file probe.apk
.\violet.exe app_start --name phone --package org.violet.probe
.\violet.exe android_ui --name phone
.\violet.exe guest_push --name phone --file sample.txt
.\violet.exe android_files --name phone
.\violet.exe android_display --name phone --preset native
.\violet.exe instance_stop --name phone
~~~

CLI 创建 Android 时省略 --data-gib 可使用离线 Live。关机后用 instance_persist --name phone --data-gib 16 建立新的空白数据盘，无法恢复已丢弃的 Live 数据。已有 Android SDK AVD 可改用 --avd Pixel_35，不同时传 ISO 或数据盘。AVD 独立开窗并自行管理网络和数据，移除实例仅解除关联。可用 ANDROID_HOME、VIOLET_EMULATOR、VIOLET_ADB 或 ANDROID_AVD_HOME 指定 SDK 路径。

持久化模式从原 ISO 读取内核，启动时仅在临时 initramfs 中加入控制服务。首次格式化要求新盘带有匹配的单次标记。已使用的盘挂载失败时停止启动。控制服务以 Android shell 身份工作，不监听 TCP。默认无网卡。在停机菜单或 CLI 执行 android_network --name phone --network nat 可选用 QEMU 用户模式网络，不添加端口转发，改回 offline 即可断网。老系统联网可能访问主机或局域网，避免使用个人账号。克隆和恢复出的 Android 默认离线。

## 运行控制与性能

运行窗口提供暂停、恢复、进程统计、内嵌显示选项和全屏。暂停会保留内存，关机前需恢复。CLI 对应 instance_pause、instance_resume、instance_stats。统计值为 QEMU 进程的工作集、峰值、累计 CPU 毫秒和进程 I/O，并非 Android 或 Linux 的内部可用内存。

Android 13 向导默认推荐 VirGL / ANGLE，也提供软件渲染选项。两种渲染路径都可使用连续合成画面，Windows 端按需复用位图并优先显示最新完整帧。均衡模式长边最高 1280，流畅模式长边最高 960，原始分辨率按预设协商且最高 3840 × 2160。按需模式提供 VirGL 截图和软件渲染 RFB 回退。Android 9 和 Linux 使用 RFB。可设置 30 或 60 帧每秒的显示上限。底栏每秒更新 WPF 位图提交速率，实际显示受客户机、宿主机和前台合成影响。

### Android 13 实验性 GPU

关机后在实例菜单选择「处理器、内存、图形与声音」，切换到 VirGL / ANGLE。仅支持带独立数据盘的预设 Bliss OS 16，使用内嵌或无界面启动。启动初期要等 Android 就绪才出画面。启动失败、图形异常或应用要求更高 GLES 版本时，关机后改回兼容模式。克隆与恢复默认使用软件渲染。

~~~powershell
.\violet.exe instance_configure --name android13 --graphics virgl
.\violet.exe instance_start --name android13 --display embedded
$env:VIOLET_EXEC = 'android13'
.\violet.exe guest_wait --name android13 --timeout 150
.\violet.exe android_info --name android13
~~~

标准模式使用独立的 virtio 画面通道，按连接时的显示比例传输 RGB24 连续帧，静止时不会重复请求截图。显示设置中可切到按需取帧以跟随逻辑分辨率。轻量模式使用按需取帧并在 Windows 端转换 RGB565。这个版本在测试机上报告 GLES 2.0，软件模式支持的部分应用可能无法在此模式下运行。QEMU 原生显示输出可能记录 0x103 / 0x1203，Violet 直接读取客户机合成画面。受限内容、锁屏与部分应用可能显示黑屏。

资源监控每 2 秒读取进程计数器，最多保留 30 个采样点。工作集是主机进程内存，CPU 用量按时间差折算成核数。进程读写包括显示和控制通信。磁盘、快照占用单独计算，不含 ISO、程序或备份文件。

运行窗口按 F9 录制或停止，保存至 recordings 文件夹。视频为 MJPEG AVI，可在「显示设置」选择 12、24 或 30 帧/秒，默认 12，下一次录制时生效。最长 10 分钟或 512 MiB，仅录客户机画面，无声音。尺寸变化时等比缩放并居中，空白区域填黑。重连期间或画面不足目标帧率时沿用上一帧。连接中断会自动尝试重连一次。录制时切换或拖动标签前请按 F9 停止录制。切换管理页面、暂停或重连失败会结束录制。全屏录制会显示红色边框。异常退出可能留下未封装的 .partial 文件。

关机后的「实例设置 → 声音输出」可启用 DirectSound 播放，默认关闭。命令行使用 instance_configure --name android13 --audio dsound，增大缓冲改成 dsound-buffered，关闭时改成 off。不接入麦克风。播放需要客户机音频驱动和可用的 Windows 输出设备。

## Linux 与弹性磁盘

托管 Alpine 默认离线。关机后在「网络设置」中选择 NAT，可选最多 16 组 TCP 端口映射。左侧是本机端口 1024–65535，右侧是客户机端口 1–65535。仅监听 127.0.0.1，客户机服务应绑定网卡地址或所有接口。映射不会启动服务。NAT 允许客户机访问外网、主机和局域网，只用于可信实例。重新选择离线会清空映射。快照恢复、克隆、备份恢复和 guest_run 均保持离线。管理通道无需网络。

~~~powershell
.\violet.exe linux_network --name alpine-dev --network nat --forwards '18080:8080,13000:3000'
.\violet.exe instance_plan --name alpine-dev
.\violet.exe linux_network --name alpine-dev --network offline
~~~

在「虚拟磁盘」页选择「回收空间」，预估可回收量并确认后执行。关闭所有关联实例后，Violet 独占打开稀疏盘，逐字节检查已分配的 64 KiB 区块，只释放全零区块。不会缩小虚拟容量，也不会把文件系统里所有已删除内容都视作零。每次最多扫描约 512 MiB 已分配区间。CLI 使用 volume_compact --volume 盘名 预估，增加 --action reclaim 才回收。若 next_cursor 有值，继续传入 --cursor 和同一 --disk-id，直到 next_cursor 为 null。中途停止时无需回滚。

「Alpine Linux · 自动安装」只初始化本次新建的系统盘，至少需要 1024 MiB 内存和受信任的 Alpine virt 镜像。创建期间没有网卡和外挂盘，安装成功后才登记实例。原始 ISO 仍用于加载内核与提供离线软件包。普通 Linux 实例使用安装器自行安装，可在运行中或关机后切换或弹出 ISO。普通实例使用 QEMU 用户模式网络。

~~~powershell
.\violet.exe instance_create --kind linux --profile alpine --name worker --installed-gib 2 --iso alpine-virt-3.25.0-x86_64.iso
.\violet.exe instance_create --kind linux --name dev --installed-gib 10 --minimum-gib 20 --iso linux.iso
.\violet.exe instance_configure --name dev --cpu 4 --memory-mib 4096
.\violet.exe volume_create --volume assets --kind shared --size-gib 128
.\violet.exe volume_attach --volume assets --name worker --mode rw
.\violet.exe volume_detach --volume assets --name worker
.\violet.exe volume_attach --volume assets --name worker --mode ro
.\violet.exe volume_attach --volume assets --name dev --mode ro
.\violet.exe volume_clone --volume assets --target local-assets
.\violet.exe volume_grow --volume worker-os --size-gib 8
~~~

- 支持 1 到 40 个英文字母、数字、短横线或下划线，名称自动转为小写，-os 后缀保留给专属盘。Linux 默认一块系统盘，容量为预计安装体积乘 1.5 向上取整，并满足 minimum_gib。默认按 8 GiB 估算，生成 12 GiB 系统盘。尚未自动测算任意 ISO 的安装体积。
- 普通数据盘使用 --kind data。共享盘允许多台只读，写入必须独占。默认空盘接入虚拟硬件后需自行格式化。新建时可选 ext4，Violet 使用隔离的 Alpine 只初始化本次新盘，托管 Alpine 下次启动后将其挂到 /mnt/violet/磁盘名。不同挂载顺序通过设备序列号识别。所有关联实例须关机后再扩容、克隆或变更挂载。稀疏盘按写入分配物理空间，需要监控主机剩余空间。
- 持久化 Android 的 /data 与自动安装 Alpine 的根盘在下次启动时扩展 ext4。托管 ext4 数据盘在下一次以读写模式挂载到托管 Alpine 时扩展。其他外接盘和普通 Linux 需手动处理分区与文件系统。Android 数据盘为 2 到 512 GiB。没有缩容、热插拔或并发写入。
- 关机后可在「快照」保存专属磁盘、CPU、内存和镜像引用，再恢复为新实例。复制已分配区间，属于独立完整副本，每份快照会占用额外物理空间。不会带入外接数据盘、共享盘、运行内存或主机密钥。客户机内的登录状态和设备标识会被复制。

~~~powershell
.\violet.exe instance_clone --name worker --target worker2
.\violet.exe checkpoint_create --name worker --target base
.\violet.exe checkpoint_restore --checkpoint base --target ci
~~~

移除实例会删除专属盘，数据盘、快照和外部 AVD 保留。删除实例、卷和快照时需重复名称确认。instance_force_stop --name NAME --confirm NAME 只用于无响应的交互式 QEMU，可能损坏未写回的数据。MCP 不提供强制关机、改网、删除资源或卸载应用的专用工具。

## 便携备份与恢复

在「快照 → 便携备份」中备份停机实例的专属盘，或备份所有使用者均已关机的数据盘、共享盘。备份单独保存在 backups 目录。跨工作区迁移时将 .violet 文件复制到目标 backups，按 F5 刷新，再校验并恢复为新名称。原镜像需要单独放入 images，外接盘需逐个备份并重新挂载。网络策略、声音、主机密钥、内存和收藏不随备份恢复。系统文件里的账户、密钥和设备标识会随磁盘复制。

~~~powershell
$b = .\violet.exe backup_create --name android13 | ConvertFrom-Json
.\violet.exe backup_verify --file $b.file
.\violet.exe backup_restore --file $b.file --target phone-copy
.\violet.exe backup_create --volume assets
~~~

归档按已分配区间写入，略过全零块，末尾记录前面内容的 SHA-256。恢复时重新校验边界、块顺序、摘要和文件结束位置。文件未加密、未签名。摘要只能检测损坏，恢复前需确认来源可信。创建和恢复持有工作区锁，大盘操作可能暂时阻塞其他管理命令。

## 命令台与 AI Harness

### 连接 Codex 与提交 AI 任务

在「命令台 → AI 任务」选择「复制 Codex 配置」，将复制的 TOML 段落添加到受信任的本机 Codex MCP 配置，然后重新建立连接。[配置示例](examples/ai-mcp.toml)里的路径需要按安装位置修改。配置指定当前安装的 `violet.exe` 和桌面实际使用的工作区。在聊天里让 Codex 调用 `ai_capabilities` 验证连接。此端点只提供 AI 任务工具，原实例管理端点仍使用 `violet mcp`。

### 安装 run-violet Skill

1. 解压安装目录或便携包中的 `examples/run-violet.zip`，也可以下载 [独立 Skill 包](https://github.com/ayr1k/Violet/releases/download/v1.1.3/Violet-1.1.3-run-violet-skill.zip)。
2. 将整个 `run-violet` 目录放进本机 Codex 的个人技能目录。Windows 默认位置为 `%USERPROFILE%\.codex\skills`。保留其中的 `agents` 和 `references`。
3. 按上节注册 Violet MCP。在 Codex 里输入「`$run-violet`，打开 Violet 功能菜单，列出当前会话可直接调用的操作」。Skill 会按当前连接选择操作，并在执行前核对实例和任务范围。

Skill 随附的[完整工具菜单](skills/run-violet/references/tool-menu.md)包含 6 项 AI 任务操作、22 项默认管理操作、34 项经客体授权开放的操作，以及 16 项本地 CLI 操作。

### 执行 AI 后台任务

在镜像中心准备 QEMU，启用 WHP。使用复制出的配置时，首个任务可从镜像目录取得校验过的 Alpine ISO，缺少时会后台下载目录指定的镜像并校验。若需要完全离线，将 `VIOLET_AI_DOWNLOAD` 设为 `"0"`，并提前导入目录指定的 Alpine ISO。

一次任务分配一台临时托管 Alpine，独立于实例库里的虚拟机。队列同时运行一项，最多接受八项。任务使用 1–4 个虚拟 CPU 和 1–4 GiB 内存，QEMU 无窗口、低优先级执行。配置与执行默认共用 600 秒客户机时间，可设置在 1–3600 秒之间。实例准备与启动另计。

| MCP 工具 | 用途 |
| --- | --- |
| `ai_capabilities` | 检查本机 WHP、QEMU、镜像和联网设置 |
| `ai_task_submit` | 传入 `title`、32 位十六进制 `request_id`、可选 `setup` 和 `command`。同一次任务重试时沿用请求 ID |
| `ai_task_list` / `ai_task_status` | 查询阶段、日志、退出码、产物名称和摘要。断开后可以继续按任务 ID 查询 |
| `ai_task_cancel` | 请求取消。看到终态 `cancelled` 时，该任务的虚拟机已关闭 |
| `ai_task_artifact` | 从 `offset=0` 开始，通过 `next_offset` 读取已完成的产物，按 SHA-256 验证拼接结果 |

两个脚本都从客户机的 `$VIOLET_WORKDIR` 开始。配置脚本使用 `export` 设置的变量对执行脚本可见。可以传入工作区 `inbox` 中的一个文件，或使用 `input_base64` 内嵌最多 256 KiB。输入可从 `$VIOLET_INPUT` 读取。将产物写入 `$VIOLET_OUTPUT`，Violet 会核对文件摘要再保存到任务结果目录。可用 `artifact_name` 设置下载文件名。

客户机默认离线。若任务需要联网安装依赖，可以为该本机连接显式设置 `VIOLET_AI_NETWORK = "1"`，再由任务指定 `network = "nat"`。目录镜像下载与客户机联网分别配置。

例如，在聊天里说「启动一台临时 Alpine，计算输入文本的 SHA-256，把结果文件交给我」。运行时可以收起 Violet。任务的日志和产物可以在「AI 任务」中查看，虚拟机磁盘在任务结束后清理。

### 手动命令与现有实例

桌面「命令台」支持运行中或已关机的托管 Alpine、已关机的 Alpine Live，以及运行中的持久化 Android、已连接的 SDK AVD 或已配置 SSH 的 Linux。每次为独立 Shell，需确认后执行。托管 Alpine 在运行时通过本地 virtio 通道执行 root 命令，无需 SSH 或网络。停机状态下的 Alpine 批处理以 root 离线启动、执行、同步和关机，挂载的可写磁盘会保留改动。可从 inbox 选择不超过 16 MiB 的输入文件，客户机通过 $VIOLET_INPUT 读取。将最多 256 KiB 写入 $VIOLET_OUTPUT 可得到带 SHA-256 的 outbox 文件。任务整体时限 90 秒，串口总输出含引导日志与编码后的附件上限为 1 MiB。

~~~powershell
$env:VIOLET_EXEC = 'alpine-dev,android'
.\violet.exe guest_run --name alpine-dev --command 'uname -m; df -h /'
.\violet.exe guest_run --name alpine-dev --file sample.txt --command 'wc -c < "$VIOLET_INPUT" > "$VIOLET_OUTPUT"'
.\violet.exe guest_exec --name android --command 'getprop sys.boot_completed'
.\violet.exe schema
.\violet.exe mcp
~~~

在 examples\mcp.json 中用实际绝对路径替换 command。MCP 通过 stdio 交换逐行 JSON-RPC。Violet 1.1.0 默认提供 22 项实例与磁盘管理工具。在客户端启动前设置 VIOLET_EXEC，逗号分隔实例名，可再提供 34 项按实例检查的客户机工具。CLI、MCP 和桌面须指向相同的工作区。桌面只给单次明确操作启动的子进程传入目标名。

仅将可信客户端接入专用测试工作区。白名单按名称匹配，管理接口仍可创建、克隆、启动、关机和挂载资源。客户机命令能修改数据，包括删除文件。工作区之间用独立 VIOLET_HOME 隔离，避免提供敏感数据、私人 APK 或生产密钥。

- Android 可使用 android_wait、android_status、android_key、android_display、android_swipe、android_text、android_ui 和应用、文件相关命令。android_text 仅支持可打印 ASCII，不接受字面 %s。滑动坐标为 Android 逻辑像素。guest_tap 使用 0 至 10000 的归一化坐标，instance_screen 返回本地 PNG。guest_pull 的 guest_path 必须位于 Android 的 /sdcard/Download/ 或托管 Alpine 的 /root/Violet/ 下。guest_files 可以列出路径。
- SDK AVD 通过 ADB 名称匹配。普通 Linux 可在启动前配置 access\ssh-dev.json，示例为 {"port":2222,"user":"build"}。将专用私钥放进 access\ssh-dev.key，并限制为当前账户可读。客机需预设公钥与 SSH 服务，并将核验过的主机密钥保存到 Windows OpenSSH known_hosts 的 [127.0.0.1]:2222 条目。不同实例使用不同本地端口。SSH 转发仅绑定 127.0.0.1。
- guest_exec 单次命令限 8192 字节，超时 60 秒。持久化 Android 和运行中的托管 Alpine 将两个输出流合并到 stdout，总上限约 1 MiB。SSH 与 ADB 分别保留各流最后 64 KiB，超时或总量超过 8 MiB 停止本地传输，远端任务可能继续。

### Python 自动化示例

需要 Python 3.10 或更新版本，无第三方依赖。示例通过 stdio MCP 运行，按行输出 JSON。仅在隔离实例运行可信脚本，日志可能包含客户机输出。Android 示例针对用户创建的 Android 13 设置界面。

~~~powershell
python examples/violet_harness.py --instance alpine-dev examples/alpine-demo.json
python examples/violet_harness.py --instance android13 --capture-failures examples/android-demo.json
~~~

运行器只会尝试关闭本次启动且进程身份仍匹配的实例。加 --keep 可保留本次启动的实例。步骤包含 tool、可选 args、expect 顶层字段断言和 contains 标准输出断言。遇到失败停止执行并返回非零状态。已启动的实例会保留，操作对客户机有实际影响。MCP 的 apk_install_set 使用 files 字符串数组。

~~~powershell
$env:VIOLET_EXEC = 'worker'
.\violet.exe volume_create --volume cache --kind data --size-gib 4 --ext4-iso alpine-virt-3.25.0-x86_64.iso
.\violet.exe volume_attach --name worker --volume cache --mode rw
.\violet.exe instance_start --name worker --display embedded
.\violet.exe guest_wait --name worker
.\violet.exe guest_exec --name worker --command 'df -h /mnt/violet/cache'
.\violet.exe guest_push --name worker --file sample.txt
.\violet.exe guest_files --name worker
.\violet.exe instance_stop --name worker
~~~

### 并发回归和临时副本

~~~powershell
python examples/violet_harness.py --instance android13 --instance android --jobs 2 --repeat 2 --capture-failures --report reports-android examples/android-launch.json
.\violet.exe checkpoint_create --name alpine-dev --target baseline
python examples/violet_harness.py --checkpoint baseline --copies 2 --jobs 2 --repeat 2 --quiet --report reports-linux examples/alpine-demo.json
~~~

报告目录必须是新目录，包含 results.json 和 junit.xml。每个实例只串行重复已通过的流程，失败后跳过该实例的后续重复，其他实例继续。--quiet 省略工具输出和错误正文。--capture-failures 会把客户机截图保存在 screens 中，可能含敏感数据。

--checkpoint 每轮从指定快照恢复独立磁盘，默认离线且不继承外接盘。每个临时实例使用随机名。结束后按进程创建时间尝试关机，并校验原始磁盘 ID 后移除测试实例。--preserve-failures 可保留失败副本。遇到异常退出、仍在运行或磁盘已变更时，请通过 inventory 查看遗留实例。脚本只对受信任的测试快照使用，完整副本会占用实际空间。

## 构建和复核

使用 Windows x64、Rust stable MSVC、.NET Framework 4.8 编译器和 Cargo.lock。

~~~powershell
.\scripts\build.ps1
.\scripts\test-exchange.ps1
cargo fmt --check
cargo test --locked --release
cargo clippy --locked --release --all-targets --all-features -- -D warnings
.\scripts\setup.ps1
.\scripts\test-setup.ps1
~~~

scripts/text-helper.py、scripts/catalog-helper.py 和 scripts/pointer-helper.py 分别生成文本输入、应用图标读取和鼠标事件所用的内置 DEX。源码包含可选 Wry 原型，不随运行包分发。scripts/test-apk.py 用 Python、JDK 17+ 和一次性签名密钥生成无权限的测试 Activity。详细验收步骤和限制见 VALIDATION.md，第三方 Rust 许可见运行包 THIRD-PARTY.txt。
