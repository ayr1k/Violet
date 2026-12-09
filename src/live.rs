use super::*;
use std::{
    io::Read,
    os::windows::process::CommandExt,
    process::{Child, Command, Stdio},
    sync::mpsc,
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::System::Threading::CREATE_NO_WINDOW;

pub struct Media(pub(crate) PathBuf);
impl Drop for Media {
    fn drop(&mut self) {
        for file in ["kernel", "initrd", "job.sh"] {
            let _ = fs::remove_file(self.0.join(file));
        }
        let _ = fs::remove_dir(&self.0);
    }
}
impl Media {
    pub fn load(store: &Store, i: &Instance, args: &mut Vec<String>) -> Result<Self> {
        let iso = store
            .root
            .join("images")
            .join(valid_iso(i.iso.as_deref().context("live ISO required")?)?);
        let tmp = store.root.join(format!("boot-{}", uid()));
        fs::create_dir(&tmp)?;
        let media = Self(tmp);
        let tar =
            PathBuf::from(std::env::var_os("SystemRoot").context("Windows directory missing")?)
                .join(r"System32\tar.exe");
        let members = if i.kind == "linux" {
            ["boot/vmlinuz-virt", "boot/initramfs-virt"]
        } else {
            ["kernel", "initrd.img"]
        };
        for (member, dest) in members.into_iter().zip(["kernel", "initrd"]) {
            let out = media.0.join(dest);
            // Direct one fixed ISO member into a newly created file. Never unpack archive paths.
            let mut child = Command::new(&tar)
                .arg("-xOf")
                .arg(&iso)
                .arg(member)
                .creation_flags(CREATE_NO_WINDOW)
                .stdin(Stdio::null())
                .stdout(File::create_new(&out)?)
                .stderr(Stdio::null())
                .spawn()
                .context("Windows tar.exe required")?;
            let t = Instant::now();
            let limit = 64 * 1024 * 1024;
            let status = loop {
                if let Some(ret) = child.try_wait()? {
                    break ret;
                }
                if t.elapsed() > Duration::from_secs(15) || fs::metadata(&out)?.len() > limit {
                    let _ = child.kill();
                    let _ = child.wait();
                    bail!("ISO member exceeds extraction limit")
                }
                thread::sleep(Duration::from_millis(20));
            };
            ensure!(
                status.success() && (1..=limit).contains(&fs::metadata(&out)?.len()),
                "invalid or missing ISO member {member}"
            );
            args.extend([format!("-{dest}"), out.to_string_lossy().into_owned()]);
        }
        Ok(media)
    }
}
pub const ROOT_ARGS: &str =
    "root=/dev/vda rootfstype=ext4 rw modules=virtio_pci,virtio_blk,ext4 console=tty0";
pub fn batch(
    store: &Store,
    state: &mut State,
    name: &str,
    command: &str,
    lock: Option<File>,
    input_name: Option<&str>,
) -> Result<Value> {
    ensure!(
        !command.is_empty() && command.len() <= 8192 && !command.contains('\0'),
        "invalid command"
    );
    batch_inner(store, state, name, command, lock, input_name)
}
fn batch_inner(
    store: &Store,
    state: &mut State,
    name: &str,
    command: &str,
    lock: Option<File>,
    input_name: Option<&str>,
) -> Result<Value> {
    let i = &state.instances[name];
    ensure!(
        i.kind == "linux" && i.iso.is_some(),
        "guest_run requires Alpine virt ISO"
    );
    let installed = i.alpine;
    let mut spec = engine::plan(store, state, name, i, false)?;
    ensure!(
        spec.missing.is_empty(),
        "missing: {}",
        spec.missing.join(", ")
    );
    let a = &mut spec.args;
    let pos = a.iter().position(|x| x == "-qmp").context("missing QMP")?;
    a.drain(pos..pos + 2);
    let nic = a.iter().position(|x| x == "-nic").context("missing NIC")?;
    a[nic + 1] = "none".into();
    let media = Media::load(store, i, a)?;
    let id = uid();
    let script = media.0.join("job.sh");
    let command = format!("{}{}", mounts(state, i)?, command);
    let cmd = command.replace('\'', r"'\''");
    let mut digest = String::new();
    // Keep the deny-write file handle alive through QEMU startup.
    let _source = if let Some(file) = input_name {
        let (f, size, sha) = transfer::staged(store, file)?;
        ensure!(size <= 16 * 1024 * 1024, "Alpine input limit is 16 MiB");
        digest = sha;
        a.extend([
            "-fw_cfg".into(),
            format!(
                "name=opt/violet-input,file={}",
                engine::drive(&store.root.join("inbox").join(file))
            ),
        ]);
        Some(f)
    } else {
        None
    };
    let script_text = include_str!("alpine-job.sh")
        .replace("\r\n", "\n")
        .replace("@ID@", &id)
        .replace("@SHA@", &digest)
        .replace("@COMMAND@", &cmd);
    fs::write(&script, script_text)?;
    let boot_args = if installed {
        "root=/dev/vda rootfstype=ext4 rw modules=virtio_pci,virtio_blk,ext4 console=ttyS0,115200n8 panic=1 violet.job=1"
    } else {
        "modules=loop,squashfs,sd-mod,usb-storage console=ttyS0,115200n8 panic=1"
    };
    a.extend(
        [
            "-display",
            "none",
            "-serial",
            "stdio",
            "-no-reboot",
            "-append",
            boot_args,
            "-fw_cfg",
        ]
        .map(String::from),
    );
    a.push(format!("name=opt/violet,file={}", engine::drive(&script)));
    let log = File::create(store.root.join("logs").join(format!("batch-{name}.log")))?;
    let mut child = Command::new(spec.program.context("missing QEMU")?)
        .args(a)
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(log)
        .spawn()?;
    let response = (|| {
        if let Some(lock) = lock {
            state.instances.get_mut(name).unwrap().run =
                Some(engine::identify(&child, None, None)?);
            store.save(state)?;
            drop(lock);
        }
        console(store, &mut child, &id, installed)
    })();
    if response.is_err() {
        let _ = child.kill();
        let _ = child.wait();
    }
    response
}
fn console(store: &Store, child: &mut Child, id: &str, installed: bool) -> Result<Value> {
    let mut input = child.stdin.take().unwrap();
    let mut output = child.stdout.take().unwrap();
    let (tx, rx) = mpsc::sync_channel(32);
    thread::spawn(move || {
        let mut buf = [0; 4096];
        while let Ok(n) = output.read(&mut buf) {
            if n == 0 || tx.send(buf[..n].to_vec()).is_err() {
                break;
            }
        }
    });
    let mut data = Vec::new();
    let mut prompts = [
        ("login:", "root\n"),
        (
            ":~#",
            "modprobe qemu_fw_cfg; sh /sys/firmware/qemu_fw_cfg/by_name/opt/violet/raw\n",
        ),
    ]
    .into_iter()
    .peekable();
    let start = Instant::now();
    loop {
        ensure!(
            start.elapsed() < Duration::from_secs(90),
            "guest timeout after 90 seconds"
        );
        match rx.recv_timeout(Duration::from_millis(100)) {
            Ok(b) => data.extend_from_slice(&b),
            Err(mpsc::RecvTimeoutError::Timeout) => continue,
            Err(_) => break,
        }
        ensure!(data.len() <= 1024 * 1024, "serial output exceeds 1 MiB");
        if !installed
            && let Some(&(pattern, reply)) = prompts.peek()
            && data.windows(pattern.len()).any(|x| x == pattern.as_bytes())
        {
            prompts.next();
            thread::sleep(Duration::from_millis(250));
            // QEMU's Windows UART can drop input pasted faster than the guest consumes it.
            for byte in reply.bytes() {
                input.write_all(&[byte])?;
                input.flush()?;
                thread::sleep(Duration::from_millis(15));
            }
            data.clear();
        }
    }
    loop {
        if let Some(status) = child.try_wait()? {
            ensure!(status.success(), "QEMU exited with {status}");
            break;
        }
        ensure!(
            start.elapsed() < Duration::from_secs(90),
            "guest shutdown timed out"
        );
        thread::sleep(Duration::from_millis(50));
    }
    let text = String::from_utf8_lossy(&data).replace("\r\n", "\n");
    let (_, rest) = text
        .split_once(&format!("BEGIN{id}\n"))
        .context("guest did not start command")?;
    let (output, end) = rest
        .split_once(&format!("\nEND{id}:"))
        .context("guest did not complete command")?;
    let code = end
        .lines()
        .next()
        .context("missing exit code")?
        .parse::<u8>()?;
    let (text, artifact) = match output.split_once(&format!("\nARTIFACT{id}:")) {
        Some((text, encoded)) => (text, Some(transfer::artifact(store, encoded)?)),
        None => (output, None),
    };
    Ok(
        json!({"code":code,"output":text,"artifact":artifact,"elapsed_ms":start.elapsed().as_millis(),"shutdown":true,"network":false}),
    )
}

pub fn disk_job(store: &Store, id: &str, gib: u64, iso: &str, cmd: &str) -> Result<Value> {
    // Attach exactly the nominated disk to the offline maintenance guest.
    let name = format!("init-{}", &id[..16]);
    let sys = format!("{name}-os");
    let mut scratch = State::default();
    scratch.volumes.insert(
        sys.clone(),
        Volume {
            id: id.into(),
            kind: "system".into(),
            size_gib: gib,
            ext4: false,
        },
    );
    scratch.instances.insert(
        name.clone(),
        Instance {
            kind: "linux".into(),
            cpu: 2,
            memory_mib: 1024,
            iso: Some(valid_iso(iso)?),
            boot: None,
            previous_iso: None,
            virtio_video: None,
            linux_compatibility: false,
            fedora_whpx: false,
            desktop_clipboard: None,
            desktop_files: false,
            desktop_setup: String::new(),
            fedora_auto: None,
            avd: None,
            nat: false,
            gpu: false,
            forwards: String::new(),
            audio: false,
            audio_buffered: false,
            alpine: false,
            disks: BTreeMap::from([(sys, "rw".into())]),
            run: None,
        },
    );
    batch_inner(store, &mut scratch, &name, cmd, None, None)
}
pub fn prepare_volume(store: &Store, id: &str, gib: u64, iso: &str) -> Result<()> {
    disk::stamp(&store.path(id), id)?;
    let cmd = include_str!("alpine-volume.sh")
        .replace("\r\n", "\n")
        .replace("@DISK@", id);
    let result = disk_job(store, id, gib, iso, &cmd)?;
    ensure!(
        result["code"] == 0 && string(&result, "output")?.contains("Violet-volume-ready"),
        "ext4 initialization failed: {}",
        result["output"]
    );
    Ok(())
}
pub fn mounts(s: &State, i: &Instance) -> Result<String> {
    let mut calls = String::new();
    if !i.alpine {
        return Ok(calls);
    }
    for (n, mode) in &i.disks {
        let v = s.volumes.get(n).context("unknown attached volume")?;
        if !v.ext4 {
            continue;
        }
        ensure!(
            matches!(v.kind.as_str(), "data" | "shared")
                && matches!(mode.as_str(), "ro" | "rw")
                && ident(&json!({"name":n}), "name")? == *n,
            "invalid managed volume"
        );
        calls.push_str(&format!("violet_mount {n} {} {mode} >>/var/log/violet-volumes.log 2>&1 || {{ echo 'Cannot mount {n}' >&2; exit 74; }}\n",&v.id[..18]));
    }
    if calls.is_empty() {
        return Ok(calls);
    }
    Ok(format!(
        "{}\n{calls}",
        include_str!("alpine-mount.sh").replace("\r\n", "\n")
    ))
}
