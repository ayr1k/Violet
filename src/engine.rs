use super::*;
use std::{
    io::{Read, Seek, SeekFrom},
    os::windows::process::CommandExt,
    process::{Child, Command, Stdio},
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, ERROR_INVALID_PARAMETER, FILETIME, GetLastError, WAIT_TIMEOUT},
    System::Threading::*,
};
#[derive(Serialize, Deserialize, Clone)]
pub(crate) struct Run {
    pid: u32,
    #[serde(default)]
    pub embedded: bool,
    #[serde(default)]
    pub paused: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub balanced_stream: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub cold_restart: bool,
    pub(crate) born: u64,
    #[serde(default)]
    pub(crate) monitor: Option<String>,
    #[serde(default)]
    ssh: Option<Ssh>,
}
#[derive(Serialize)]
pub(crate) struct Plan {
    pub program: Option<PathBuf>,
    pub args: Vec<String>,
    pub missing: Vec<String>,
    pub monitor: Option<String>,
    ssh: Option<Ssh>,
}

fn exe(key: &str, relative: &str) -> Option<PathBuf> {
    let supplied = std::env::var_os(key).map(PathBuf::from);
    let path = supplied.or_else(|| {
        if key == "VIOLET_QEMU" {
            if let Some(local) = std::env::current_exe()
                .ok()
                .and_then(|p| Some(p.parent()?.join("runtime").join(relative)))
                .filter(|p| p.is_file())
            {
                return Some(local);
            }
            return std::env::var_os("ProgramFiles").map(|v| PathBuf::from(v).join(relative));
        }
        std::env::var_os("ANDROID_HOME")
            .or_else(|| std::env::var_os("ANDROID_SDK_ROOT"))
            .map(PathBuf::from)
            .or_else(|| {
                std::env::var_os("LOCALAPPDATA").map(|v| PathBuf::from(v).join(r"Android\Sdk"))
            })
            .map(|v| v.join(relative))
    })?;
    (path.is_absolute()
        && path.is_file()
        && path
            .extension()
            .is_some_and(|s| s.eq_ignore_ascii_case("exe")))
    .then_some(path)
}
fn qemu() -> Option<PathBuf> {
    exe("VIOLET_QEMU", r"qemu\qemu-system-x86_64.exe")
}
pub fn can_prepare_linux() -> bool {
    qemu().is_some() && whp::available()
}
fn emulator() -> Option<PathBuf> {
    exe("VIOLET_EMULATOR", r"emulator\emulator.exe")
}
fn adb() -> Option<PathBuf> {
    exe("VIOLET_ADB", r"platform-tools\adb.exe")
}
pub fn valid_avd(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 96
        && !s.starts_with(['-', '.'])
        && s.bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"_-.".contains(&b))
}
fn avds() -> Vec<String> {
    let dir = std::env::var_os("ANDROID_AVD_HOME")
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("USERPROFILE").map(|p| PathBuf::from(p).join(r".android\avd"))
        });
    let mut list = dir
        .and_then(|d| fs::read_dir(d).ok())
        .into_iter()
        .flatten()
        .flatten()
        .filter_map(|e| {
            let f = e.file_name().into_string().ok()?;
            f.strip_suffix(".ini")
                .filter(|s| valid_avd(s))
                .map(str::to_owned)
        })
        .collect::<Vec<_>>();
    list.sort();
    list
}
pub fn doctor() -> Value {
    json!({"whp":whp::available(),"qemu":qemu(),"emulator":emulator(),"adb":adb(),"avds":avds()})
}
fn process_birth(pid: u32) -> Result<Option<u64>> {
    unsafe {
        let h = OpenProcess(
            PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE_RIGHT,
            0,
            pid,
        );
        if h.is_null() {
            if GetLastError() == ERROR_INVALID_PARAMETER {
                return Ok(None);
            }
            return Err(std::io::Error::last_os_error()).context("cannot verify engine process");
        }
        let mut t = [FILETIME::default(); 4];
        let live = WaitForSingleObject(h, 0) == WAIT_TIMEOUT;
        let ok = GetProcessTimes(h, &mut t[0], &mut t[1], &mut t[2], &mut t[3]);
        CloseHandle(h);
        if !live {
            return Ok(None);
        }
        ensure!(ok != 0, "cannot verify engine creation time");
        Ok(Some(
            ((t[0].dwHighDateTime as u64) << 32) | t[0].dwLowDateTime as u64,
        ))
    }
}
const SYNCHRONIZE_RIGHT: u32 = 0x0010_0000;
pub fn refresh(i: &mut Instance) -> Result<()> {
    if let Some(r) = &i.run
        && process_birth(r.pid)? != Some(r.born)
    {
        i.run = None;
    }
    Ok(())
}
pub fn identify(child: &Child, ssh: Option<Ssh>, monitor: Option<String>) -> Result<Run> {
    Ok(Run {
        pid: child.id(),
        embedded: false,
        paused: false,
        balanced_stream: false,
        cold_restart: false,
        monitor,
        ssh,
        born: process_birth(child.id())?.context("engine exited")?,
    })
}
pub fn drive(p: &Path) -> String {
    p.to_string_lossy().replace(',', ",,")
}
pub fn plan(store: &Store, s: &State, n: &str, i: &Instance, interactive: bool) -> Result<Plan> {
    let mut missing = Vec::new();
    let ssh = if i.kind == "linux" && !i.alpine {
        access(store, n)?
    } else {
        None
    };
    if !i.linux_compatibility && !whp::available() {
        missing.push("WHP".into());
    }
    let mut monitor = None;
    let (program, args) = if let Some(avd) = &i.avd {
        ensure!(valid_avd(avd), "invalid AVD");
        if emulator().is_none() {
            missing.push("Android Emulator".into())
        }
        if !avds().contains(avd) {
            missing.push(format!("AVD {avd}"))
        }
        (
            emulator(),
            vec![
                "-avd".into(),
                avd.clone(),
                "-accel".into(),
                "on".into(),
                "-gpu".into(),
                "auto".into(),
                "-cores".into(),
                i.cpu.to_string(),
                "-memory".into(),
                i.memory_mib.to_string(),
            ],
        )
    } else {
        if qemu().is_none() {
            missing.push("QEMU x86_64".into())
        }
        let id = Uuid::new_v4().to_string();
        monitor = Some(id.clone());
        let mut args = vec![
            "-name".into(),
            format!("Violet-{n}"),
            "-accel".into(),
            if i.linux_compatibility {
                "tcg,thread=multi"
            } else {
                "whpx"
            }
            .into(),
            "-smp".into(),
            i.cpu.to_string(),
            "-m".into(),
            i.memory_mib.to_string(),
            "-uuid".into(),
            id.clone(),
            "-qmp".into(),
            format!("unix:{},server=on,wait=off", drive(&qmp::path(&id)?)),
            "-nic".into(),
            if android::private(i) && i.nat {
                "user,model=e1000,ipv6=off".into()
            } else if i.alpine && i.nat {
                net::nic(&i.forwards)?
            } else if i.kind == "android" || i.alpine {
                "none".into()
            } else {
                network(ssh.as_ref())
            },
            "-device".into(),
            "usb-ehci".into(),
            "-device".into(),
            "usb-tablet".into(),
        ];
        // On older WHPX engines the guest boot argument is also needed. Newer
        // engines honor these per-VM CPU feature overrides directly.
        if i.linux_compatibility || i.fedora_whpx {
            args.extend(["-cpu".into(), "max,cet-ss=off,cet-ibt=off".into()]);
        }
        if i.audio {
            args.extend(
                [
                    "-audiodev",
                    if i.audio_buffered {
                        "dsound,id=violetout,out.frequency=48000,out.channels=2,out.buffer-length=80000,timer-period=10000"
                    } else {
                        "dsound,id=violetout"
                    },
                    "-device",
                    "intel-hda",
                    "-device",
                    "hda-output,audiodev=violetout",
                ]
                .map(String::from),
            );
        }
        if i.kind == "linux" {
            let disk_thread = if boot::generic(i) {
                args.extend([
                    "-object".into(),
                    "iothread,id=violetdisk,poll-max-ns=0".into(),
                ]);
                ",iothread=violetdisk"
            } else {
                ""
            };
            // Use a paravirtualized 2D adapter for the catalog desktop profiles.
            // Keep unknown installers and managed consoles on the legacy path.
            let desktop = i
                .iso
                .as_ref()
                .or(i.previous_iso.as_ref())
                .is_some_and(|iso| {
                    let iso = iso.to_ascii_lowercase();
                    iso.starts_with("xubuntu-24.04.")
                        || iso.starts_with("fedora-workstation-live-44-")
                });
            if !i.alpine && i.virtio_video.unwrap_or(desktop) {
                args.extend(["-vga".into(), "virtio".into()]);
            }
            let system = format!("{n}-os");
            for name in std::iter::once(&system).chain(i.disks.keys().filter(|k| *k != &system)) {
                let v = s.volumes.get(name).context("unknown drive")?;
                let path = store.path(&v.id);
                let drive_id = format!("disk{}", &v.id[..18]);
                let ro = if i.disks[name] == "ro" { "on" } else { "off" };
                args.extend([
                    "-drive".into(),
                    format!(
                        "file={},format=raw,if=none,id={drive_id},readonly={ro}",
                        drive(&path)
                    ),
                    "-device".into(),
                    format!(
                        "virtio-blk-pci,drive={drive_id},serial={}{disk_thread}",
                        &v.id[..18]
                    ),
                ]);
            }
        } else {
            if android::private(i) {
                let v = &s.volumes[&format!("{n}-os")];
                args.extend([
                    "-drive".into(),
                    format!(
                        "file={},format=raw,if=ide,index=0",
                        drive(&store.path(&v.id))
                    ),
                    "-device".into(),
                    "virtio-serial-pci".into(),
                    "-chardev".into(),
                    format!(
                        "socket,id=violetagent,path={},server=on,wait=off",
                        drive(&agent::agent_path(&id)?)
                    ),
                    "-device".into(),
                    "virtserialport,chardev=violetagent,name=violet".into(),
                ]);
            }
            args.extend(
                [
                    "-vga",
                    "virtio",
                    "-no-reboot",
                    "-append",
                    if i.iso.as_deref().is_some_and(|iso| iso.to_ascii_lowercase().contains("bliss")) {
                        "root=/dev/ram0 SETUPWIZARD=0 SRC= DATA= console=tty0 HWACCEL=0 VIRT_WIFI=0"
                    } else {
                        "root=/dev/ram0 SETUPWIZARD=0 SRC= DATA= console=tty0 GRALLOC=gbm HWACCEL=0 VIRT_WIFI=0"
                    },
                ]
                .map(String::from),
            );
        }
        if i.gpu {
            ensure!(graphics::supported(i), "invalid graphics profile");
            let k = args
                .iter()
                .position(|x| x == "-vga")
                .context("missing VGA")?;
            args[k] = "-device".into();
            args[k + 1] = "virtio-vga-gl".into();
            let p = args
                .iter()
                .position(|x| x == "-append")
                .context("missing boot args")?
                + 1;
            args[p] = args[p].replace("HWACCEL=0 ", "");
        }
        // The compositor path is also available with SwiftShader. Keep RFB as a fallback.
        if graphics::supported(i) {
            args.extend([
                "-chardev".into(),
                format!(
                    "socket,id=violetvideo,path={},server=on,wait=off",
                    drive(&qmp::path(&id)?.with_extension("vid"))
                ),
                "-device".into(),
                "virtserialport,chardev=violetvideo,name=violetvideo".into(),
            ]);
        }
        // Managed installation and volume formatting boot directly into a batch kernel.
        if interactive && boot::generic(i) {
            boot::append(store, i, &id, &mut args, &mut missing)?;
        } else if let Some(iso) = &i.iso {
            let path = store.root.join("images").join(valid_iso(iso)?);
            if !path.is_file() {
                missing.push(format!("ISO {iso}"))
            }
            args.extend([
                "-drive".into(),
                format!("file={},media=cdrom,format=raw,readonly=on", drive(&path)),
                "-boot".into(),
                "order=c,once=d".into(),
            ]);
        }
        (qemu(), args)
    };
    Ok(Plan {
        program,
        args,
        missing,
        monitor,
        ssh,
    })
}
pub fn start(
    store: &Store,
    s: &State,
    n: &str,
    i: &Instance,
    display: &str,
) -> Result<(Child, Option<Ssh>, Option<String>)> {
    let mut spec = plan(store, s, n, i, true)?;
    if boot::cold_restart(i, display) {
        // WHPX can pause on an in-process CPU reset. The desktop
        // relaunches the instance on QMP's guest-reset shutdown event.
        spec.args.push("-no-reboot".into());
    }
    ensure!(
        spec.missing.is_empty(),
        "missing: {}",
        spec.missing.join(", ")
    );
    let _media = if i.alpine {
        let media = live::Media::load(store, i, &mut spec.args)?;
        let script = media.0.join("job.sh");
        fs::write(
            &script,
            agent::alpine_script(
                if i.nat {
                    include_str!("alpine-network.sh")
                } else {
                    ""
                },
                &live::mounts(s, i)?,
            ),
        )?;
        let id = spec.monitor.as_deref().context("missing Alpine monitor")?;
        spec.args.extend([
            "-append".into(),
            format!("{} violet.job=1", live::ROOT_ARGS),
            "-device".into(),
            "virtio-serial-pci".into(),
            "-chardev".into(),
            format!(
                "socket,id=violetagent,path={},server=on,wait=off",
                drive(&agent::agent_path(id)?)
            ),
            "-device".into(),
            "virtserialport,chardev=violetagent,name=violet".into(),
            "-fw_cfg".into(),
            format!("name=opt/violet,file={}", drive(&script)),
            "-serial".into(),
            if std::env::var_os("VIOLET_BOOT_LOG").is_some() {
                format!("file:{}", drive(&store.root.join(format!("boot-{n}.log"))))
            } else {
                "null".into()
            },
        ]);
        Some(media)
    } else if i.kind == "android" && i.iso.is_some() {
        let media = live::Media::load(store, i, &mut spec.args)?;
        if android::private(i) {
            let disk = &s.volumes[&format!("{n}-os")];
            if std::env::var_os("VIOLET_BOOT_LOG").is_some() {
                spec.args.extend([
                    "-serial".into(),
                    format!("file:{}", drive(&store.root.join(format!("boot-{n}.log")))),
                ]);
            }
            android::overlay(&media.0.join("initrd"), &disk.id)?;
        }
        Some(media)
    } else {
        None
    };
    let clip = display == "embedded" && boot::generic(i) && i.desktop_clipboard == Some(true);
    let files = linux_desktop::files_enabled(i);
    if clip || files {
        let id = spec.monitor.as_deref().context("missing Linux monitor")?;
        spec.args
            .extend(["-device".into(), "virtio-serial-pci".into()]);
        if clip {
            spec.args.extend([
                "-chardev".into(),
                format!(
                    "socket,id=violetclipboard,path={},server=on,wait=off",
                    drive(&clipboard::path(id)?)
                ),
                "-device".into(),
                "virtserialport,chardev=violetclipboard,name=org.violet.clipboard".into(),
            ]);
        }
        if files {
            spec.args.extend([
                "-chardev".into(),
                format!(
                    "socket,id=violetfiles,path={},server=on,wait=off",
                    drive(&agent::agent_path(id)?)
                ),
                "-device".into(),
                "virtserialport,chardev=violetfiles,name=org.violet.files".into(),
            ]);
        }
    }
    if display == "embedded" {
        let id = spec
            .monitor
            .as_deref()
            .context("embedded mode requires QEMU")?;
        spec.args.extend([
            "-display".into(),
            "none".into(),
            "-vnc".into(),
            format!("unix:{}", drive(&qmp::display(id)?)),
            // A long-lived mouse connection must never occupy the control monitor.
            "-qmp".into(),
            format!(
                "unix:{},server=on,wait=off",
                drive(&qmp::path(id)?.with_extension("ptr"))
            ),
        ]);
    }
    if display == "embedded" && android::private(i) {
        let id = spec.monitor.as_deref().context("missing monitor")?;
        spec.args.extend([
            "-chardev".into(),
            format!(
                "socket,id=violetpointer,path={},server=on,wait=off",
                drive(&qmp::path(id)?.with_extension("vpt"))
            ),
            "-device".into(),
            "virtserialport,chardev=violetpointer,name=violetpointer".into(),
        ]);
    }
    if display == "headless" {
        if i.avd.is_some() {
            spec.args.push("-no-window".into())
        } else {
            spec.args.extend(["-display".into(), "none".into()])
        }
    }
    if i.gpu {
        let d = spec
            .args
            .iter()
            .position(|x| x == "-display")
            .context("GPU display missing")?;
        spec.args[d + 1] = "egl-headless".into();
        if let Some(v) = spec.args.iter().position(|x| x == "-vnc") {
            spec.args.drain(v..v + 2);
        }
        // The guest compositor is read directly. Windows ANGLE cannot export a QEMU scanout.
    }
    let log = store.root.join("logs").join(format!("vm-{n}.log"));
    let output = File::create(&log)?;
    let mut child = Command::new(spec.program.context("engine not installed")?)
        .args(spec.args)
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(Stdio::null())
        .stdout(output.try_clone()?)
        .stderr(output)
        .spawn()?;
    std::thread::sleep(Duration::from_millis(350));
    if let Some(status) = child.try_wait()? {
        bail!("engine exited ({status}); {}", log.display())
    }
    if let Some(id) = &spec.monitor {
        let start = Instant::now();
        loop {
            match qmp::Monitor::open(id).and_then(|mut m| m.call("query-status", json!({}))) {
                Ok(_) => break,
                Err(e)
                    if start.elapsed() > Duration::from_secs(8) || child.try_wait()?.is_some() =>
                {
                    let _ = child.kill();
                    let _ = child.wait();
                    bail!("QEMU initialization failed: {e:#}; {}", log.display())
                }
                Err(_) => std::thread::sleep(Duration::from_millis(100)),
            }
        }
    }
    Ok((child, spec.ssh, spec.monitor))
}
pub fn verified_monitor_id(i: &Instance) -> Result<&str> {
    let _verified = monitor(i)?;
    i.run
        .as_ref()
        .and_then(|r| r.monitor.as_deref())
        .context("engine not running")
}
pub(crate) fn monitor(i: &Instance) -> Result<qmp::Monitor> {
    let r = i.run.as_ref().context("instance not running")?;
    ensure!(process_birth(r.pid)? == Some(r.born), "engine has exited");
    qmp::Monitor::open(r.monitor.as_deref().context("no interactive QMP monitor")?)
}
pub fn viewer(i: &Instance) -> Result<std::net::TcpStream> {
    let run = i.run.as_ref().context("instance stopped")?;
    ensure!(run.embedded, "not launched in embedded mode");
    let _identity = monitor(i)?;
    qmp::Monitor::connect_local(qmp::display(
        run.monitor.as_deref().context("missing monitor")?,
    )?)
}
// Absolute tablet events avoid the relative-pointer interpretation of some RFB guests.
pub fn pointer(i: &Instance) -> Result<()> {
    ensure!(
        i.run.as_ref().is_some_and(|r| r.embedded),
        "embedded display required"
    );
    let id = verified_monitor_id(i)?;
    let mut mon = qmp::Monitor::open_at(id, qmp::path(id)?.with_extension("ptr"))?;
    let mut logical = android::private(i)
        .then(|| pointer::AndroidPointer::new(id))
        .transpose()?;
    let mut buf = [0u8; 5];
    let mut held = 0;
    let mut keys = std::collections::BTreeSet::new();
    let mut input = std::io::stdin().lock();
    let button = |name: &str, down: bool| json!({"type":"btn","data":{"button":name,"down":down}});
    let axis = |axis: &str, v: u16| json!({"type":"abs","data":{"axis":axis,"value":v.min(32767)}});
    while input.read_exact(&mut buf).is_ok() {
        let mask = buf[0];
        if mask == 128 || mask == 129 {
            let code = buf[1];
            let down = mask == 129;
            if down {
                keys.insert(code);
            } else {
                keys.remove(&code);
            }
            mon.call("input-send-event",json!({"events":[{"type":"key","data":{"down":down,"key":{"type":"number","data":code}}}]}))?;
            continue;
        }
        let x = u16::from_be_bytes([buf[1], buf[2]]);
        let y = u16::from_be_bytes([buf[3], buf[4]]);
        if matches!(mask,144..=153|160..=169|176..=185|190) {
            if let Some(guest) = logical.as_mut() {
                guest.touch(mask, x, y)?;
            }
            continue;
        }
        if mask == 130 {
            if let Some(guest) = logical.as_mut() {
                guest.touch(190, 0, 0)?;
                guest.resize(x, y);
            }
            continue;
        }
        if held == 0
            && let Some(guest) = logical.as_mut()
            && guest.send(mask, x, y)?
        {
            continue;
        }
        mon.call(
            "input-send-event",
            json!({"events":[axis("x",x),axis("y",y)]}),
        )?;
        if mask != held {
            let mut events = Vec::new();
            for (bit, name) in [
                (1, "left"),
                (4, "right"),
                (8, "wheel-up"),
                (16, "wheel-down"),
            ] {
                if (held ^ mask) & bit != 0 {
                    events.push(button(name, mask & bit != 0))
                }
            }
            if !events.is_empty() {
                mon.call("input-send-event", json!({"events":events}))?;
            }
            held = mask;
        }
    }
    for code in keys {
        mon.call("input-send-event",json!({"events":[{"type":"key","data":{"down":false,"key":{"type":"number","data":code}}}]}))?;
    }
    if held != 0 {
        mon.call(
            "input-send-event",
            json!({"events":[button("left",false),button("right",false)]}),
        )?;
    }
    Ok(())
}
pub fn tap(i: &Instance, x: u64, y: u64) -> Result<Value> {
    ensure!(x <= 10000 && y <= 10000, "tap range 0..10000");
    let mut m = monitor(i)?;
    let axis = |axis: &str, value: u64| json!({"type":"abs","data":{"axis":axis,"value":value*32767/10000}});
    let btn = |down: bool| json!({"type":"btn","data":{"button":"left","down":down}});
    m.call(
        "input-send-event",
        json!({"events":[axis("x",x),axis("y",y)]}),
    )?;
    m.call("input-send-event", json!({"events":[btn(true)]}))?;
    std::thread::sleep(Duration::from_millis(90));
    m.call("input-send-event", json!({"events":[btn(false)]}))?;
    Ok(json!({"x":x,"y":y}))
}
pub fn control(store: &Store, i: &Instance, key: Option<&str>) -> Result<Value> {
    let mut m = monitor(i)?;
    if let Some(key) = key {
        ensure!(
            !key.is_empty()
                && key.len() < 32
                && key.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_'),
            "invalid qcode"
        );
        m.call("send-key", json!({"keys":[{"type":"qcode","data":key}]}))?;
        return Ok(json!({"sent":key}));
    }
    let path = store.root.join("screens").join(format!("{}.png", uid()));
    m.call("screendump", json!({"filename":path,"format":"png"}))?;
    ensure!(path.is_file(), "missing screenshot");
    Ok(json!({"path":path}))
}
pub fn pause(i: &mut Instance, paused: bool) -> Result<Value> {
    let mut m = monitor(i)?;
    let before = m.call("query-status", json!({}))?;
    let expected = if paused { "paused" } else { "running" };
    let state = string(&before, "status")?;
    ensure!(
        matches!(state, "running" | "paused"),
        "cannot change VM in state {state}"
    );
    if state != expected {
        m.call(if paused { "stop" } else { "cont" }, json!({}))?;
        let after = m.call("query-status", json!({}))?;
        ensure!(
            after["status"] == expected,
            "transition not confirmed: {after}"
        );
    }
    i.run.as_mut().context("instance stopped")?.paused = paused;
    Ok(json!({"status":expected,"changed":state!=expected}))
}
pub fn stats(i: &Instance) -> Result<Value> {
    let run = i.run.as_ref().context("instance stopped")?;
    let status = if run.monitor.is_some() {
        monitor(i)?.call("query-status", json!({}))?["status"].clone()
    } else {
        json!("running")
    };
    let mut sample = sample_process(run)?;
    sample["status"] = status;
    Ok(sample)
}
pub fn observed_pause(i: &Instance) -> Option<bool> {
    match monitor(i).ok()?.call("query-status", json!({})).ok()?["status"].as_str()? {
        "running" => Some(false),
        "paused" => Some(true),
        _ => None,
    }
}
fn sample_process(run: &Run) -> Result<Value> {
    use windows_sys::Win32::System::ProcessStatus::{
        K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS,
    };
    let mut counters = PROCESS_MEMORY_COUNTERS {
        cb: size_of::<PROCESS_MEMORY_COUNTERS>() as u32,
        ..Default::default()
    };
    let mut t = [FILETIME::default(); 4];
    let mut io = IO_COUNTERS::default();
    unsafe {
        let h = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, 0, run.pid);
        ensure!(!h.is_null(), "cannot open engine process");
        let ok = GetProcessTimes(h, &mut t[0], &mut t[1], &mut t[2], &mut t[3]) != 0
            && K32GetProcessMemoryInfo(h, &mut counters, counters.cb) != 0
            && GetProcessIoCounters(h, &mut io) != 0;
        CloseHandle(h);
        ensure!(ok, "cannot sample engine process");
    }
    let ticks = |f: FILETIME| ((f.dwHighDateTime as u64) << 32) | f.dwLowDateTime as u64;
    ensure!(ticks(t[0]) == run.born, "process identity changed");
    Ok(
        json!({"born":run.born,"pid":run.pid,"cpu_ms":(ticks(t[2])+ticks(t[3]))/10000,
        "working_set_bytes":counters.WorkingSetSize,"peak_working_set_bytes":counters.PeakWorkingSetSize,
        "read_bytes":io.ReadTransferCount,"written_bytes":io.WriteTransferCount}),
    )
}
// This is intentionally independent of QMP. Sampling a large group must not
// take over the interactive monitor or wait for a blocked guest.
pub fn resources(store: &Store, s: &State) -> Result<Value> {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::{
        Storage::FileSystem::GetDiskFreeSpaceExW,
        System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX},
    };
    let mut memory = MEMORYSTATUSEX {
        dwLength: size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    ensure!(
        unsafe { GlobalMemoryStatusEx(&mut memory) } != 0,
        "host memory information unavailable"
    );
    let path = store
        .root
        .as_os_str()
        .encode_wide()
        .chain([0])
        .collect::<Vec<_>>();
    let mut free = 0u64;
    let has_disk = unsafe {
        GetDiskFreeSpaceExW(
            path.as_ptr(),
            &mut free,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
        )
    } != 0;
    let mut processes = json!({});
    for (name, i) in &s.instances {
        if let Some(r) = &i.run {
            let mut data = sample_process(r)
                .unwrap_or_else(|_| json!({"pid":r.pid,"born":r.born,"unavailable":true}));
            data["paused"] = json!(r.paused);
            data["cpu"] = json!(i.cpu);
            data["memory_mib"] = json!(i.memory_mib);
            processes[name] = data;
        }
    }
    let ms = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_millis();
    let storage = s
        .volumes
        .values()
        .map(|v| disk::allocated(&store.path(&v.id)))
        .sum::<Option<u64>>();
    let snapshots = s
        .checkpoints
        .values()
        .map(|v| disk::allocated(&store.path(&v.id)))
        .sum::<Option<u64>>();
    Ok(
        json!({"time_ms":ms,"logical_cpus":std::thread::available_parallelism()?.get(),
    "physical_bytes":memory.ullTotalPhys,"available_bytes":memory.ullAvailPhys,
    "disk_free_bytes":has_disk.then_some(free),"volume_bytes":storage,"checkpoint_bytes":snapshots,
    "processes":processes}),
    )
}
pub fn force_stop(i: &Instance) -> Result<Value> {
    monitor(i)?.call("quit", json!({}))?;
    Ok(json!({"shutdown_requested":true,"forced":true}))
}
pub fn stop(i: &Instance) -> Result<Value> {
    ensure!(i.run.is_some(), "instance not running");
    if android::private(i) {
        let r = agent::exec(i, "sync; reboot -p")?;
        ensure!(r["code"] == 0, "Android rejected shutdown");
    } else if i.avd.is_some() {
        let serial = target(i)?;
        let res = adb_cmd(&["-s", &serial, "shell", "reboot", "-p"], 8)?;
        ensure!(
            res["code"] == 0,
            "Android rejected shutdown: {}",
            res["stderr"]
        );
    } else {
        let mut mon = monitor(i)?;
        mon.call(
            if i.kind == "android" {
                "quit"
            } else {
                "system_powerdown"
            },
            json!({}),
        )?;
    }
    Ok(json!({"shutdown_requested":true}))
}
fn tail(file: &mut File) -> Result<(String, bool)> {
    let len = file.metadata()?.len();
    let start = len.saturating_sub(64 * 1024);
    file.seek(SeekFrom::Start(start))?;
    let mut buf = Vec::new();
    file.take(65536).read_to_end(&mut buf)?;
    Ok((String::from_utf8_lossy(&buf).into_owned(), start != 0))
}
fn adb_cmd(args: &[&str], timeout: u64) -> Result<Value> {
    capture(adb().context("ADB not configured")?, args, timeout)
}
fn capture(exe: PathBuf, args: &[&str], timeout: u64) -> Result<Value> {
    use std::os::windows::fs::OpenOptionsExt;
    use windows_sys::Win32::Storage::FileSystem::FILE_FLAG_DELETE_ON_CLOSE;
    let tmp = || {
        OpenOptions::new()
            .read(true)
            .write(true)
            .create_new(true)
            .custom_flags(FILE_FLAG_DELETE_ON_CLOSE)
            .open(std::env::temp_dir().join(format!("violet-{}.tmp", uid())))
    };
    let mut out = tmp()?;
    let mut err = tmp()?;
    let mut c = Command::new(exe)
        .args(args)
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(Stdio::null())
        .stdout(out.try_clone()?)
        .stderr(err.try_clone()?)
        .spawn()?;
    let start = Instant::now();
    let status = loop {
        if let Some(status) = c.try_wait()? {
            break status;
        }
        if start.elapsed() > Duration::from_secs(timeout)
            || out.metadata()?.len() + err.metadata()?.len() > 8 * 1024 * 1024
        {
            let _ = c.kill();
            let _ = c.wait();
            bail!("guest transport timeout or output limit");
        }
        std::thread::sleep(Duration::from_millis(40));
    };
    let (stdout, a) = tail(&mut out)?;
    let (stderr, b) = tail(&mut err)?;
    Ok(json!({"code":status.code(),"stdout":stdout,"stderr":stderr,"truncated":a||b}))
}
fn target(i: &Instance) -> Result<String> {
    ensure!(i.run.is_some(), "instance not running");
    let avd = i
        .avd
        .as_ref()
        .context("guest_exec currently needs Android ADB")?;
    let devices = adb_cmd(&["devices"], 6)?;
    for line in string(&devices, "stdout")?.lines() {
        let Some((serial, "device")) = line.split_once('\t') else {
            continue;
        };
        if serial
            .strip_prefix("emulator-")
            .is_some_and(|s| s.parse::<u16>().is_ok())
        {
            let name = adb_cmd(&["-s", serial, "emu", "avd", "name"], 4)?;
            if name["code"] == 0 && string(&name, "stdout")?.lines().next() == Some(avd) {
                return Ok(serial.into());
            }
        }
    }
    bail!("AVD not ready or not found")
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Ssh {
    port: u16,
    user: String,
}
fn access(store: &Store, name: &str) -> Result<Option<Ssh>> {
    let cfg = store.root.join("access").join(format!("ssh-{name}.json"));
    if !cfg.try_exists()? {
        return Ok(None);
    }
    let spec: Ssh = serde_json::from_reader(File::open(cfg)?)?;
    ensure!(
        spec.port >= 1024
            && !spec.user.is_empty()
            && spec.user.len() <= 64
            && !spec.user.starts_with('-')
            && spec
                .user
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b"_-".contains(&b)),
        "invalid local ssh configuration"
    );
    Ok(Some(spec))
}
fn network(ssh: Option<&Ssh>) -> String {
    let mut spec = String::from("user,model=virtio-net-pci");
    if let Some(ssh) = ssh {
        spec.push_str(&format!(",hostfwd=tcp:127.0.0.1:{}-:22", ssh.port));
    }
    spec
}
pub fn exec(store: &Store, name: &str, i: &Instance, command: &str) -> Result<Value> {
    ensure!(
        !command.is_empty() && command.len() <= 8192 && !command.contains('\0'),
        "invalid command"
    );
    let run = i.run.as_ref().context("instance not running")?;
    ensure!(
        process_birth(run.pid)? == Some(run.born),
        "engine has exited"
    );
    if i.avd.is_some() {
        return adb_cmd(&["-s", &target(i)?, "shell", command], 60);
    }
    let access = run
        .ssh
        .as_ref()
        .context("configure access/ssh-<name>.json before startup")?;
    let key = store.root.join("access").join(format!("ssh-{name}.key"));
    ensure!(key.is_file(), "missing per-instance SSH identity");
    let bin = std::env::var_os("SystemRoot")
        .map(PathBuf::from)
        .context("Windows directory missing")?
        .join(r"System32\OpenSSH\ssh.exe");
    let port = access.port.to_string();
    capture(
        bin,
        &[
            "-F",
            "none",
            "-T",
            "-o",
            "BatchMode=yes",
            "-o",
            "ConnectTimeout=6",
            "-o",
            "StrictHostKeyChecking=yes",
            "-o",
            "IdentitiesOnly=yes",
            "-o",
            "ForwardAgent=no",
            "-o",
            "ClearAllForwardings=yes",
            "-i",
            key.to_str().context("bad key path")?,
            "-p",
            &port,
            "-l",
            &access.user,
            "127.0.0.1",
            command,
        ],
        60,
    )
}
