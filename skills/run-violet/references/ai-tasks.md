# 临时 Alpine 后台任务

## 适用范围

用 `violet.exe ai-mcp` 连接这台 Windows 电脑上的 Violet 1.1.0，以临时、无窗口、低优先级的托管 Alpine 执行命令。适合隔离测试、日志或文本处理、小型构建、校验，以及用户提供脚本的一次性运算。任务具有独立工作区，结束后关闭并清理私有虚拟机，保留任务记录、日志尾部和已取回产物。现有 Linux、Android 或桌面操作参见[客体与文件](android-files.md)。

本版本同时运行一项任务，总共最多接受八项未完成任务。每项可使用 1–4 vCPU、1024–4096 MiB 内存。配置与命令合计的超时默认为 600 秒，可设 1–3600 秒，实例准备和启动时间另计。

## 从一句话到结果

1. 调用 `ai_capabilities`。检查 `ready`、`engine_ready`、`whp`、`media_cached`、`media_download` 和 `guest_network`。有缺项时按[诊断](virtual-machines.md#诊断与连接)补齐，保留执行器的权限边界。
2. 生成一条 32 位小写十六进制 `request_id`，调用 `ai_task_submit`。参数包括 `title`、必填 `command` 和可选 `setup`。同一次请求在结果未知时沿用 ID 与原参数重试。需要换命令或从头重跑时用新 ID。
3. 两阶段按 Alpine POSIX sh 编写，用 `$VIOLET_WORKDIR` 工作。配置阶段用 `export` 将变量带到命令阶段。用 `input_base64` 内嵌至多 256 KiB 的确切字节，或用 `input_file` 指定同一 `VIOLET_HOME` 的 inbox 文件名。两种方式择一，脚本从 `$VIOLET_INPUT` 读取。需要回传文件时把一个文件写到 `$VIOLET_OUTPUT`，通过 `artifact_name` 指定末级文件名。多文件可在客体内按任务需要先打包。
4. 用提交返回的 `id` 作为 `ai_task_status.task_id`。关注 `phase`、`terminal`、`exit_code`、`log_tail` 和错误。终态为 `succeeded`、`failed`、`cancelled` 或 `interrupted`。执行失败时先读实际错误和日志。重连后沿用任务 ID 继续查询。
5. 如果状态发布了产物，调用 `ai_task_artifact`，从 `offset=0` 开始，每次沿用 `next_offset`，直到为空。每段分别解码 Base64 后按请求顺序拼接。把拼接结果的总字节数和 SHA-256 与返回的元数据核对后，交付实际文件。

只要求后台提交时，返回任务 ID 和当前阶段。要求等待或交付时，轮询到终态。任务列表可用 `ai_task_list`。需要取消时，先确认任务 ID，然后 `ai_task_cancel`，通过终态确认结果。

## 依赖与网络

QEMU 和 WHP 属于宿主机。Alpine ISO 可预先从镜像中心导入。同一连接配置的 `VIOLET_AI_DOWNLOAD=1` 允许采用目录中的固定 ISO 下载并校验。宿主下载镜像和客户机联网分别控制。客户机默认 `offline`。用户需要联网时，确认当前连接已允许 `VIOLET_AI_NETWORK=1` 再提交 `network=nat`。

## 端到端验收示例

用全新的任务 ID 调用 `ai_task_submit`。示例中的输入是 3 字节的 `abc`。

```json
{
  "request_id": "e48ee7296d7b42d699af1083da4cef64",
  "title": "核对 Alpine 配置、输入与产物回传",
  "setup": "export VIOLET_TEST_READY=1",
  "command": "test \"$VIOLET_TEST_READY\" = 1 && test \"$(wc -c < \"$VIOLET_INPUT\")\" = 3 && test \"$(cat \"$VIOLET_INPUT\")\" = abc && sha256sum \"$VIOLET_INPUT\" | cut -d ' ' -f 1 > \"$VIOLET_OUTPUT\"",
  "input_base64": "YWJj",
  "artifact_name": "sha256.txt"
}
```

校验成功终态、退出码 0 和回传文本摘要 `ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad`。产物文件自身的 SHA-256 由 `ai_task_artifact` 返回，单独核对拼接后的文件。
