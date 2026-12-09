//! Generic Linux optical media. An ISO is a removable device, never a disk.
use super::*;
use std::io::Read;

#[derive(Clone, Copy, Serialize, Deserialize, PartialEq, Eq, Debug)]
#[serde(rename_all = "lowercase")]
enum Stage {
    Waiting,
    Installing,
    Pending,
    Installed,
    Live,
}
#[derive(Clone, Copy, Serialize, Deserialize, PartialEq, Eq, Debug)]
#[serde(rename_all = "lowercase")]
enum Device {
    Auto,
    Disk,
    Cdrom,
}
#[derive(Clone, Copy, Serialize, Deserialize, PartialEq, Eq, Debug)]
#[serde(rename_all = "lowercase")]
enum After {
    Ask,
    Auto,
    Keep,
}

#[derive(Clone, Serialize, Deserialize)]
pub(crate) struct Boot {
    stage: Stage,
    order: Device,
    next: Device,
    after: After,
}
impl Boot {
    pub fn needs_review(&self) -> bool {
        self.stage == Stage::Pending && self.next == Device::Auto
    }
    pub fn installing(&self) -> bool {
        self.stage == Stage::Installing
    }
    pub fn installed_disk(&self, mounted: bool) -> bool {
        self.stage == Stage::Installed
            && matches!(self.spec(mounted), "order=c" | "order=dc,once=c")
    }
    pub fn copy_settings(&self) -> Self {
        let mut copy = self.clone();
        copy.next = Device::Auto;
        copy
    }
    fn spec(&self, mounted: bool) -> &'static str {
        if !mounted {
            return "order=c";
        }
        let optical = self.order == Device::Cdrom
            || (self.order == Device::Auto && self.stage == Stage::Live);
        match (optical, self.next) {
            (true, Device::Disk) => "order=dc,once=c",
            (true, _) => "order=dc",
            (_, Device::Cdrom) => "order=c,once=d",
            (_, Device::Auto)
                if self.order == Device::Auto
                    && matches!(self.stage, Stage::Waiting | Stage::Installing) =>
            {
                "order=c,once=d"
            }
            _ => "order=c",
        }
    }
}
pub fn generic(i: &Instance) -> bool {
    i.kind == "linux" && !i.alpine
}
pub fn cold_restart(i: &Instance, display: &str) -> bool {
    display == "embedded"
        && generic(i)
        && i.fedora_whpx
        && !i.linux_compatibility
        && i.boot
            .as_ref()
            .is_some_and(|b| b.installed_disk(i.iso.is_some()))
}
fn rescue(iso: &str) -> bool {
    iso.to_ascii_lowercase().starts_with("systemrescue")
}
fn fedora(i: &Instance) -> bool {
    i.iso
        .as_deref()
        .is_some_and(|iso| iso.to_ascii_lowercase().starts_with("fedora"))
}
pub fn initialize(i: &mut Instance) {
    let after = if fedora(i) { After::Auto } else { After::Ask };
    i.boot.get_or_insert_with(|| Boot {
        stage: match i.iso.as_deref() {
            Some(s) if rescue(s) => Stage::Live,
            None if i.previous_iso.is_some() => Stage::Installed,
            _ => Stage::Waiting,
        },
        order: Device::Auto,
        next: Device::Auto,
        after,
    });
}
pub fn set_iso(i: &mut Instance, name: &str) -> Result<()> {
    let new = if name.is_empty() {
        None
    } else {
        Some(valid_iso(name)?)
    };
    if i.iso == new {
        return Ok(());
    }
    if new.is_some() {
        i.desktop_setup.clear();
    }
    if let Some(old) = i.iso.take() {
        i.previous_iso = Some(old);
    }
    i.iso = new;
    initialize(i);
    let b = i.boot.as_mut().unwrap();
    b.next = Device::Auto;
    b.stage = match i.iso.as_deref() {
        None => {
            b.order = Device::Auto;
            Stage::Installed
        }
        Some(file) if rescue(file) => Stage::Live,
        _ => Stage::Waiting,
    };
    Ok(())
}
pub fn configure(i: &mut Instance, a: &Value) -> Result<()> {
    initialize(i);
    let b = i.boot.as_mut().unwrap();
    if let Some(mode) = a.get("media_mode") {
        if mode == "live" {
            ensure!(i.iso.is_some(), "Live 模式需要选择 ISO。");
            b.stage = Stage::Live;
        } else if b.stage == Stage::Live {
            b.stage = Stage::Waiting;
        }
    }
    if let Some(v) = a.get("boot_order") {
        b.order = serde_json::from_value(v.clone())?;
    }
    if let Some(v) = a.get("after_install") {
        b.after = serde_json::from_value(v.clone())?;
    }
    if let Some(v) = a.get("next_boot") {
        b.next = serde_json::from_value(v.clone())?;
    }
    ensure!(
        i.iso.is_some() || (b.next != Device::Cdrom && b.order != Device::Cdrom),
        "光驱启动需要先挂载 ISO。"
    );
    if b.after == After::Keep && b.stage == Stage::Pending {
        b.stage = Stage::Installed;
    }
    Ok(())
}
pub fn started(i: &mut Instance) {
    if let Some(b) = &mut i.boot {
        if (b.stage == Stage::Waiting || (b.stage == Stage::Pending && b.next == Device::Cdrom))
            && i.iso.is_some()
            && b.spec(true) != "order=c"
            && b.next != Device::Disk
        {
            b.stage = Stage::Installing;
        }
        // Only called after QEMU initialization and process identity checks.
        b.next = Device::Auto;
    }
}

// Read only the BIOS sector of the instance's own raw system disk. A partition
// table alone (including a protective GPT entry) is not a completed install.
fn evidence(path: &Path) -> bool {
    let mut sector = [0u8; 512];
    if File::open(path)
        .and_then(|mut f| f.read_exact(&mut sector))
        .is_err()
    {
        return false;
    }
    sector[510..] == [0x55, 0xaa]
        && sector[..440]
            .iter()
            .filter(|&&b| b != 0 && b != 0xff)
            .count()
            >= 32
        && sector[446..510].as_chunks::<16>().0.iter().any(|p| {
            matches!(p[0], 0 | 128) && p[4] != 0 && p[8..12] != [0; 4] && p[12..] != [0; 4]
        })
}
fn review(i: &mut Instance, path: &Path) -> bool {
    let b = i.boot.as_mut().unwrap();
    if i.iso.is_none() || !matches!(b.stage, Stage::Waiting | Stage::Installing) || !evidence(path)
    {
        return false;
    }
    b.stage = if b.after == After::Keep {
        Stage::Installed
    } else {
        Stage::Pending
    };
    b.after == After::Auto
}
fn finish(i: &mut Instance) {
    if let Some(file) = i.iso.take() {
        i.previous_iso = Some(file);
    }
    let b = i.boot.as_mut().unwrap();
    b.stage = Stage::Installed;
    b.order = Device::Auto;
    b.next = Device::Auto;
}
pub fn stopped(i: &mut Instance, path: &Path) {
    if review(i, path) {
        finish(i);
    } else if i.boot.as_ref().is_some_and(Boot::installing) {
        i.boot.as_mut().unwrap().stage = Stage::Waiting;
    }
}
pub fn append(
    store: &Store,
    i: &Instance,
    id: &str,
    args: &mut Vec<String>,
    missing: &mut Vec<String>,
) -> Result<()> {
    let b = i.boot.as_ref().context("missing boot configuration")?;
    let mut cd = String::from("if=none,id=violetcd,media=cdrom,readonly=on");
    if let Some(iso) = &i.iso {
        let path = store.root.join("images").join(valid_iso(iso)?);
        if !path.is_file() {
            missing.push(format!("ISO {iso}"));
        }
        cd.push_str(&format!(",format=raw,file={}", engine::drive(&path)));
    }
    args.extend([
        "-drive".to_string(),
        cd,
        "-device".into(),
        "ide-cd,id=violet-optical,drive=violetcd".into(),
        "-boot".into(),
        b.spec(i.iso.is_some()).into(),
        "-qmp".into(),
        format!(
            "unix:{},server=on,wait=off",
            engine::drive(&qmp::path(id)?.with_extension("cdq"))
        ),
    ]);
    if fedora(i)
        && i.fedora_auto != Some(false)
        && matches!(b.stage, Stage::Waiting | Stage::Installing)
        && b.spec(true) == "order=c,once=d"
    {
        // Return to the launcher after an installer reboot so the system disk
        // can be prepared before Fedora's first installed boot.
        args.push("-no-reboot".into());
    }
    Ok(())
}

const CD: &str = "violet-optical";
fn current(blocks: &Value) -> Result<Option<String>> {
    let cd = blocks
        .as_array()
        .and_then(|a| {
            a.iter()
                .find(|v| v["device"] == "violetcd" && v["removable"] == true)
        })
        .context("未找到 Violet 虚拟光驱，请关闭实例并重新启动。")?;
    if cd["tray-open"] == true || cd["inserted"].is_null() {
        return Ok(None);
    }
    let file = cd["inserted"]["file"]
        .as_str()
        .context("无法读取光驱介质。")?;
    Ok(Some(
        Path::new(file)
            .file_name()
            .context("invalid CD path")?
            .to_string_lossy()
            .into_owned(),
    ))
}
fn change(mut call: impl FnMut(&str, Value) -> Result<Value>, mount: Option<&Path>) -> Result<()> {
    let before = current(&call("query-block", json!({}))?)?;
    if let Some(path) = mount {
        call(
            "blockdev-change-medium",
            json!({"id":CD,"filename":path,"format":"raw","read-only-mode":"read-only"}),
        )?;
    } else if before.is_some() {
        call("eject", json!({"id":CD,"force":false}))?;
    } else {
        // A guest may already have opened its tray but still retain the backend.
        let blocks = call("query-block", json!({}))?;
        if blocks.as_array().is_some_and(|a| {
            a.iter().any(|v| {
                v["device"] == "violetcd" && v["tray-open"] == true && !v["inserted"].is_null()
            })
        }) {
            call("blockdev-remove-medium", json!({"id":CD}))?;
        }
    }
    let actual = current(&call("query-block", json!({}))?)?;
    ensure!(
        actual.as_deref() == mount.and_then(|p| p.file_name()?.to_str()),
        "虚拟光驱仍被系统占用。请先在客户机内卸载光盘，或关机后再试。"
    );
    Ok(())
}
fn media_path(store: &Store, name: &str) -> Result<PathBuf> {
    let folder = store.root.join("images");
    let p = folder.join(valid_iso(name)?);
    ensure!(
        p.is_file() && p.canonicalize()?.parent() == Some(folder.canonicalize()?.as_path()),
        "请先将 ISO 放入镜像目录，再按 F5 刷新。"
    );
    Ok(p)
}
pub fn operate(store: &Store, i: &mut Instance, disk: &Path, a: &Value) -> Result<Value> {
    let op = string(a, "operation")?;
    let running = i.run.is_some();
    ensure!(
        !running || a.get("if_birth").is_some(),
        "运行实例需要校验进程身份。"
    );
    if let Some(expected) = a.get("expected_iso") {
        ensure!(
            expected == i.iso.as_deref().unwrap_or(""),
            "光驱内容已改变，请重新打开。"
        );
    }
    let mut actual = i.iso.clone();
    if op == "status" && running {
        actual = current(&engine::monitor(i)?.call("query-block", json!({}))?)?;
    }
    match op {
        "status" => {}
        "review" => {
            ensure!(
                running && i.boot.as_ref().is_some_and(Boot::installing),
                "installation is no longer active"
            );
            if review(i, disk) {
                // Keep the pending prompt if the guest locks the tray.
                if engine::monitor(i)
                    .and_then(|mut m| change(|cmd, args| m.call(cmd, args), None))
                    .is_ok()
                {
                    finish(i);
                }
            }
        }
        "finish" | "eject" => {
            if running {
                let mut m = engine::monitor(i)?;
                change(|cmd, args| m.call(cmd, args), None)?;
            }
            finish(i);
        }
        "mount" => {
            let file = string(a, "iso")?;
            let path = media_path(store, file)?;
            if running {
                let mut m = engine::monitor(i)?;
                change(|cmd, args| m.call(cmd, args), Some(&path))?;
            }
            set_iso(i, file)?;
            if let Some(next) = a.get("next_boot") {
                i.boot.as_mut().unwrap().next = serde_json::from_value(next.clone())?;
            }
            if running && i.boot.as_ref().unwrap().stage == Stage::Waiting {
                i.boot.as_mut().unwrap().stage = Stage::Installing;
            }
        }
        "continue" | "live" => {
            if running && let Some(file) = i.iso.as_deref() {
                let mut m = engine::monitor(i)?;
                if current(&m.call("query-block", json!({}))?)?.is_none() {
                    let path = media_path(store, file)?;
                    change(|cmd, args| m.call(cmd, args), Some(&path))?;
                }
            }
            ensure!(i.iso.is_some(), "未挂载 ISO。");
            let b = i.boot.as_mut().unwrap();
            b.stage = if op == "live" {
                Stage::Live
            } else if running {
                Stage::Installing
            } else {
                Stage::Waiting
            };
            b.order = Device::Auto;
            b.next = Device::Auto;
        }
        "next" => {
            ensure!(a.get("next_boot").is_some(), "missing next boot");
            ensure!(
                a["next_boot"] != "cdrom" || i.iso.is_some(),
                "请先挂载 ISO。"
            );
            i.boot.as_mut().unwrap().next = serde_json::from_value(a["next_boot"].clone())?;
        }
        _ => bail!("unknown optical command"),
    }
    Ok(
        json!({"iso":if op=="status"{&actual}else{&i.iso},"boot":i.boot,"previous_iso":i.previous_iso}),
    )
}

fn review_event(e: &Value) -> bool {
    (e["event"] == "RESET" && e["data"]["guest"] != false)
        || (e["event"] == "DEVICE_TRAY_MOVED"
            && e["data"]["tray-open"] == true
            && (e["data"]["id"] == CD || e["data"]["device"] == "violetcd"))
}
impl Store {
    // A separate event channel leaves the control and pointer monitors free.
    // Never hold the store lock while waiting for a guest reboot.
    pub fn watch_install(&self, name: &str, birth: &str) -> Result<()> {
        let inv = self.call("inventory", json!({}))?;
        let vm = &inv["instances"][name];
        ensure!(
            vm["run"]["born"]
                .as_u64()
                .context("not running")?
                .to_string()
                == birth,
            "replaced process"
        );
        let id = vm["run"]["monitor"].as_str().context("missing QMP")?;
        let mut events = qmp::Monitor::open_at(id, qmp::path(id)?.with_extension("cdq"))?;
        let installing = vm["boot"]["stage"] == "installing";
        let restart = vm["run"]["cold_restart"] == true
            || (installing
                && vm["boot"]["after"] == "auto"
                && vm["fedora_auto"] != false
                && vm["iso"]
                    .as_str()
                    .is_some_and(|s| s.to_ascii_lowercase().starts_with("fedora")));
        loop {
            let event = events.wait_event()?;
            if restart && event["event"] == "SHUTDOWN" && event["data"]["reason"] == "guest-reset" {
                println!("fedora-restart");
                return Ok(());
            }
            if installing && review_event(&event) {
                let result=self.call("instance_optical",json!({"name":name,"operation":"review",
                    "if_disk_id":inv["volumes"][format!("{name}-os")]["id"],"if_birth":birth,"expected_iso":vm["iso"]}))?;
                if result["boot"]["stage"] != "installing" {
                    println!("review");
                    return Ok(());
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn one_shot_overrides_survive_planning_and_do_not_follow_clones() {
        let mut i:Instance=serde_json::from_value(json!({"kind":"linux","cpu":2,"memory_mib":2048,"iso":"arch.iso","avd":null,"disks":{}})).unwrap();
        configure(&mut i, &json!({"next_boot":"disk"})).unwrap();
        let b = i.boot.as_ref().unwrap();
        assert_eq!(b.spec(true), "order=c");
        assert_eq!(b.next, Device::Disk);
        assert_eq!(b.copy_settings().spec(true), "order=c,once=d");
        started(&mut i);
        assert_eq!(i.boot.as_ref().unwrap().stage, Stage::Waiting);
        assert_eq!(i.boot.as_ref().unwrap().next, Device::Auto);
        started(&mut i);
        assert!(i.boot.as_ref().unwrap().installing());
        i.boot.as_mut().unwrap().stage = Stage::Pending;
        assert!(i.boot.as_ref().unwrap().needs_review());
        configure(&mut i, &json!({"next_boot":"cdrom"})).unwrap();
        assert!(!i.boot.as_ref().unwrap().needs_review());
        started(&mut i);
        assert!(i.boot.as_ref().unwrap().installing());
        configure(&mut i, &json!({"media_mode":"live","next_boot":"disk"})).unwrap();
        assert_eq!(i.boot.as_ref().unwrap().spec(true), "order=dc,once=c");
        started(&mut i);
        assert_eq!(i.boot.as_ref().unwrap().spec(true), "order=dc");
        assert_eq!(i.boot.as_ref().unwrap().spec(false), "order=c");
    }

    #[test]
    fn fedora_reboot_returns_to_launcher_only_for_install_media() {
        let root = std::env::temp_dir().join(format!("violet-boot-test-{}", uid()));
        let store = Store::open(root.clone()).unwrap();
        let mut i: Instance = serde_json::from_value(json!({
            "kind":"linux","cpu":2,"memory_mib":2048,"iso":"Fedora-KDE-Desktop-Live-45.iso","avd":null,"disks":{}
        })).unwrap();
        initialize(&mut i);
        assert_eq!(i.boot.as_ref().unwrap().after, After::Auto);
        let id = Uuid::new_v4().to_string();
        let plan = |i: &Instance| {
            let mut result = Vec::new();
            append(&store, i, &id, &mut result, &mut Vec::new()).unwrap();
            result
        };
        assert!(plan(&i).iter().any(|p| p == "-no-reboot"));
        configure(&mut i, &json!({"next_boot":"disk"})).unwrap();
        assert!(!plan(&i).iter().any(|p| p == "-no-reboot"));
        set_iso(&mut i, "").unwrap();
        assert!(!plan(&i).iter().any(|p| p == "-no-reboot"));
        assert!(!cold_restart(&i, "embedded"));
        i.fedora_whpx = true;
        assert!(cold_restart(&i, "embedded"));
        assert!(!cold_restart(&i, "headless"));
        assert!(!cold_restart(&i, "window"));
        i.linux_compatibility = true;
        assert!(!cold_restart(&i, "embedded"));
        fs::remove_dir_all(root).unwrap();
    }

    fn block(open: bool, file: Option<&str>) -> Value {
        json!([{"device":"fixed","removable":false},{"device":"violetcd","removable":true,"tray-open":open,"inserted":file.map(|f|json!({"file":f}))}])
    }

    #[test]
    fn qmp_nonforced_eject_and_read_only_reload_are_verified() {
        let mut disc = block(false, Some("old.iso"));
        let mut call = |cmd: &str, a: Value| -> Result<Value> {
            match cmd {
                "query-block" => return Ok(disc.clone()),
                "eject" => {
                    assert_eq!(a, json!({"id":"violet-optical","force":false}));
                    disc = block(true, None);
                }
                "blockdev-change-medium" => {
                    assert_eq!(
                        a,
                        json!({"id":"violet-optical","filename":"new.iso","format":"raw","read-only-mode":"read-only"})
                    );
                    disc = block(false, Some("new.iso"));
                }
                _ => panic!("unexpected {cmd}"),
            }
            Ok(json!({}))
        };
        change(&mut call, None).unwrap();
        change(&mut call, Some(Path::new("new.iso"))).unwrap();
        assert_eq!(current(&disc).unwrap().as_deref(), Some("new.iso"));
    }

    #[test]
    fn qmp_locked_wrong_or_missing_drives_cannot_report_success() {
        let locked = |_: &str, _: Value| Ok(block(false, Some("locked.iso")));
        assert!(change(locked, None).is_err());
        assert!(change(locked, Some(Path::new("other.iso"))).is_err());
        assert!(
            change(
                |cmd, _| {
                    assert_eq!(cmd, "query-block");
                    Ok(json!([{"device":"other","removable":true}]))
                },
                None
            )
            .is_err()
        );
    }

    #[test]
    fn guest_opened_tray_releases_backing_file() {
        let mut removed = false;
        change(
            |cmd, a| {
                if cmd == "query-block" {
                    return Ok(block(true, (!removed).then_some("arch.iso")));
                }
                assert_eq!(cmd, "blockdev-remove-medium");
                assert_eq!(a["id"], CD);
                removed = true;
                Ok(json!({}))
            },
            None,
        )
        .unwrap();
        assert!(removed);
    }

    #[test]
    fn only_relevant_guest_events_trigger_review() {
        assert!(review_event(
            &json!({"event":"RESET","data":{"guest":true}})
        ));
        assert!(!review_event(
            &json!({"event":"RESET","data":{"guest":false}})
        ));
        for (id, open, expect) in [(CD, true, true), (CD, false, false), ("other", true, false)] {
            assert_eq!(
                review_event(
                    &json!({"event":"DEVICE_TRAY_MOVED","data":{"id":id,"tray-open":open}})
                ),
                expect
            );
        }
    }
}
