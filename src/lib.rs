mod agent;
mod ai;
mod android;
mod backup;
mod boot;
mod catalog;
mod checkpoint;
mod clipboard;
mod disk;
pub mod download;
mod engine;
mod graphics;
mod linux_desktop;
mod live;
mod net;
mod pointer;
pub mod protocol;
mod qmp;
mod recovery;
mod selector;
mod transfer;
pub mod whp;
use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::BTreeMap,
    fs::{self, File, OpenOptions},
    io::Write,
    path::{Path, PathBuf},
};
use uuid::Uuid;

#[derive(Default, Serialize, Deserialize)]
pub(crate) struct State {
    #[serde(skip)]
    boot_changed: bool,
    instances: BTreeMap<String, Instance>,
    volumes: BTreeMap<String, Volume>,
    #[serde(default)]
    checkpoints: BTreeMap<String, checkpoint::Checkpoint>,
}
#[derive(Serialize, Deserialize)]
pub(crate) struct Instance {
    kind: String,
    cpu: u64,
    memory_mib: u64,
    iso: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    boot: Option<boot::Boot>,
    // Display metadata only. Never attach the previous installer as boot media.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    previous_iso: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    virtio_video: Option<bool>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    linux_compatibility: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    fedora_whpx: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    desktop_clipboard: Option<bool>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    desktop_files: bool,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    desktop_setup: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    fedora_auto: Option<bool>,
    avd: Option<String>,
    #[serde(default)]
    nat: bool,
    #[serde(default)]
    gpu: bool,
    #[serde(default)]
    forwards: String,
    #[serde(default)]
    audio: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    audio_buffered: bool,
    #[serde(default)]
    alpine: bool,
    disks: BTreeMap<String, String>,
    #[serde(default)]
    run: Option<engine::Run>,
}
#[derive(Serialize, Deserialize)]
struct Volume {
    #[serde(default)]
    ext4: bool,
    kind: String,
    size_gib: u64,
    id: String,
}
#[derive(Clone)]
pub struct Store {
    pub root: PathBuf,
}

pub(crate) fn string<'a>(v: &'a Value, k: &str) -> Result<&'a str> {
    v.get(k)
        .and_then(Value::as_str)
        .with_context(|| format!("{k}: expected string"))
}
fn number(v: &Value, k: &str, d: u64) -> Result<u64> {
    v.get(k).map_or(Ok(d), |n| {
        n.as_u64()
            .with_context(|| format!("{k}: expected non-negative integer"))
    })
}
fn ident(v: &Value, k: &str) -> Result<String> {
    let s = string(v, k)?;
    ensure!(
        (1..=if k == "volume" && s.to_ascii_lowercase().ends_with("-os") {
            43
        } else {
            40
        })
            .contains(&s.len())
            && s.bytes()
                .all(|c| c.is_ascii_alphanumeric() || c == b'-' || c == b'_'),
        "{k}: use 1-40 letters, digits, hyphens or underscores"
    );
    Ok(s.to_ascii_lowercase())
}
fn uid() -> String {
    Uuid::new_v4().simple().to_string()
}
fn idle(i: &Instance) -> Result<()> {
    ensure!(i.run.is_none(), "stop the instance before changing drives");
    Ok(())
}
fn valid_iso(input: &str) -> Result<String> {
    ensure!(
        input.len() > 4
            && input.len() <= 180
            && input.to_ascii_lowercase().ends_with(".iso")
            && !input.contains(['/', '\\', ':', ',', '"', '*', '?', '<', '>', '|'])
            && !input.chars().any(char::is_control),
        "expected an ISO filename in images/"
    );
    Ok(input.to_owned())
}
impl Store {
    pub fn local() -> Result<Self> {
        let root = std::env::var_os("VIOLET_HOME")
            .map(PathBuf::from)
            .or_else(|| {
                let p = std::env::current_exe().ok()?.parent()?.to_path_buf();
                p.join("portable.flag").is_file().then(|| p.join("data"))
            })
            .or_else(|| std::env::var_os("LOCALAPPDATA").map(|p| PathBuf::from(p).join("Violet")))
            .context("set VIOLET_HOME")?;
        Self::open(root)
    }
    pub fn open(root: PathBuf) -> Result<Self> {
        for sub in [
            "disks", "images", "logs", "access", "screens", "inbox", "outbox", "backups",
        ] {
            fs::create_dir_all(root.join(sub))?;
        }
        Ok(Self {
            root: std::path::absolute(root)?,
        })
    }
    fn path(&self, id: &str) -> PathBuf {
        self.root.join("disks").join(format!("{id}.raw"))
    }
    fn read(&self) -> Result<State> {
        let p = self.root.join("state.json");
        let state: State = if p.try_exists()? {
            serde_json::from_reader(File::open(p)?)
                .context("cannot read state; refusing to reset")?
        } else {
            ensure!(
                !self.root.join("state.recovery").try_exists()?,
                "missing instance index; use recovery"
            );
            State::default()
        };
        self.checked_state(state)
    }
    fn checked_state(&self, mut state: State) -> Result<State> {
        let mut ids = std::collections::BTreeSet::new();
        for v in state.volumes.values_mut() {
            ensure!(ids.insert(v.id.clone()), "duplicate backing disk");
            ensure!(
                matches!(v.kind.as_str(), "data" | "system" | "shared" | "android"),
                "unknown disk type"
            );
            ensure!(
                v.id.len() == 32 && v.id.bytes().all(|b| b.is_ascii_hexdigit()),
                "bad disk id"
            );
            let len = fs::metadata(self.path(&v.id))?.len();
            ensure!(
                len % disk::GIB == 0 && len / disk::GIB >= v.size_gib,
                "truncated disk"
            );
            v.size_gib = len / disk::GIB;
        }
        for cp in state.checkpoints.values() {
            ensure!(
                matches!(cp.kind.as_str(), "android" | "linux")
                    && (1..=disk::LIMIT).contains(&cp.size_gib)
                    && cp.id.len() == 32
                    && cp.id.bytes().all(|b| b.is_ascii_hexdigit())
                    && ids.insert(cp.id.clone()),
                "invalid checkpoint disk"
            );
            ensure!(
                fs::metadata(self.path(&cp.id))?.len() == cp.size_gib * disk::GIB,
                "checkpoint disk size mismatch"
            );
            ensure!(
                (cp.kind != "android" || (cp.iso.is_some() && (2..=512).contains(&cp.size_gib)))
                    && (!cp.alpine || (cp.kind == "linux" && cp.iso.is_some()))
                    && (1..=64).contains(&cp.cpu)
                    && (512..=262144).contains(&cp.memory_mib),
                "invalid checkpoint profile"
            );
            if let Some(iso) = &cp.iso {
                valid_iso(iso)?;
            }
        }
        let mut modes = BTreeMap::new();
        for (n, i) in &mut state.instances {
            let sys = format!("{n}-os");
            ensure!(
                !i.alpine || (i.kind == "linux" && i.iso.is_some()),
                "invalid Alpine boot profile"
            );
            match i.kind.as_str() {
                "linux" => ensure!(
                    i.avd.is_none()
                        && i.disks.get(&sys).is_some_and(|m| m == "rw")
                        && state.volumes.get(&sys).is_some_and(|v| v.kind == "system"),
                    "missing system disk for {n}"
                ),
                "android" => ensure!(
                    ((i.avd.as_deref().is_some_and(engine::valid_avd) && i.iso.is_none())
                        || (i.avd.is_none()
                            && i.iso.as_deref().is_some_and(|x| valid_iso(x).is_ok())))
                        && (i.disks.is_empty()
                            || (i.iso.is_some()
                                && i.disks.len() == 1
                                && i.disks.get(&sys).is_some_and(|m| m == "rw")
                                && state.volumes.get(&sys).is_some_and(|v| v.kind == "android"))),
                    "invalid Android instance"
                ),
                _ => bail!("unknown instance type"),
            }
            ensure!(!i.gpu || graphics::supported(i), "invalid graphics profile");
            ensure!(
                i.forwards.is_empty() || (i.alpine && i.nat && net::parse(&i.forwards).is_ok()),
                "invalid network profile"
            );
            for (name, mode) in &i.disks {
                let disk = state.volumes.get(name).context("dangling attachment")?;
                ensure!(
                    !matches!(disk.kind.as_str(), "system" | "android") || name == &sys,
                    "foreign system disk"
                );
                ensure!(matches!(mode.as_str(), "ro" | "rw"), "invalid access mode");
                if let Some(prev) = modes.insert(name.clone(), mode.clone()) {
                    ensure!(
                        disk.kind == "shared" && prev == "ro" && mode == "ro",
                        "unsafe disk sharing"
                    );
                }
            }
            engine::refresh(i)?;
            if boot::generic(i) {
                let legacy = i.boot.is_none();
                boot::initialize(i);
                if i.run.is_none()
                    && (legacy || i.boot.as_ref().is_some_and(boot::Boot::installing))
                {
                    boot::stopped(i, &self.path(&state.volumes[&sys].id));
                    state.boot_changed = true;
                }
            } else {
                i.boot = None;
            }
        }
        Ok(state)
    }
    fn save(&self, state: &State) -> Result<()> {
        self.commit_index(&serde_json::to_vec_pretty(state)?)
    }
    fn inventory(&self, s: &State) -> Result<Value> {
        let mut volumes = json!({});
        for (name, v) in &s.volumes {
            let links: BTreeMap<_, _> = s
                .instances
                .iter()
                .filter_map(|(n, i)| i.disks.get(name).map(|m| (n, m)))
                .collect();
            volumes[name] = json!({"id":v.id,"kind":v.kind,"ext4":v.ext4,"size_gib":v.size_gib,"allocated_bytes":disk::allocated(&self.path(&v.id)),"attachments":links});
        }
        let mut checkpoints = serde_json::to_value(&s.checkpoints)?;
        for (key, cp) in &s.checkpoints {
            checkpoints[key]["allocated_bytes"] = json!(disk::allocated(&self.path(&cp.id)));
        }
        let mut images = fs::read_dir(self.root.join("images"))?
            .filter_map(|entry| {
                entry
                    .ok()?
                    .file_name()
                    .into_string()
                    .ok()
                    .and_then(|f| valid_iso(&f).ok())
            })
            .collect::<Vec<_>>();
        images.sort();
        Ok(
            json!({"version":env!("CARGO_PKG_VERSION"),"root":self.root,"instances":s.instances,"volumes":volumes,
            "images":images,"checkpoints":checkpoints,"host":engine::doctor()}),
        )
    }
    /// Interactive desktop transport only. Never exposed through the MCP tool registry.
    pub fn pointer(&self, name: &str) -> Result<()> {
        let n = ident(&json!({"name":name}), "name")?;
        let s = self.read()?;
        engine::pointer(s.instances.get(&n).context("unknown instance")?)
    }
    pub fn viewer(&self, name: &str) -> Result<()> {
        self.display_stream(name, false)
    }
    pub fn display_stream(&self, name: &str, compositor: bool) -> Result<()> {
        use std::io;
        let n = ident(&json!({"name":name}), "name")?;
        let lock = OpenOptions::new()
            .create(true)
            .truncate(false)
            .read(true)
            .write(true)
            .open(self.root.join("state.lock"))?;
        lock.lock()?;
        let state = self.read()?;
        let i = state.instances.get(&n).context("unknown instance")?;
        if i.gpu || compositor {
            drop(lock);
            return graphics::stream(i);
        }
        let mut stream = engine::viewer(i)?;
        drop(lock);
        use std::sync::{
            Arc,
            atomic::{AtomicBool, Ordering},
        };
        let ended = Arc::new(AtomicBool::new(false));
        let input_ended = ended.clone();
        stream.set_read_timeout(Some(std::time::Duration::from_millis(600)))?;
        let mut writer = stream.try_clone()?;
        std::thread::spawn(move || {
            let _ = io::copy(&mut io::stdin().lock(), &mut writer);
            input_ended.store(true, Ordering::Release);
            let _ = writer.shutdown(std::net::Shutdown::Both);
        });
        // Write binary RFB directly to the inherited pipe. This also passes
        // short handshake messages immediately without line buffering.
        use std::os::windows::io::AsHandle;
        let mut out = File::from(io::stdout().as_handle().try_clone_to_owned()?);
        let mut buf = vec![0; 256 * 1024];
        loop {
            if ended.load(Ordering::Acquire) {
                return Ok(());
            }
            let count = match io::Read::read(&mut stream, &mut buf) {
                Ok(n) => n,
                Err(e)
                    if matches!(
                        e.kind(),
                        io::ErrorKind::TimedOut | io::ErrorKind::WouldBlock
                    ) =>
                {
                    continue;
                }
                Err(e) if e.kind() == io::ErrorKind::ConnectionReset => return Ok(()),
                Err(e) => return Err(e.into()),
            };
            if count == 0 {
                return Ok(());
            }
            out.write_all(&buf[..count])?;
        }
    }
    // Called with the store lock, released before a guest can block on boot.
    fn boot(&self, s: &mut State, n: &str, display: &str) -> Result<Value> {
        let i = s.instances.get(n).context("unknown instance")?;
        idle(i)?;
        ensure!(
            !i.boot.as_ref().is_some_and(boot::Boot::needs_review),
            "请在实例菜单中确认安装结果，或选择仅下次开机使用的设备。"
        );
        let balanced_stream = display == "embedded" && graphics::supported(i);
        let cold_restart = boot::cold_restart(i, display);
        let (mut child, ssh, monitor) = engine::start(self, s, n, i, display)?;
        let result = (|| -> Result<_> {
            let mut run = engine::identify(&child, ssh, monitor)?;
            run.embedded = display == "embedded";
            run.balanced_stream = balanced_stream;
            run.cold_restart = cold_restart;
            let response = json!({"launched":run,"guest_ready":false});
            let instance = s.instances.get_mut(n).unwrap();
            boot::started(instance);
            instance.run = Some(run);
            self.save(s)?;
            Ok(response)
        })();
        if result.is_err() {
            let _ = child.kill();
            let _ = child.wait();
        }
        result
    }
    /// Hardware diagnostics must also work before a writable instance home exists.
    pub fn host_probe(a: &Value) -> Result<Value> {
        protocol::validate("host_probe", a)?;
        Ok(json!({"ax":format!("0x{:04X}",whp::run()?),"exit":"HLT","vcpus":1,"ram_bytes":4096}))
    }
    pub fn call(&self, op: &str, a: Value) -> Result<Value> {
        if op == "host_probe" {
            return Self::host_probe(&a);
        }
        protocol::validate(op, &a)?;
        if op.starts_with("ai_") {
            return ai::call(self, op, &a);
        }
        let lock = OpenOptions::new()
            .read(true)
            .write(true)
            .create(true)
            .truncate(false)
            .open(self.root.join("state.lock"))?;
        lock.lock()?;
        if op == "state_recover" {
            return self.recover_index(&a);
        }
        let mut s = self.read()?;
        if let Some(expected) = a.get("if_birth") {
            let n = ident(&a, "name")?;
            ensure!(
                s.instances
                    .get(&n)
                    .and_then(|i| i.run.as_ref())
                    .is_some_and(|r| expected == &r.born.to_string()),
                "process identity changed, operation refused"
            );
        }
        if let Some(expected) = a.get("if_disk_id") {
            let n = ident(&a, "name")?;
            ensure!(
                s.volumes
                    .get(&format!("{n}-os"))
                    .is_some_and(|v| expected == &v.id),
                "instance disk changed"
            );
        }
        let mut created = None;
        let mut retired = None;
        let mut reply = json!({"updated":true});
        match op {
            "inventory" => {
                // Persist the observed transition once, including offline auto-eject.
                if s.boot_changed {
                    self.save(&s)?;
                }
                self.seed_index();
                drop(lock);
                if a.get("name").is_some() {
                    let name = ident(&a, "name")?;
                    if let Some(i) = s.instances.get_mut(&name)
                        && i.run.as_ref().is_some_and(|r| r.monitor.is_some())
                        && let Some(paused) = engine::observed_pause(i)
                        && let Some(run) = i.run.as_mut()
                    {
                        run.paused = paused;
                    }
                }
                return self.inventory(&s);
            }
            "resource_usage" => {
                drop(lock);
                return engine::resources(self, &s);
            }
            "app_open" => {
                let n = ident(&a, "name")?;
                ensure!(
                    protocol::exec_enabled(&n),
                    "app_open requires VIOLET_EXEC=<instance>"
                );
                let i = s.instances.get(&n).context("unknown instance")?;
                ensure!(android::private(i), "persistent Android required");
                let pkg = string(&a, "package")?;
                ensure!(catalog::valid(pkg) && pkg.contains('.'), "invalid package");
                let secs = number(&a, "timeout", 150)?;
                ensure!((1..=180).contains(&secs), "timeout: 1..180");
                if let Some(id) = a.get("disk_id") {
                    ensure!(
                        id == &s.volumes[&format!("{n}-os")].id,
                        "shortcut points to a different instance"
                    );
                }
                ensure!(!i.run.as_ref().is_some_and(|r| r.paused), "instance paused");
                let started = i.run.is_none();
                if started {
                    self.boot(&mut s, &n, "embedded")?;
                }
                drop(lock);
                let i = &s.instances[&n];
                let ready = agent::wait(i, &json!({"timeout":secs}))?;
                android::command(self, i, "app_start", &a)?;
                let active = catalog::foreground(i, Some(pkg), 8)
                    .or_else(|_| catalog::foreground(i, None, 0))?;
                return Ok(
                    json!({"started":started,"ready_ms":ready["elapsed_ms"],"package":pkg,"foreground":active["package"],"activity":active["activity"],"confirmed":active["package"]==pkg}),
                );
            }
            "backup_create" => return backup::create(self, &s, &a),
            "backup_verify" => {
                drop(lock);
                return backup::verify(self, &a);
            }
            "backup_restore" => {
                let (result, path) = backup::restore(self, &mut s, &a)?;
                created = Some(path);
                reply = result;
            }
            "instance_create" => {
                let name = ident(&a, "name")?;
                ensure!(!s.instances.contains_key(&name), "instance exists");
                let kind = string(&a, "kind")?.to_owned();
                let cpu = number(&a, "cpu", 2)?;
                let memory_mib = number(&a, "memory_mib", 2048)?;
                ensure!(
                    (1..=64).contains(&cpu) && (512..=262144).contains(&memory_mib),
                    "CPU or RAM outside range"
                );
                let install = a.get("profile").is_some();
                let gpu = a["graphics"] == "virgl";
                ensure!(
                    a.get("graphics").is_none()
                        || (kind == "android"
                            && a.get("data_gib").is_some()
                            && a["iso"].as_str().is_some_and(|iso| iso
                                .to_ascii_lowercase()
                                .contains("bliss-v16."))),
                    "graphics requires persistent Bliss OS 16"
                );
                ensure!(
                    !install || (kind == "linux" && a["iso"].is_string() && memory_mib >= 1024),
                    "managed Alpine needs Linux, virt ISO and 1024+ MiB RAM"
                );
                ensure!(
                    a.get("media_mode").is_none() || (kind == "linux" && !install),
                    "media mode requires generic Linux"
                );
                let mut i = Instance {
                    kind: kind.clone(),
                    cpu,
                    memory_mib,
                    disks: BTreeMap::new(),
                    iso: None,
                    boot: None,
                    previous_iso: None,
                    virtio_video: None,
                    linux_compatibility: false,
                    fedora_whpx: false,
                    desktop_clipboard: None,
                    desktop_files: kind == "linux" && !install,
                    desktop_setup: String::new(),
                    fedora_auto: None,
                    avd: None,
                    nat: false,
                    gpu,
                    forwards: String::new(),
                    audio: false,
                    audio_buffered: false,
                    alpine: false,
                    run: None,
                };
                if kind == "linux" {
                    ensure!(
                        a.get("avd").is_none() && a.get("data_gib").is_none(),
                        "unexpected avd or data_gib"
                    );
                    if let Some(iso) = a.get("iso") {
                        i.iso = Some(valid_iso(iso.as_str().context("iso must be a filename")?)?)
                    }
                    if !install {
                        boot::configure(&mut i, &a)?;
                    }
                    let n = disk::size(
                        number(&a, "installed_gib", 8)?,
                        number(&a, "minimum_gib", 0)?,
                    )?;
                    let sys = format!("{name}-os");
                    ensure!(!s.volumes.contains_key(&sys), "system disk name taken");
                    let id = uid();
                    let p = self.path(&id);
                    disk::create(&p, n)?;
                    created = Some(p);
                    s.volumes.insert(
                        sys.clone(),
                        Volume {
                            id,
                            kind: "system".into(),
                            ext4: false,
                            size_gib: n,
                        },
                    );
                    i.disks.insert(sys, "rw".into());
                } else {
                    ensure!(kind == "android", "expected linux or android");
                    ensure!(
                        ["installed_gib", "minimum_gib"]
                            .iter()
                            .all(|k| a.get(k).is_none()),
                        "Android uses its AVD storage"
                    );
                    if a.get("iso").is_some() {
                        ensure!(a.get("avd").is_none(), "select either AVD or Live ISO");
                        i.iso = Some(valid_iso(string(&a, "iso")?)?);
                    } else {
                        let avd = string(&a, "avd")?;
                        ensure!(engine::valid_avd(avd), "invalid AVD name");
                        ensure!(
                            !s.instances.values().any(|j| j
                                .avd
                                .as_ref()
                                .is_some_and(|v| v.eq_ignore_ascii_case(avd))),
                            "AVD already linked"
                        );
                        i.avd = Some(avd.into());
                    }
                }
                reply = json!({"name":name,"instance":i});
                s.instances.insert(name.clone(), i);
                if install {
                    let sys = s.volumes[&format!("{name}-os")].id.clone();
                    let path = self.path(&sys);
                    let script = include_str!("alpine-install.sh")
                        .replace("\r\n", "\n")
                        .replace("@DISK@", &sys);
                    let install_result = (|| -> Result<()> {
                        disk::stamp(&path, &sys)?;
                        let r = live::batch(self, &mut s, &name, &script, None, None)?;
                        ensure!(
                            r["code"] == 0 && string(&r, "output")?.contains("Violet-Alpine-ready"),
                            "Alpine install failed: {}",
                            r["output"]
                        );
                        Ok(())
                    })();
                    if let Err(e) = install_result {
                        let _ = fs::remove_file(path);
                        return Err(e);
                    }
                    s.instances.get_mut(&name).unwrap().alpine = true;
                    reply["instance"] = json!(&s.instances[&name]);
                }
                if a.get("data_gib").is_some() {
                    created = Some(android::provision(
                        self,
                        &mut s,
                        &name,
                        number(&a, "data_gib", 16)?,
                    )?);
                    reply["instance"] = json!(&s.instances[&name]);
                }
            }
            "instance_persist" => {
                let name = ident(&a, "name")?;
                created = Some(android::provision(
                    self,
                    &mut s,
                    &name,
                    number(&a, "data_gib", 16)?,
                )?);
                reply = json!({"name":name,"instance":&s.instances[&name]});
            }
            "instances_configure" => {
                let names = a["names"].as_array().context("expected names")?;
                let cpu = number(&a, "cpu", 0)?;
                let ram = number(&a, "memory_mib", 0)?;
                ensure!(
                    (1..=64).contains(&cpu) && (512..=262144).contains(&ram),
                    "CPU or RAM outside range"
                );
                // The store lock spans validation and a single save. An error discards this copy.
                for value in names {
                    let name = ident(&json!({"name":value}), "name")?;
                    let i = s
                        .instances
                        .get_mut(&name)
                        .with_context(|| format!("unknown instance: {name}"))?;
                    idle(i).with_context(|| format!("{name} is running"))?;
                    ensure!(
                        !i.alpine || ram >= 1024,
                        "{name}: managed Alpine requires 1024+ MiB RAM"
                    );
                    i.cpu = cpu;
                    i.memory_mib = ram;
                }
                reply = json!({"updated":names.len(),"cpu":cpu,"memory_mib":ram});
            }
            "instance_configure" | "instance_settings" => {
                let name = ident(&a, "name")?;
                let i = s.instances.get_mut(&name).context("unknown instance")?;
                idle(i)?;
                let cpu = number(&a, "cpu", i.cpu)?;
                let ram = number(&a, "memory_mib", i.memory_mib)?;
                ensure!(
                    (1..=64).contains(&cpu) && (512..=262144).contains(&ram),
                    "CPU or RAM outside range"
                );
                if let Some(mode) = a.get("linux_video") {
                    ensure!(i.kind == "linux" && !i.alpine, "requires generic Linux");
                    i.virtio_video = match mode.as_str() {
                        Some("auto") => None,
                        Some("virtio") => Some(true),
                        Some("std") => Some(false),
                        _ => anyhow::bail!("unknown Linux display adapter"),
                    };
                }
                if let Some(mode) = a.get("linux_cpu") {
                    ensure!(boot::generic(i), "requires generic Linux");
                    let rescue = mode == "compatibility";
                    let fast = mode == "fedora_whpx";
                    if i.linux_compatibility != rescue || i.fedora_whpx != fast {
                        i.linux_compatibility = rescue;
                        i.fedora_whpx = fast;
                        i.fedora_auto = Some(fast);
                        i.desktop_setup.clear();
                    }
                }
                if let Some(mode) = a.get("clipboard") {
                    ensure!(
                        boot::generic(i) || android::private(i),
                        "clipboard requires desktop Linux or persistent Android"
                    );
                    let enabled = mode == "shared";
                    if i.desktop_clipboard != Some(enabled) && boot::generic(i) {
                        i.desktop_setup.clear();
                    }
                    i.desktop_clipboard = Some(enabled);
                }
                if let Some(mode) = a.get("linux_files") {
                    ensure!(boot::generic(i), "requires desktop Linux");
                    let enabled = mode == "shared";
                    if i.desktop_files != enabled {
                        i.desktop_files = enabled;
                        i.desktop_setup.clear();
                    }
                }
                if let Some(audio) = a.get("audio") {
                    ensure!(i.avd.is_none(), "audio output requires QEMU");
                    i.audio_buffered = audio == "dsound-buffered";
                    i.audio = audio == "dsound" || i.audio_buffered;
                }
                ensure!(
                    !i.alpine || ram >= 1024,
                    "managed Alpine requires 1024+ MiB RAM"
                );
                if let Some(g) = a.get("graphics") {
                    ensure!(
                        graphics::supported(i),
                        "VirGL requires persistent Bliss OS 16"
                    );
                    i.gpu = g == "virgl";
                }
                if let Some(network) = a.get("network") {
                    ensure!(
                        i.alpine || android::private(i),
                        "unsupported network profile"
                    );
                    let nat = network == "nat";
                    let forwards = a["forwards"].as_str().unwrap_or("").trim();
                    ensure!(
                        forwards.is_empty() || (i.alpine && nat),
                        "forwarding requires managed Alpine and NAT"
                    );
                    net::parse(forwards)?;
                    i.nat = nat;
                    i.forwards = forwards.into();
                } else {
                    ensure!(a.get("forwards").is_none(), "network required");
                }
                if let Some(iso) = a.get("iso") {
                    ensure!(
                        i.kind == "linux" && !i.alpine,
                        "cannot replace managed boot image"
                    );
                    boot::set_iso(i, iso.as_str().context("invalid ISO")?)?;
                }
                if boot::generic(i) {
                    boot::configure(i, &a)?;
                } else {
                    ensure!(
                        ["boot_order", "next_boot", "media_mode", "after_install"]
                            .iter()
                            .all(|k| a.get(k).is_none()),
                        "requires generic Linux"
                    );
                }
                i.cpu = cpu;
                i.memory_mib = ram;
                reply = json!({"cpu":cpu,"memory_mib":ram,"audio":i.audio,"audio_buffered":i.audio_buffered,"gpu":i.gpu});
            }
            "linux_network" => {
                let n = ident(&a, "name")?;
                let i = s.instances.get_mut(&n).context("unknown instance")?;
                idle(i)?;
                ensure!(i.alpine, "managed Alpine required");
                let nat = a["network"] == "nat";
                let ports = a["forwards"].as_str().unwrap_or("").trim();
                ensure!(nat || ports.is_empty(), "forwarding requires NAT");
                net::parse(ports)?;
                i.nat = nat;
                i.forwards = ports.into();
                reply = json!({"network":a["network"],"forwards":i.forwards});
            }
            "android_network" => {
                let name = ident(&a, "name")?;
                let i = s.instances.get_mut(&name).context("unknown instance")?;
                idle(i)?;
                ensure!(android::private(i), "requires persistent Android");
                i.nat = string(&a, "network")? == "nat";
                reply = json!({"network":a["network"]});
            }
            "instance_media" => {
                let n = ident(&a, "name")?;
                let i = s.instances.get_mut(&n).context("unknown instance")?;
                idle(i)?;
                ensure!(
                    i.kind == "linux" && !i.alpine,
                    "managed Alpine requires the original boot ISO"
                );
                boot::set_iso(i, string(&a, "iso")?)?;
            }
            "instance_optical" => {
                let n = ident(&a, "name")?;
                let i = s.instances.get_mut(&n).context("unknown instance")?;
                ensure!(boot::generic(i), "requires generic Linux");
                let disk = &s.volumes[&format!("{n}-os")].id;
                reply = boot::operate(self, i, &self.path(disk), &a)?;
                if a["operation"] == "status" {
                    return Ok(reply);
                }
            }
            "instance_clone" | "checkpoint_create" | "checkpoint_restore" => {
                let (data, p) = self.checkpoint(&mut s, op, &a)?;
                created = Some(p);
                reply = data;
            }
            "checkpoint_remove" => {
                let key = ident(&a, "checkpoint")?;
                ensure!(ident(&a, "confirm")? == key, "confirmation mismatch");
                retired =
                    Some(self.path(&s.checkpoints.remove(&key).context("unknown checkpoint")?.id));
            }
            "volume_clone" => {
                let name = ident(&a, "volume")?;
                let target = ident(&a, "target")?;
                ensure!(
                    !target.ends_with("-os") && !s.volumes.contains_key(&target),
                    "reserved or existing volume"
                );
                let v = s.volumes.get(&name).context("unknown volume")?;
                ensure!(
                    matches!(v.kind.as_str(), "data" | "shared"),
                    "use instance_clone for a private disk"
                );
                for i in s.instances.values().filter(|i| i.disks.contains_key(&name)) {
                    idle(i)?;
                }
                let size_gib = v.size_gib;
                let (id, path) = self.copy_disk(&v.id, size_gib, false)?;
                created = Some(path);
                s.volumes.insert(
                    target.clone(),
                    Volume {
                        kind: "data".into(),
                        ext4: v.ext4,
                        size_gib,
                        id,
                    },
                );
                reply = json!({"volume":target,"size_gib":size_gib});
            }
            "volume_compact" => {
                let name = ident(&a, "volume")?;
                let v = s.volumes.get(&name).context("unknown volume")?;
                let cursor = number(&a, "cursor", 0)?;
                if cursor != 0 || a.get("disk_id").is_some() {
                    ensure!(string(&a, "disk_id")? == v.id, "disk changed");
                }
                for i in s.instances.values().filter(|i| i.disks.contains_key(&name)) {
                    idle(i)?;
                }
                let mut info = disk::compact(
                    &self.path(&v.id),
                    v.size_gib,
                    cursor,
                    a["action"] == "reclaim",
                )?;
                info["disk_id"] = json!(v.id);
                return Ok(info);
            }
            "volume_create" => {
                let name = ident(&a, "volume")?;
                ensure!(
                    !name.ends_with("-os") && !s.volumes.contains_key(&name),
                    "reserved or existing volume"
                );
                let kind = string(&a, "kind")?;
                ensure!(matches!(kind, "data" | "shared"), "expected data or shared");
                let n = number(&a, "size_gib", 0)?;
                let id = uid();
                let p = self.path(&id);
                let ext4 = a.get("ext4_iso").is_some();
                disk::create(&p, n)?;
                if let Some(iso) = a["ext4_iso"].as_str()
                    && let Err(error) = live::prepare_volume(self, &id, n, iso)
                {
                    let _ = fs::remove_file(&p);
                    return Err(error);
                }
                created = Some(p);
                s.volumes.insert(
                    name.clone(),
                    Volume {
                        kind: kind.into(),
                        ext4,
                        size_gib: n,
                        id,
                    },
                );
                reply = json!({"volume":name,"size_gib":n});
            }
            "volume_attach" | "volume_detach" => {
                let n = ident(&a, "name")?;
                let vol = ident(&a, "volume")?;
                let v = s.volumes.get(&vol).context("unknown volume")?;
                ensure!(
                    !matches!(v.kind.as_str(), "system" | "android"),
                    "system disk is permanent"
                );
                let i = s.instances.get(&n).context("unknown instance")?;
                idle(i)?;
                ensure!(
                    i.kind == "linux",
                    "AVD backend does not support raw volumes"
                );
                if op == "volume_attach" {
                    let mode = a
                        .get("mode")
                        .and_then(Value::as_str)
                        .unwrap_or(if v.kind == "shared" { "ro" } else { "rw" });
                    ensure!(matches!(mode, "ro" | "rw"), "expected ro or rw");
                    ensure!(!i.disks.contains_key(&vol), "already attached");
                    for other in s.instances.values() {
                        if let Some(m) = other.disks.get(&vol) {
                            ensure!(
                                v.kind == "shared" && mode == "ro" && m == "ro",
                                "exclusive writer or private volume already attached"
                            );
                        }
                    }
                    s.instances
                        .get_mut(&n)
                        .unwrap()
                        .disks
                        .insert(vol, mode.into());
                } else {
                    ensure!(
                        s.instances
                            .get_mut(&n)
                            .unwrap()
                            .disks
                            .remove(&vol)
                            .is_some(),
                        "not attached"
                    );
                }
            }
            "volume_grow" => {
                let vol = ident(&a, "volume")?;
                for i in s.instances.values().filter(|i| i.disks.contains_key(&vol)) {
                    idle(i)?;
                }
                let v = s.volumes.get_mut(&vol).context("unknown volume")?;
                let n = number(&a, "size_gib", 0)?;
                ensure!(
                    n > v.size_gib && n <= disk::LIMIT,
                    "growth only; max 65536 GiB"
                );
                ensure!(
                    v.kind != "android" || n <= 512,
                    "maximum Android data disk is 512 GiB"
                );
                let f = OpenOptions::new().write(true).open(self.path(&v.id))?;
                f.set_len(n * disk::GIB)?;
                f.sync_all()?;
                v.size_gib = n;
                let automatic = v.ext4
                    && s.instances
                        .values()
                        .any(|i| i.alpine && i.disks.get(&vol).is_some_and(|m| m == "rw"))
                    || v.kind == "android"
                    || v.kind == "system"
                        && s.instances
                            .values()
                            .any(|i| i.alpine && i.disks.contains_key(&vol));
                reply = json!({"size_gib":n,"guest_resize_required":!automatic,"resize_on_boot":automatic});
            }
            "instance_remove" | "volume_remove" => {
                let n = ident(&a, "confirm")?;
                if op == "instance_remove" {
                    ensure!(ident(&a, "name")? == n, "confirmation mismatch");
                    idle(s.instances.get(&n).context("unknown instance")?)?;
                    s.instances.remove(&n);
                    if let Some(v) = s.volumes.remove(&format!("{n}-os")) {
                        retired = Some(self.path(&v.id));
                    }
                } else {
                    ensure!(ident(&a, "volume")? == n, "confirmation mismatch");
                    ensure!(
                        !s.instances.values().any(|i| i.disks.contains_key(&n)),
                        "detach first"
                    );
                    retired = Some(self.path(&s.volumes.remove(&n).context("unknown volume")?.id));
                }
            }
            "instance_pause" | "instance_resume" | "instance_stats" => {
                let name = ident(&a, "name")?;
                let i = s.instances.get_mut(&name).context("unknown instance")?;
                if op == "instance_stats" {
                    drop(lock);
                    return engine::stats(i);
                }
                reply = engine::pause(i, op == "instance_pause")?;
            }
            "instance_force_stop" => {
                let name = ident(&a, "name")?;
                ensure!(ident(&a, "confirm")? == name, "confirmation mismatch");
                let i = s.instances.get(&name).context("unknown instance")?;
                drop(lock);
                return engine::force_stop(i);
            }
            "linux_clipboard_get" | "linux_clipboard_set" => {
                let n = ident(&a, "name")?;
                ensure!(
                    protocol::exec_enabled(&n),
                    "{op} requires local desktop access"
                );
                let i = s.instances.get(&n).context("unknown instance")?;
                drop(lock);
                return clipboard::command(i, &a);
            }
            "app_foreground"
            | "app_wait"
            | "app_info"
            | "apk_install_set"
            | "guest_wait"
            | "guest_share_list"
            | "guest_share_push"
            | "android_clipboard_get"
            | "android_clipboard_set"
            | "guest_files"
            | "android_set_text"
            | "android_find"
            | "android_click"
            | "android_wait_for"
            | "app_catalog"
            | "android_info"
            | "android_display"
            | "android_swipe"
            | "android_text"
            | "android_ui"
            | "android_files"
            | "android_wait"
            | "guest_pull"
            | "android_status"
            | "apk_install"
            | "guest_push"
            | "app_list"
            | "app_start"
            | "app_stop"
            | "app_remove"
            | "android_key" => {
                let n = ident(&a, "name")?;
                ensure!(
                    protocol::exec_enabled(&n),
                    "{op} requires VIOLET_EXEC=<instance>"
                );
                let i = s.instances.get(&n).context("unknown instance")?;
                if op.starts_with("android_clipboard_") && a.get("if_birth").is_some() {
                    ensure!(
                        i.desktop_clipboard.unwrap_or(true)
                            && i.run.as_ref().is_some_and(|r| r.embedded && !r.paused),
                        "shared clipboard is disabled or the guest display is inactive"
                    );
                }
                drop(lock);
                if op == "guest_wait" {
                    return agent::wait(i, &a);
                }
                if boot::generic(i)
                    && matches!(
                        op,
                        "guest_files"
                            | "guest_push"
                            | "guest_pull"
                            | "guest_share_list"
                            | "guest_share_push"
                    )
                {
                    return linux_desktop::files(self, i, op, &a);
                }
                return android::command(self, i, op, &a);
            }
            "instance_plan" | "instance_start" | "instance_stop" | "guest_exec" | "guest_run"
            | "instance_screen" | "guest_key" | "guest_tap" => {
                let n = ident(&a, "name")?;
                let i = s.instances.get(&n).context("unknown instance")?;
                if op == "instance_plan" {
                    return Ok(serde_json::to_value(engine::plan(self, &s, &n, i, true)?)?);
                }
                if matches!(
                    op,
                    "guest_exec" | "guest_run" | "instance_screen" | "guest_key" | "guest_tap"
                ) {
                    ensure!(
                        protocol::exec_enabled(&n),
                        "{op} requires VIOLET_EXEC=<instance>"
                    );

                    if op == "guest_run" {
                        idle(i)?;
                        return live::batch(
                            self,
                            &mut s,
                            &n,
                            string(&a, "command")?,
                            Some(lock),
                            a["file"].as_str(),
                        );
                    }
                    if op == "guest_tap" {
                        return engine::tap(i, number(&a, "x", 0)?, number(&a, "y", 0)?);
                    }
                    if op == "instance_screen" && i.gpu {
                        drop(lock);
                        return agent::capture(self, i);
                    }
                    if op == "instance_screen" || op == "guest_key" {
                        return engine::control(self, i, a.get("key").and_then(Value::as_str));
                    }
                    drop(lock);
                    if android::private(i) || i.alpine {
                        return agent::exec(i, string(&a, "command")?);
                    }
                    return engine::exec(self, &n, i, string(&a, "command")?);
                }
                if op == "instance_stop" {
                    ensure!(
                        !i.run.as_ref().is_some_and(|r| r.paused),
                        "resume the instance before shutdown"
                    );
                    drop(lock);
                    return engine::stop(i);
                }
                idle(i)?;
                let display =
                    a["display"]
                        .as_str()
                        .unwrap_or(if i.gpu { "embedded" } else { "window" });
                ensure!(
                    !i.gpu || display != "window",
                    "VirGL requires embedded or headless display"
                );
                if linux_desktop::needs(i) && engine::can_prepare_linux() {
                    let disk = s.volumes[&format!("{n}-os")].id.clone();
                    drop(lock);
                    let media = download::desktop_alpine(self);
                    let _guard = OpenOptions::new()
                        .read(true)
                        .write(true)
                        .open(self.root.join("state.lock"))?;
                    _guard.lock()?;
                    let mut s = self.read()?;
                    let i = s.instances.get(&n).context("unknown instance")?;
                    idle(i)?;
                    ensure!(
                        s.volumes[&format!("{n}-os")].id == disk,
                        "instance disk changed"
                    );
                    if linux_desktop::needs(i) {
                        let failure = linux_desktop::prepare(self, &mut s, &n, media);
                        self.save(&s)?;
                        let mut result = self.boot(&mut s, &n, display)?;
                        if let Err(error) = failure {
                            result["linux_setup_notice"] = json!(format!("{error:#}"));
                        }
                        return Ok(result);
                    }
                    return self.boot(&mut s, &n, display);
                }
                return self.boot(&mut s, &n, display);
            }
            _ => bail!("unknown operation"),
        }
        if let Err(e) = self.save(&s) {
            if let Some(p) = created {
                let _ = fs::remove_file(p);
            }
            return Err(e);
        }
        if let Some(p) = retired {
            fs::remove_file(p).context("metadata removed; disk cleanup failed")?;
        }
        Ok(reply)
    }
}

pub fn run_ai_worker(id: &str) -> Result<()> {
    ai::worker(&Store::local()?, id)
}
