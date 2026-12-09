use super::*;
use std::io::{BufRead, Write};
pub fn exec_enabled(name: &str) -> bool {
    std::env::var("VIOLET_EXEC")
        .is_ok_and(|s| s.split(',').any(|v| v.trim().eq_ignore_ascii_case(name)))
}
fn tool(name: &str, desc: &str, fields: &str) -> Value {
    let mut props = json!({});
    let mut req = vec![];
    for item in fields.split_whitespace() {
        let k = item.trim_end_matches('?');
        if !item.ends_with('?') {
            req.push(k)
        }
        props[k] = match k {
            "cursor" | "index" | "timeout" | "cpu" | "memory_mib" | "installed_gib"
            | "data_gib" | "minimum_gib" | "size_gib" | "offset" | "limit" => {
                json!({"type":"integer","minimum":0})
            }
            "kind" if name == "instance_create" => {
                json!({"type":"string","enum":["linux","android"]})
            }
            "kind" => json!({"type":"string","enum":["shared","data"]}),
            "media_mode" => json!({"type":"string","enum":["install","live"]}),
            "boot_order" | "next_boot" => json!({"type":"string","enum":["auto","disk","cdrom"]}),
            "after_install" => json!({"type":"string","enum":["ask","auto","keep"]}),
            "operation" if name == "instance_optical" => {
                json!({"type":"string","enum":["status","mount","eject","finish","continue","live","next","review"]})
            }
            "profile" => json!({"type":"string","enum":["alpine"]}),
            "names" => {
                json!({"type":"array","items":{"type":"string"},"minItems":1,"maxItems":256,"uniqueItems":true})
            }
            "files" => {
                json!({"type":"array","items":{"type":"string"},"minItems":2,"maxItems":32,"uniqueItems":true})
            }
            "details" if name == "app_foreground" => json!({"type":"string","enum":["keymap"]}),
            "details" => json!({"type":"string","enum":["basic","labels","icons"]}),
            "action" => json!({"type":"string","enum":["estimate","reclaim"]}),
            "graphics" => json!({"type":"string","enum":["software","virgl"]}),
            "audio" => json!({"type":"string","enum":["off","dsound","dsound-buffered"]}),
            "network" => json!({"type":"string","enum":["offline","nat"]}),
            "linux_cpu" => json!({"type":"string","enum":["whpx","fedora_whpx","compatibility"]}),
            "clipboard" => json!({"type":"string","enum":["off","shared"]}),
            "linux_files" => json!({"type":"string","enum":["off","shared"]}),
            "preset" => {
                json!({"type":"string","enum":["native","phone","tablet","desktop","phone_fhd","fhd","qhd","tablet_qhd","uhd"]})
            }
            "duration_ms" => json!({"type":"integer","minimum":50,"maximum":5000}),
            "display" => json!({"type":"string","enum":["window","headless","embedded"]}),
            "x" | "y" | "end_x" | "end_y" => json!({"type":"integer","minimum":0,"maximum":10000}),
            "mode" => json!({"type":"string","enum":["ro","rw"]}),
            _ => json!({"type":"string"}),
        }
    }
    json!({"name":name,"description":desc,"inputSchema":{"type":"object","properties":props,"required":req,"additionalProperties":false}})
}
pub fn tools() -> Vec<Value> {
    vec![
        tool(
            "ai_capabilities",
            "Check whether this Windows computer can run private Alpine AI tasks and which networking policy is available.",
            "",
        ),
        tool(
            "ai_task_submit",
            "Create a private Alpine VM, boot headless, run optional setup and then a shell command in the VM, collect $VIOLET_OUTPUT and stop the VM. Returns a task ID immediately. Use a unique 32-hex request_id and reuse it for retries. input_file is a filename in Violet inbox; input_base64 is an alternative for small input. Network defaults to offline. Use ai_task_status to follow progress.",
            "request_id title command setup? input_file? input_base64? artifact_name? cpu? memory_mib? timeout? network?",
        ),
        tool(
            "ai_task_list",
            "List the most recent background tasks from this Violet workspace.",
            "",
        ),
        tool(
            "ai_task_status",
            "Get a background task's phase, log tail, exit code and artifact metadata.",
            "task_id",
        ),
        tool(
            "ai_task_cancel",
            "Request cancellation of a background task and shutdown of its private instance. Poll until a terminal result.",
            "task_id",
        ),
        tool(
            "ai_task_artifact",
            "Read a verified task artifact in base64 chunks. Use next_offset and the published SHA-256 to reassemble it.",
            "task_id offset? limit?",
        ),
        tool(
            "inventory",
            "List local instances, volumes, media and engine readiness. Optionally read the live pause state of one named instance.",
            "name?",
        ),
        tool(
            "state_recover",
            "Recover a missing or unparseable index from its verified mirror. Desktop/CLI only.",
            "confirm",
        ),
        tool(
            "resource_usage",
            "Read host RAM, storage and cumulative CPU / I/O counters of running engines without opening QMP. Compare matching pid + born across samples.",
            "",
        ),
        tool(
            "host_probe",
            "Execute an isolated 7-byte guest on Windows Hypervisor Platform.",
            "",
        ),
        tool(
            "backup_create",
            "Save a stopped instance private disk or offline data volume to backups/. Provide exactly one source. CLI only.",
            "name? volume?",
        ),
        tool(
            "backup_verify",
            "Verify a .violet file under backups/ without writing a disk. CLI only.",
            "file",
        ),
        tool(
            "backup_restore",
            "Restore a verified local backup to a new target. Never overwrite. CLI only.",
            "file target",
        ),
        tool(
            "instance_create",
            "Linux: blank sparse OS disk sized from installed GiB (default 8) and optional ISO filename. Set profile=alpine with the Alpine virt ISO to provision a persistent offline root on a new disk. Android: link an AVD or supply a Bliss OS 16 or Android-x86 ISO. Set data_gib (2..512) for persistent storage and APK tools.",
            "name kind cpu? memory_mib? installed_gib? minimum_gib? iso? avd? data_gib? profile? graphics? media_mode?",
        ),
        tool(
            "instance_persist",
            "Convert a stopped Live Android-x86 profile to persistent storage. Creates a new empty disk.",
            "name data_gib?",
        ),
        tool(
            "linux_network",
            "Managed Alpine only, stopped. NAT with optional TCP mappings e.g. 18080:80,13000:3000 on 127.0.0.1. CLI only.",
            "name network forwards?",
        ),
        tool(
            "android_network",
            "Set offline (default) or opt-in user NAT while stopped. CLI only.",
            "name network",
        ),
        tool(
            "android_display",
            "Set effective Android display size and density. Use native to reset.",
            "name preset",
        ),
        tool(
            "android_files",
            "List up to 200 files in Android Downloads.",
            "name",
        ),
        tool(
            "android_swipe",
            "Swipe between Android logical pixel coordinates, duration 50..5000 ms.",
            "name x y end_x end_y duration_ms?",
        ),
        tool(
            "android_set_text",
            "Replace the focused, enabled, editable non-password field with UTF-8 text (up to 3072 bytes). Uses Android accessibility, no host clipboard. Avoid secrets.",
            "name text if_disk_id?",
        ),
        tool(
            "android_text",
            "Type simple printable ASCII into the focused Android field. No control characters or literal %s.",
            "name text",
        ),
        tool(
            "android_find",
            "Find visible non-password nodes by exact text, resource ID or accessible description. All supplied filters must match.",
            "name text? resource? description? package?",
        ),
        tool(
            "android_click",
            "Tap the enabled match center in Android logical pixels. Require one match unless a zero-based index is supplied. Optional polling up to 120 s.",
            "name text? resource? description? package? index? timeout?",
        ),
        tool(
            "android_wait_for",
            "Wait for matching UI nodes. Supply text, resource or description. Default 15 s, maximum 120 s.",
            "name text? resource? description? package? timeout?",
        ),
        tool(
            "app_catalog",
            "List Android apps. Optional labels or icons (72px PNG in base64) for up to 256 packages.",
            "name details? if_disk_id? if_birth?",
        ),
        tool(
            "app_open",
            "Boot or reuse persistent Android, wait for readiness, launch and report foreground confirmation. Optional disk_id rejects a replacement instance. Leaves it running.",
            "name package timeout? disk_id?",
        ),
        tool(
            "app_foreground",
            "Read Android foreground package and activity. With details=keymap report package, logical size and touch capability.",
            "name details? if_disk_id?",
        ),
        tool(
            "app_wait",
            "Wait for an exact Android foreground package, default 15s and maximum 120s.",
            "name package timeout?",
        ),
        tool(
            "android_info",
            "Probe Android SDK, native bridge, security mode, graphics, audio and display.",
            "name if_disk_id? if_birth?",
        ),
        tool(
            "android_ui",
            "Read the current Android UI Automator hierarchy as XML. No host file is created.",
            "name",
        ),
        tool(
            "android_status",
            "Check Android readiness, ABI, OS version and /data capacity.",
            "name",
        ),
        tool(
            "apk_install_set",
            "Install one split Android application in a PackageInstaller session. Pass 2..32 inbox APK filenames (base plus all matching splits), 512 MiB per file.",
            "name files if_disk_id?",
        ),
        tool(
            "apk_install",
            "Install or update an APK from the workspace inbox. Filename only.",
            "name file if_disk_id?",
        ),
        tool(
            "guest_wait",
            "Wait for a persistent Android or managed Alpine local agent. Default 90 seconds.",
            "name timeout?",
        ),
        tool(
            "guest_share_list",
            "List relative file paths under Violet/Shared for managed Alpine or persistent Android.",
            "name if_disk_id?",
        ),
        tool(
            "guest_share_push",
            "Copy a staged file under Violet/Shared with relative directories. Never replace existing files.",
            "name file relative if_disk_id?",
        ),
        tool(
            "android_clipboard_get",
            "Read plain text from the Android clipboard once. CLI only.",
            "name if_disk_id? if_birth?",
        ),
        tool(
            "android_clipboard_set",
            "Write plain text to the Android clipboard once. CLI only.",
            "name text if_disk_id? if_birth?",
        ),
        tool(
            "linux_clipboard_get",
            "Read plain text from the logged-in Linux desktop. Desktop/CLI only.",
            "name if_disk_id if_birth",
        ),
        tool(
            "linux_clipboard_set",
            "Write plain text to the logged-in Linux desktop. Desktop/CLI only.",
            "name text if_disk_id if_birth",
        ),
        tool(
            "guest_files",
            "List up to 200 files in Android Downloads or managed Alpine /root/Violet.",
            "name if_disk_id?",
        ),
        tool(
            "guest_push",
            "Send a file from inbox to Android Downloads/Violet or running managed Alpine /root/Violet. Returns guest_path and SHA-256.",
            "name file filename? if_disk_id?",
        ),
        tool(
            "guest_pull",
            "Copy a file under /sdcard/Download or Alpine /root/Violet into a new outbox file. Returns the local path and SHA-256.",
            "name guest_path if_disk_id?",
        ),
        tool(
            "android_wait",
            "Wait for a persistent Android guest to finish booting (timeout in seconds, default 90, max 180).",
            "name timeout? if_disk_id? if_birth?",
        ),
        tool(
            "instance_force_stop",
            "Emergency power off a QEMU instance, risking data loss. Repeat name in confirm. CLI only.",
            "name confirm if_birth?",
        ),
        tool(
            "app_list",
            "List installed third-party Android packages.",
            "name",
        ),
        tool(
            "app_info",
            "Inspect the installed version, primary ABI, target SDK, split count and main process state of an Android package.",
            "name package if_disk_id? if_birth?",
        ),
        tool(
            "app_start",
            "Launch Android package using its launcher activity.",
            "name package",
        ),
        tool(
            "app_stop",
            "Stop a running Android package.",
            "name package if_disk_id? if_birth?",
        ),
        tool(
            "app_remove",
            "Uninstall Android package and its data, repeat package in confirm. CLI only.",
            "name package confirm if_disk_id? if_birth?",
        ),
        tool(
            "android_key",
            "Send home, back, recent, volume_up, volume_down or power.",
            "name key",
        ),
        tool(
            "instance_pause",
            "Pause guest CPU execution in QEMU. Keeps process and memory allocated.",
            "name if_birth?",
        ),
        tool(
            "instance_resume",
            "Resume paused QEMU guest. Idempotent while running.",
            "name if_birth?",
        ),
        tool(
            "instance_stats",
            "Sample verified VM process counters (CPU ms, I/O and resident bytes) and QMP status.",
            "name",
        ),
        tool(
            "instances_configure",
            "Apply the same CPU and RAM settings to all named stopped instances in one transaction.",
            "names cpu memory_mib",
        ),
        tool(
            "instance_settings",
            "Atomically save all stopped VM settings. Desktop/CLI only.",
            "name cpu memory_mib audio? graphics? linux_video? linux_cpu? clipboard? linux_files? network? forwards? iso? if_disk_id? media_mode? boot_order? next_boot? after_install?",
        ),
        tool(
            "instance_configure",
            "Stopped instance resources, playback (dsound or dsound-buffered) and optional experimental VirGL on persistent Bliss 16 (embedded/headless only).",
            "name cpu? memory_mib? audio? graphics?",
        ),
        tool(
            "instance_media",
            "Set Linux ISO filename from images/ or eject with an empty string, while stopped.",
            "name iso",
        ),
        tool(
            "instance_optical",
            "Inspect or change a generic Linux optical drive and installation state. Desktop/CLI only.",
            "name operation if_disk_id if_birth? iso? next_boot? expected_iso?",
        ),
        tool(
            "instance_plan",
            "Render engine command and missing dependencies without launching.",
            "name",
        ),
        tool(
            "instance_start",
            "Start a configured local VM. Guest readiness is separate.",
            "name display? if_disk_id?",
        ),
        tool(
            "instance_stop",
            "Request shutdown (Android Live ends immediately and discards session data). Check inventory for completion. Optional if_birth matches the exact process birth token as a decimal string.",
            "name if_birth?",
        ),
        tool(
            "instance_clone",
            "Clone a stopped private system or Android disk into an independent new instance without external attachments.",
            "name target",
        ),
        tool(
            "checkpoint_create",
            "Offline snapshot of the private system or Android data disk and profile. External volumes are excluded.",
            "name target",
        ),
        tool(
            "checkpoint_restore",
            "Create a new instance from a snapshot. Never overwrites an existing instance.",
            "checkpoint target",
        ),
        tool(
            "checkpoint_remove",
            "Delete a named checkpoint, CLI only.",
            "checkpoint confirm",
        ),
        tool(
            "volume_clone",
            "Clone a stopped data or shared disk into an unattached private data disk.",
            "volume target",
        ),
        tool(
            "volume_create",
            "Create a sparse data or shared disk. Optional ext4_iso: Alpine virt ISO filename to initialize a NEW ext4 disk for automatic mounts on managed Alpine.",
            "volume kind size_gib ext4_iso?",
        ),
        tool(
            "volume_attach",
            "Attach to stopped Linux VM. Shared defaults to multi-reader ro; rw requires exclusivity.",
            "name volume mode?",
        ),
        tool(
            "volume_detach",
            "Detach a non-system disk without deleting it.",
            "name volume",
        ),
        tool(
            "volume_grow",
            "Expand an offline volume. Guest filesystem growth is separate.",
            "volume size_gib",
        ),
        tool(
            "instance_remove",
            "Remove stopped instance and Linux system disk; preserve data volumes/AVD. Repeat name in confirm. Optional if_disk_id prevents removal after replacement.",
            "name confirm if_disk_id?",
        ),
        tool(
            "volume_compact",
            "Inspect up to 512 MiB of allocated extents. action=reclaim releases exclusively locked zero pages. Repeat with disk_id and cursor=next_cursor until null. CLI only.",
            "volume action? cursor? disk_id?",
        ),
        tool(
            "volume_remove",
            "Permanently remove a detached data disk. Repeat volume in confirm.",
            "volume confirm",
        ),
        tool(
            "guest_run",
            "Boot a stopped Alpine virt ISO or managed Alpine system offline. Run as root, sync and shut down. Attached writable disks persist. Optional inbox file (max 16 MiB) is available as $VIOLET_INPUT. Write up to 256 KiB to $VIOLET_OUTPUT for a verified outbox artifact.",
            "name command file?",
        ),
        tool(
            "instance_screen",
            "Capture the running QEMU guest to a local PNG and return its path.",
            "name",
        ),
        tool(
            "guest_tap",
            "Click the QEMU guest. Use normalized coordinates 0..10000 from top left, center (5000,5000).",
            "name x y",
        ),
        tool(
            "guest_key",
            "Send a single QEMU key such as tab, ret, esc, up or down.",
            "name key",
        ),
        tool(
            "guest_exec",
            "Execute via local Android/Alpine agent, ADB or Linux SSH in an explicitly allowlisted guest. Up to 60 seconds.",
            "name command if_disk_id? if_birth?",
        ),
    ]
}
pub fn validate(op: &str, v: &Value) -> Result<()> {
    let t = tools()
        .into_iter()
        .find(|t| t["name"] == op)
        .context("unknown tool")?;
    let schema = &t["inputSchema"];
    for k in schema["required"].as_array().unwrap() {
        ensure!(v.get(k.as_str().unwrap()).is_some(), "missing {k}")
    }
    for (k, val) in v.as_object().context("expected JSON object")? {
        let prop = &schema["properties"][k];
        ensure!(!prop.is_null(), "unknown field {k}");
        ensure!(
            if prop["type"] == "integer" {
                val.is_u64()
            } else if prop["type"] == "array" {
                val.as_array().is_some_and(|xs| {
                    (prop["minItems"].as_u64().unwrap()..=prop["maxItems"].as_u64().unwrap())
                        .contains(&(xs.len() as u64))
                        && xs.iter().all(Value::is_string)
                        && xs
                            .iter()
                            .filter_map(Value::as_str)
                            .map(str::to_lowercase)
                            .collect::<std::collections::BTreeSet<_>>()
                            .len()
                            == xs.len()
                })
            } else {
                val.is_string()
            },
            "wrong type: {k}"
        );
        if let Some(list) = prop["enum"].as_array() {
            ensure!(list.contains(val), "invalid {k}")
        }
    }
    Ok(())
}
fn allowed(op: &str) -> bool {
    match op {
        "backup_create"
        | "backup_verify"
        | "backup_restore"
        | "instance_remove"
        | "volume_compact"
        | "volume_remove"
        | "checkpoint_remove"
        | "app_remove"
        | "instance_force_stop"
        | "state_recover"
        | "instance_settings"
        | "instance_optical"
        | "linux_network"
        | "android_network"
        | "android_clipboard_get"
        | "linux_clipboard_get"
        | "linux_clipboard_set"
        | "android_clipboard_set" => false,
        "app_open" | "app_foreground" | "app_wait" | "app_info" | "apk_install_set"
        | "guest_share_list" | "guest_share_push" | "guest_wait" | "guest_files"
        | "android_set_text" | "android_find" | "android_click" | "android_wait_for"
        | "app_catalog" | "android_info" | "android_display" | "android_swipe" | "android_text"
        | "android_ui" | "android_files" | "android_wait" | "guest_pull" | "android_status"
        | "apk_install" | "guest_push" | "app_list" | "app_start" | "app_stop" | "android_key"
        | "instance_screen" | "guest_run" | "guest_tap" | "guest_key" | "guest_exec" => {
            std::env::var("VIOLET_EXEC").is_ok_and(|s| !s.trim().is_empty())
        }
        _ => true,
    }
}
fn fault(id: &Value, code: i32, msg: &str) -> Value {
    json!({"jsonrpc":"2.0","id":id,"error":{"code":code,"message":msg}})
}
pub fn request(store: &Store, v: Value) -> Option<Value> {
    request_with_mode(store, v, false)
}
fn request_with_mode(store: &Store, v: Value, ai: bool) -> Option<Value> {
    let id = &v["id"];
    if v["jsonrpc"] != "2.0"
        || !v["method"].is_string()
        || !(id.is_null() || id.is_string() || id.is_number())
    {
        return Some(fault(id, -32600, "Invalid request"));
    }
    v.get("id")?;
    let p = &v["params"];
    let r = match v["method"].as_str()? {
        "initialize" => {
            let supported = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
            let version = p["protocolVersion"]
                .as_str()
                .filter(|s| supported.contains(s))
                .unwrap_or(supported[0]);
            json!({"protocolVersion":version,"serverInfo":{"name":if ai {"violet-ai"} else {"violet"},"version":env!("CARGO_PKG_VERSION")},"capabilities":{"tools":{}}})
        }
        "ping" => json!({}),
        "tools/list" => {
            json!({"tools":tools().into_iter().filter(|t|allowed_in(t["name"].as_str().unwrap(),ai)).collect::<Vec<_>>()})
        }
        "tools/call" => {
            let Some(op) = p["name"]
                .as_str()
                .filter(|s| allowed_in(s, ai) && tools().iter().any(|t| t["name"] == *s))
            else {
                return Some(fault(id, -32602, "Unknown or disabled tool"));
            };
            let args = p.get("arguments").cloned().unwrap_or_else(|| json!({}));
            match store.call(op, args) {
                Ok(data) if op == "instance_screen" => {
                    use base64::{Engine, engine::general_purpose::STANDARD};
                    let mut parts = vec![json!({"type":"text","text":data.to_string()})];
                    if let Some(p) = data["path"].as_str()
                        && fs::metadata(p).is_ok_and(|m| m.len() <= 4 * 1024 * 1024)
                        && let Ok(bytes) = fs::read(p)
                        && bytes.starts_with(b"\x89PNG\r\n\x1a\n")
                    {
                        parts.push(json!({"type":"image","mimeType":"image/png","data":STANDARD.encode(bytes)}));
                    }
                    json!({"isError":false,"content":parts,"structuredContent":data})
                }
                Ok(data) => {
                    json!({"isError":false,"content":[{"type":"text","text":data.to_string()}],"structuredContent":data})
                }
                Err(e) => {
                    json!({"isError":true,"content":[{"type":"text","text":format!("{e:#}")}]})
                }
            }
        }
        _ => return Some(fault(id, -32601, "Method not found")),
    };
    Some(json!({"jsonrpc":"2.0","id":id,"result":r}))
}
fn allowed_in(op: &str, ai: bool) -> bool {
    if ai {
        op.starts_with("ai_")
    } else {
        !op.starts_with("ai_") && allowed(op)
    }
}
pub fn serve(store: &Store) -> Result<()> {
    serve_with_mode(store, false)
}
pub fn serve_ai(store: &Store) -> Result<()> {
    serve_with_mode(store, true)
}

#[test]
fn ai_endpoint_is_separate_from_instance_management() {
    let ai: Vec<_> = tools()
        .into_iter()
        .filter_map(|tool| {
            tool["name"]
                .as_str()
                .filter(|name| allowed_in(name, true))
                .map(str::to_owned)
        })
        .collect();
    assert_eq!(ai.len(), 6);
    assert!(
        ai.iter()
            .all(|name| name.starts_with("ai_") && !allowed_in(name, false))
    );
    for name in [
        "inventory",
        "instance_create",
        "instance_stop",
        "guest_exec",
        "guest_pull",
    ] {
        assert!(!allowed_in(name, true));
    }
}

fn serve_with_mode(store: &Store, ai: bool) -> Result<()> {
    let mut input = std::io::stdin().lock();
    let mut out = std::io::stdout().lock();
    use std::io::Read;
    loop {
        let mut buf = Vec::new();
        if (&mut input).take(1_048_577).read_until(b'\n', &mut buf)? == 0 {
            break;
        }
        ensure!(buf.len() <= 1_048_576, "message too long");
        let response = match serde_json::from_slice(&buf) {
            Ok(v) => request_with_mode(store, v, ai),
            Err(_) => Some(fault(&Value::Null, -32700, "Parse error")),
        };
        if let Some(v) = response {
            serde_json::to_writer(&mut out, &v)?;
            writeln!(out)?;
            out.flush()?
        }
    }
    Ok(())
}

#[cfg(test)]
mod viodroid_tests {
    use super::*;

    #[test]
    fn guarded_android_requests_accept_both_identity_tokens() {
        for (op, mut args) in [
            ("android_wait", json!({"timeout":150})),
            ("guest_exec", json!({"command":"id"})),
            ("android_info", json!({})),
            ("app_catalog", json!({"details":"icons"})),
            ("app_info", json!({"package":"org.example.app"})),
            ("app_stop", json!({"package":"org.example.app"})),
            (
                "app_remove",
                json!({"package":"org.example.app","confirm":"org.example.app"}),
            ),
        ] {
            args["name"] = json!("viodroid");
            validate(op, &args).unwrap();
            args["if_disk_id"] = json!("0123456789abcdef0123456789abcdef");
            args["if_birth"] = json!("134000000000000000");
            validate(op, &args).unwrap();
            args["if_birth"] = json!(42);
            assert!(validate(op, &args).is_err());
        }
        assert!(
            validate(
                "app_info",
                &json!({"name":"viodroid","package":"org.example.app","confirm":null})
            )
            .is_err()
        );
        assert!(
            validate(
                "app_remove",
                &json!({"name":"viodroid","package":"org.example.app"})
            )
            .is_err()
        );
    }
}
