use super::*;
use agent::{exec, pull, send};
use base64::{Engine, engine::general_purpose::STANDARD};
use std::time::{Duration, Instant};
pub fn private(i: &Instance) -> bool {
    i.kind == "android" && i.iso.is_some() && !i.disks.is_empty()
}
pub fn provision(store: &Store, s: &mut State, n: &str, gib: u64) -> Result<PathBuf> {
    ensure!((2..=512).contains(&gib), "Android data size: 2..512 GiB");
    let i = s.instances.get_mut(n).context("unknown instance")?;
    idle(i)?;
    ensure!(
        i.kind == "android" && i.iso.is_some() && i.disks.is_empty(),
        "requires stopped Android Live instance"
    );
    let name = format!("{n}-os");
    ensure!(!s.volumes.contains_key(&name), "disk name taken");
    let id = uid();
    let path = store.path(&id);
    disk::create(&path, gib)?;
    if let Err(e) = disk::stamp(&path, &id) {
        let _ = fs::remove_file(&path);
        return Err(e);
    }
    i.disks.insert(name.clone(), "rw".into());
    s.volumes.insert(
        name,
        Volume {
            kind: "android".into(),
            ext4: false,
            size_gib: gib,
            id,
        },
    );
    Ok(path)
}
// Append one small newc initramfs segment. Never edit or unpack the source ISO.
fn member(buf: &mut Vec<u8>, name: &str, body: &[u8]) -> Result<()> {
    let fields = [
        51,
        0o100755,
        0,
        0,
        1,
        0,
        body.len(),
        0,
        0,
        0,
        0,
        name.len() + 1,
        0,
    ];
    buf.extend_from_slice(b"070701");
    for n in fields {
        write!(buf, "{n:08x}")?;
    }
    buf.extend_from_slice(name.as_bytes());
    buf.push(0);
    buf.resize(buf.len().next_multiple_of(4), 0);
    buf.extend_from_slice(body);
    buf.resize(buf.len().next_multiple_of(4), 0);
    Ok(())
}
pub fn overlay(initrd: &Path, id: &str) -> Result<()> {
    let script = agent::script(include_str!("android-init.sh"))
        .replace("\r\n", "\n")
        .replace("@DISK@", id);
    let mut archive = Vec::new();
    member(&mut archive, "scripts/99-violet", script.as_bytes())?;
    let pointer = STANDARD.decode(include_str!("pointer-helper.b64").trim())?;
    member(&mut archive, "violet-pointer.dex", &pointer)?;
    member(&mut archive, "TRAILER!!!", &[])?;
    let mut file = OpenOptions::new().append(true).open(initrd)?;
    let length = file.metadata()?.len() as usize;
    file.write_all(&[0; 3][..length.next_multiple_of(4) - length])?;
    file.write_all(&archive)?;
    Ok(())
}
fn checked(i: &Instance, cmd: &str) -> Result<Value> {
    let r = exec(i, cmd)?;
    ensure!(r["code"] == 0, "Android command failed: {}", r["stdout"]);
    Ok(r)
}
pub fn command(store: &Store, i: &Instance, op: &str, a: &Value) -> Result<Value> {
    ensure!(
        private(i)
            || (i.alpine
                && matches!(
                    op,
                    "guest_push"
                        | "guest_pull"
                        | "guest_files"
                        | "guest_share_list"
                        | "guest_share_push"
                )),
        "requires persistent Android"
    );
    match op {
        "guest_share_list" => {
            let root = if i.alpine {
                "/root/Violet"
            } else {
                "/sdcard/Download/Violet"
            };
            let r = checked(
                i,
                &format!(
                    r#"[ ! -L "{root}" ] && [ ! -L "{root}/Shared" ] && mkdir -p "{root}/Shared" && cd "{root}/Shared" && find . -type f -print0 | head -c 262145 | base64"#
                ),
            )?;
            let raw = STANDARD.decode(string(&r, "stdout")?.replace('\n', ""))?;
            ensure!(raw.len() <= 262144, "shared directory listing too large");
            let text = std::str::from_utf8(&raw)?;
            let paths = text
                .split_terminator('\0')
                .filter_map(|p| p.strip_prefix("./"))
                .filter(|p| agent::shared_relative(p).is_ok())
                .collect::<Vec<_>>();
            return Ok(json!({"paths":paths}));
        }
        "guest_share_push" => {
            return send(
                store,
                i,
                string(a, "file")?,
                string(a, "relative")?,
                "share",
            );
        }
        "android_clipboard_get" | "android_clipboard_set" => {
            let put = op == "android_clipboard_set";
            let arg = if put {
                let text = string(a, "text")?;
                ensure!(
                    !text.is_empty() && text.len() <= 3072 && !text.contains('\0'),
                    "clipboard needs 1..3072 UTF-8 bytes without NUL"
                );
                format!(" '{}'", STANDARD.encode(text))
            } else {
                String::new()
            };
            let helper = include_str!("clipboard-helper.b64").trim();
            let dex = format!("/data/local/tmp/violet-{}.dex", uid());
            let cmd = format!(
                "umask 077; trap 'rm -f {dex}' EXIT; printf %s '{helper}' | base64 -d > {dex} && chmod 400 {dex} && CLASSPATH={dex} timeout 12 app_process /system/bin org.violet.Clipboard{arg}"
            );
            let r = exec(i, &cmd)?;
            ensure!(r["code"] == 0, "Android clipboard unavailable");
            if put {
                return Ok(json!({"written":true}));
            }
            let text = String::from_utf8(
                STANDARD
                    .decode(string(&r, "stdout")?.trim())
                    .context("unexpected clipboard response")?,
            )?;
            ensure!(
                text.len() <= 3072 && !text.contains('\0'),
                "clipboard exceeds 3072 UTF-8 bytes or contains NUL"
            );
            return Ok(json!({"text":text}));
        }
        "apk_install_set" => return install_set(store, i, a),
        "guest_files" | "android_files" => {
            let root = if i.alpine {
                "/root/Violet/"
            } else {
                "/sdcard/Download/"
            };
            let r = exec(i, &format!("find {root} -type f 2>/dev/null | head -200"))?;
            let paths = string(&r, "stdout")?
                .lines()
                .filter(|s| s.starts_with(root))
                .collect::<Vec<_>>();
            return Ok(json!({"paths":paths}));
        }
        "apk_install" | "guest_push" => {
            let file = string(a, "file")?;
            return send(
                store,
                i,
                file,
                a["filename"].as_str().unwrap_or(file),
                if op == "apk_install" { "apk" } else { "file" },
            );
        }
        "android_find" | "android_click" | "android_wait_for" => {
            return selector::run(store, i, op, a);
        }
        "android_info" => {
            let r = checked(
                i,
                "getprop ro.build.version.sdk; getprop ro.dalvik.vm.native.bridge; getenforce; dumpsys SurfaceFlinger | grep 'GLES:' | head -1; echo ---; wm size; wm density; echo ---; cat /proc/asound/cards 2>/dev/null || true; echo ---; getprop ro.product.cpu.abilist",
            )?;
            let mut sections = string(&r, "stdout")?.split("---");
            let mut info = sections.next().unwrap_or("").lines();
            return Ok(
                json!({"sdk":info.next(),"native_bridge":info.next(),"selinux":info.next(),"graphics":info.next(),"display":sections.next().map(str::trim),"audio":sections.next().map(str::trim),"abis":sections.next().map(str::trim)}),
            );
        }
        "app_foreground" if a["details"] == "keymap" => {
            // A short, read-only foreground check. Never send a touch packet to an
            // older receiver that only understands the eight-byte mouse protocol.
            let r = checked(
                i,
                r#"if [ -f /system/etc/init/hw/violet-touch-v1.dex ] || [ -f /violet-touch-v1.dex ]; then getprop init.svc.violetpointer; else echo legacy; fi
dumpsys window | grep 'mCurrentFocus=' | head -1
dumpsys input | grep 'Viewport INTERNAL: displayId=0,' | head -1
wm size | tail -1"#,
            )?;
            let text = string(&r, "stdout")?;
            let pkg = catalog::component(text).map(|p| p.0);
            let viewport = text
                .split_once("logicalFrame=[0, 0, ")
                .and_then(|(_, s)| s.split_once(']'))
                .map(|(v, _)| v.replace(", ", "x"));
            let size = viewport.or_else(|| {
                text.lines()
                    .last()?
                    .split_once(": ")
                    .map(|(_, size)| size.to_string())
            });
            return Ok(
                json!({"package":pkg,"size":size,"touch":text.lines().next()==Some("running")}),
            );
        }
        "app_foreground" => return catalog::foreground(i, None, 0),
        "app_catalog" => {
            let r = checked(
                i,
                "cmd package query-activities --components -a android.intent.action.MAIN -c android.intent.category.LAUNCHER && pm list packages -3",
            )?;
            let lines = string(&r, "stdout")?;
            let packages = lines
                .lines()
                .filter_map(|l| l.split_once('/').map(|(p, _)| p))
                .filter(|s| {
                    !s.is_empty()
                        && s.len() <= 220
                        && s.bytes()
                            .all(|b| b.is_ascii_alphanumeric() || b"._".contains(&b))
                })
                .collect::<std::collections::BTreeSet<_>>();
            let third = lines
                .lines()
                .filter_map(|l| l.strip_prefix("package:"))
                .collect::<std::collections::BTreeSet<_>>();
            let mut apps=packages.union(&third).filter(|p|catalog::valid(p)).map(|p| json!({"package":p,"system":!third.contains(p),"launchable":packages.contains(p)})).collect::<Vec<_>>();
            if matches!(a["details"].as_str(), Some("icons" | "labels")) {
                catalog::enrich(i, &mut apps, a["details"] == "icons");
            }
            return Ok(json!({"apps":apps}));
        }
        "android_ui" => {
            let file = format!("/data/local/tmp/vi-{}.xml", uid());
            let r = exec(
                i,
                &format!(
                    "uiautomator dump --compressed {file} >/dev/null 2>&1 && cat {file}; rm -f {file}"
                ),
            )?;
            let xml = string(&r, "stdout")?;
            ensure!(
                xml.contains("<hierarchy") && xml.contains("</hierarchy>"),
                "Android UI hierarchy unavailable"
            );
            return Ok(json!({"xml":xml}));
        }
        "android_set_text" => {
            let text = string(a, "text")?;
            ensure!(
                text.len() <= 3072 && !text.contains('\0'),
                "expected up to 3072 UTF-8 bytes without NUL"
            );
            let data = STANDARD.encode(text);
            let helper = include_str!("text-helper.b64").trim();
            let dex = format!("/data/local/tmp/violet-{}.dex", uid());
            // Only bounded base64 and a fresh, host-generated filename enter the command.
            let cmd = format!(
                "umask 077; trap 'rm -f {dex}' EXIT; printf %s '{helper}' | base64 -d > {dex} && chmod 400 {dex} && CLASSPATH={dex} timeout 12 app_process /system/bin org.violet.SetText '{data}'"
            );
            let r = exec(i, &cmd)?;
            ensure!(
                r["code"] == 0,
                "Select an editable non-password field and retry (Android status {})",
                r["code"]
            );
            return Ok(json!({"replaced":true,"bytes":text.len()}));
        }
        "android_text" => {
            let text = string(a, "text")?;
            ensure!(
                !text.is_empty()
                    && text.len() <= 1000
                    && text.bytes().all(|b| (32..=126).contains(&b))
                    && !text.contains("%s"),
                "expected 1..1000 printable ASCII characters without %s"
            );
            let escaped = text.replace('\'', "'\\''").replace(' ', "%s");
            return checked(i, &format!("input text '{escaped}'"));
        }
        "android_swipe" => {
            let [x, y, ex, ey, ms] = [
                number(a, "x", 0)?,
                number(a, "y", 0)?,
                number(a, "end_x", 0)?,
                number(a, "end_y", 0)?,
                number(a, "duration_ms", 300)?,
            ];
            ensure!(
                [x, y, ex, ey].iter().all(|p| *p <= 10000) && (50..=5000).contains(&ms),
                "invalid coordinates or duration"
            );
            return checked(i, &format!("input swipe {x} {y} {ex} {ey} {ms}"));
        }
        "android_display" => {
            let (size, density) = match string(a, "preset")? {
                "phone" => ("720x1280", "280"),
                "tablet" => ("1280x800", "200"),
                "desktop" => ("1600x900", "180"),
                "phone_fhd" => ("1080x1920", "420"),
                "fhd" => ("1920x1080", "216"),
                "qhd" => ("2560x1440", "288"),
                "tablet_qhd" => ("2560x1600", "400"),
                "uhd" => ("3840x2160", "432"),
                "native" => ("reset", "reset"),
                _ => bail!("unknown display preset"),
            };
            return checked(
                i,
                &format!("wm size {size} && wm density {density} && wm size && wm density"),
            );
        }
        "guest_pull" => return pull(store, i, string(a, "guest_path")?),
        "android_wait" => {
            ensure!(
                !i.run.as_ref().is_some_and(|r| r.paused),
                "resume the instance before waiting"
            );
            let secs = number(a, "timeout", 90)?;
            ensure!((1..=180).contains(&secs), "timeout: 1..180");
            ensure!(private(i), "requires persistent Android");
            let deadline = Instant::now() + Duration::from_secs(secs);
            loop {
                engine::verified_monitor_id(i)?;
                match command(store, i, "android_status", a) {
                    Ok(status) if status["ready"] == true => return Ok(status),
                    Err(e) if Instant::now() >= deadline => {
                        return Err(e).context("Android readiness timeout");
                    }
                    _ => {}
                }
                ensure!(Instant::now() < deadline, "Android readiness timeout");
                std::thread::sleep(Duration::from_millis(650));
            }
        }
        "android_status" => {
            let r = exec(
                i,
                "getprop sys.boot_completed; getprop ro.build.version.release; getprop ro.product.cpu.abilist; df -k /data | tail -1",
            )?;
            let mut lines = string(&r, "stdout")?.lines();
            return Ok(
                json!({"ready":lines.next()==Some("1"),"release":lines.next(),"abi":lines.next(),"disk":lines.next()}),
            );
        }
        "app_list" => {
            let r = exec(i, "pm list packages -3")?;
            ensure!(r["code"] == 0, "package manager unavailable");
            let mut list = string(&r, "stdout")?
                .lines()
                .filter_map(|x| x.strip_prefix("package:"))
                .collect::<Vec<_>>();
            list.sort();
            return Ok(json!({"packages":list}));
        }
        "android_key" => {
            let k = string(a, "key")?;
            let key = match k {
                "home" => 3,
                "back" => 4,
                "recent" => 187,
                "volume_up" => 24,
                "volume_down" => 25,
                "power" => 26,
                _ => bail!("invalid Android key"),
            };
            return checked(i, &format!("input keyevent {key}"));
        }
        _ => {}
    }
    let pkg = string(a, "package")?;
    ensure!(
        !pkg.is_empty()
            && pkg.len() <= 220
            && pkg.contains('.')
            && pkg
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"._".contains(&b)),
        "invalid package"
    );
    if op == "app_wait" {
        return catalog::foreground(i, Some(pkg), number(a, "timeout", 15)?);
    }
    if op == "app_info" {
        let r = checked(
            i,
            &format!(
                "pm path {pkg}; dumpsys package {pkg} | grep -E '^[[:space:]]*(versionCode|versionName|primaryCpuAbi|secondaryCpuAbi)=' | head -8; echo PID=$(pidof {pkg} 2>/dev/null); getprop ro.build.version.release | sed 's/^/RELEASE=/'"
            ),
        )?;
        let out = string(&r, "stdout")?;
        let get = |key: &str| out.lines().find_map(|line| line.trim().strip_prefix(key));
        let parts = out.lines().filter(|l| l.starts_with("package:")).count();
        ensure!(parts > 0, "package is not installed");
        let abi = get("primaryCpuAbi=").filter(|v| *v != "null");
        let release = get("RELEASE=");
        let warning = if release == Some("9") && abi.is_some_and(|a| a.starts_with("arm")) {
            Some(
                "Android 9 ARM translation may be unavailable. Try the Android 13 profile or an x86 build.",
            )
        } else {
            None
        };
        let code = get("versionCode=").unwrap_or("");
        return Ok(
            json!({"package":pkg,"version":get("versionName="),"version_code":code.split_whitespace().next(),
        "target_sdk":code.split_whitespace().find_map(|field|field.strip_prefix("targetSdk=")),
        "primary_abi":abi,"secondary_abi":get("secondaryCpuAbi=").filter(|v|*v!="null"),
        "apk_count":parts,"process_running":get("PID=").is_some_and(|v|!v.is_empty()),"warning":warning}),
        );
    }
    let cmd = match op {
        "app_start" => format!("monkey -p {pkg} -c android.intent.category.LAUNCHER 1"),
        "app_stop" => format!("am force-stop {pkg}"),
        "app_remove" => {
            ensure!(string(a, "confirm")? == pkg, "confirmation mismatch");
            format!("pm uninstall {pkg}")
        }
        _ => bail!("invalid Android operation"),
    };
    let r = exec(i, &cmd)?;
    ensure!(
        r["code"] == 0 && (op != "app_remove" || string(&r, "stdout")?.trim() == "Success"),
        "Android: {}",
        r["stdout"]
    );
    Ok(r)
}

fn install_set(store: &Store, i: &Instance, a: &Value) -> Result<Value> {
    let files = a["files"].as_array().context("APK files required")?;
    for item in files {
        let file = item.as_str().context("expected filename")?;
        transfer::valid_leaf(file)?;
        ensure!(
            file.to_ascii_lowercase().ends_with(".apk"),
            "all parts must be APKs"
        );
    }
    let mut paths = Vec::new();
    let mut receipts = Vec::new();
    let result = (|| -> Result<Value> {
        for item in files {
            let file = item.as_str().context("expected filename")?;
            let r = send(store, i, file, file, "part")?;
            // The path contains only the locally generated nonce, never a user filename.
            paths.push(format!(
                "/data/local/tmp/violet-{}.apk",
                string(&r, "ticket")?
            ));
            receipts.push(json!({"file":file,"sha256":r["sha256"],"bytes":r["bytes"]}));
        }
        let script = include_str!("install-set.sh")
            .replace("\r\n", "\n")
            .replace("@FILES@", &paths.join(" "));
        let r = checked(i, &script)?;
        ensure!(
            string(&r, "stdout")?.lines().any(|l| l.trim() == "Success"),
            "install not confirmed: {}",
            r["stdout"]
        );
        Ok(json!({"installed":true,"parts":receipts}))
    })();
    if !paths.is_empty() && result.is_err() {
        let _ = exec(i, &format!("rm -f {}", paths.join(" ")));
    }
    result
}
