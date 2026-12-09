use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use sha2::{Digest, Sha256};
use std::{
    io::{BufRead, BufReader, Read},
    net::TcpStream,
    time::{Duration, Instant},
};
use transfer::{MAX_FILE, staged, valid_leaf};

pub fn agent_path(id: &str) -> Result<PathBuf> {
    Ok(qmp::path(id)?.with_extension("agt"))
}
struct Channel {
    socket: BufReader<TcpStream>,
    ticket: String,
}
impl Channel {
    fn open(i: &Instance) -> Result<Self> {
        ensure!(
            !i.run.as_ref().is_some_and(|r| r.paused),
            "resume the instance before guest operations"
        );
        ensure!(
            android::private(i) || i.alpine || linux_desktop::files_enabled(i),
            "guest integration is unavailable"
        );
        let id = engine::verified_monitor_id(i)?;
        // A previous guest session can still be closing. Retry only the nonce
        // handshake, never a command which might have already had side effects.
        match Self::handshake(id) {
            Ok(c) => Ok(c),
            Err(_) => {
                std::thread::sleep(Duration::from_millis(160));
                Self::handshake(id)
            }
        }
    }
    fn handshake(id: &str) -> Result<Self> {
        let s = qmp::Monitor::connect_local(agent_path(id)?)
            .context("guest channel busy or unavailable")?;
        s.set_read_timeout(Some(Duration::from_secs(4)))?;
        s.set_write_timeout(Some(Duration::from_secs(8)))?;
        let ticket = uid();
        let mut c = Self {
            socket: BufReader::new(s),
            ticket,
        };
        writeln!(c.socket.get_mut(), "{} hello", c.ticket)?;
        c.wait("ready", 6).context("guest booting or busy")?;
        Ok(c)
    }
    fn line(&mut self, limit: usize) -> Result<Vec<u8>> {
        let mut line = Vec::new();
        (&mut self.socket)
            .take(limit as u64 + 1)
            .read_until(b'\n', &mut line)?;
        ensure!(
            line.last() == Some(&b'\n') && line.len() <= limit,
            "guest channel closed or output limit reached"
        );
        Ok(line)
    }
    fn wait(&mut self, kind: &str, secs: u64) -> Result<()> {
        let until = Instant::now() + Duration::from_secs(secs);
        let goal = format!("{kind}-{}\n", self.ticket);
        for _ in 0..128 {
            ensure!(Instant::now() < until, "guest not ready");
            if self.line(65536)? == goal.as_bytes() {
                return Ok(());
            }
        }
        bail!("guest protocol mismatch")
    }
    fn result(&mut self, secs: u64) -> Result<Value> {
        let mut out = Vec::new();
        let end = format!("end-{}:", self.ticket);
        let until = Instant::now() + Duration::from_secs(secs);
        loop {
            self.socket.get_ref().set_read_timeout(Some(
                until
                    .checked_duration_since(Instant::now())
                    .context("guest timeout")?,
            ))?;
            let line = self.line(1048576 - out.len())?;
            if let Some(code) = line.strip_prefix(end.as_bytes()) {
                let status = std::str::from_utf8(code)?.trim().parse::<u8>()?;
                out.pop();
                return Ok(
                    json!({"code":status,"stdout":String::from_utf8_lossy(&out),"stderr":"","truncated":false}),
                );
            }
            out.extend_from_slice(&line);
        }
    }
}
pub fn exec(i: &Instance, cmd: &str) -> Result<Value> {
    ensure!(
        !cmd.is_empty() && cmd.len() <= 8192 && !cmd.contains('\0'),
        "invalid command"
    );
    let mut c = Channel::open(i)?;
    writeln!(
        c.socket.get_mut(),
        "{} run {}",
        c.ticket,
        STANDARD.encode(cmd)
    )?;
    c.wait("begin", 6)?;
    c.result(68)
}
pub fn index(i: &Instance) -> Result<Value> {
    let mut c = Channel::open(i)?;
    writeln!(c.socket.get_mut(), "{} index", c.ticket)?;
    c.wait("begin", 6)?;
    let result = c.result(15)?;
    ensure!(result["code"] == 0, "guest shared folder is unavailable");
    Ok(result)
}
pub fn shared_relative(path: &str) -> Result<()> {
    ensure!(
        path.len() <= 768 && path.split('/').count() <= 16,
        "shared path too deep or too long"
    );
    for part in path.split('/') {
        valid_leaf(part)?;
        ensure!(
            !part.starts_with('.') && part.trim() == part,
            "hidden or ambiguous shared path"
        );
    }
    Ok(())
}

pub fn send(store: &Store, i: &Instance, name: &str, filename: &str, mode: &str) -> Result<Value> {
    ensure!(
        matches!(mode, "file" | "apk" | "part" | "share"),
        "invalid transfer mode"
    );
    let apk = matches!(mode, "apk" | "part");
    if apk {
        ensure!(name.to_ascii_lowercase().ends_with(".apk"), "expected .apk");
    }
    if mode == "share" {
        shared_relative(filename)?;
    } else {
        valid_leaf(filename)?;
    }
    let (mut f, len, hash) = staged(store, name)?;
    if apk {
        let mut magic = [0; 4];
        f.read_exact(&mut magic)?;
        ensure!(magic == *b"PK\x03\x04", "invalid APK archive");
        std::io::Seek::rewind(&mut f)?;
    }
    let mut c = Channel::open(i)?;
    writeln!(
        c.socket.get_mut(),
        "{} {} {len} {hash} {}",
        c.ticket,
        mode,
        STANDARD.encode(filename)
    )?;
    c.wait("begin", 6)?;
    c.wait("send", 6)?;
    let sent = std::io::copy(&mut f, c.socket.get_mut())?;
    ensure!(sent == len, "incomplete transfer");
    let mut r = c.result(135)?;
    ensure!(
        r["code"] == 0
            && (mode != "apk"
                || r["stdout"]
                    .as_str()
                    .unwrap_or_default()
                    .lines()
                    .any(|l| l.trim() == "Success")),
        "guest rejected file: {}",
        r["stdout"]
    );
    r["sha256"] = json!(hash);
    r["bytes"] = json!(len);
    if mode == "part" {
        r["ticket"] = json!(c.ticket);
    }
    if !apk {
        if linux_desktop::files_enabled(i) {
            r["guest_path"] = json!(format!("/Violet/Shared/{filename}"));
            return Ok(r);
        }
        let root = if i.alpine {
            "/root/Violet"
        } else {
            "/sdcard/Download/Violet"
        };
        let dir = if mode == "share" { "Shared" } else { &c.ticket };
        r["guest_path"] = json!(format!("{root}/{dir}/{filename}"));
    }
    Ok(r)
}
// Only the host chooses the destination. Never materialize a guest-controlled
// executable name or allow a remote path to escape into the host filesystem.
pub fn pull(store: &Store, i: &Instance, guest: &str) -> Result<Value> {
    let rel = guest
        .strip_prefix(if i.alpine {
            "/root/Violet/"
        } else {
            "/sdcard/Download/"
        })
        .context("expected /sdcard/Download/ or /root/Violet/ path for this guest")?;
    ensure!(rel.len() <= 1024, "path too long");
    for part in rel.split('/') {
        valid_leaf(part)?;
    }
    receive(store, i, Some(guest))
}
pub fn capture(store: &Store, i: &Instance) -> Result<Value> {
    receive(store, i, None)
}
pub fn receive(store: &Store, i: &Instance, guest: Option<&str>) -> Result<Value> {
    let root = store
        .root
        .join(if guest.is_some() { "outbox" } else { "screens" });
    ensure!(
        root.canonicalize()?.parent() == Some(store.root.canonicalize()?.as_path())
            && !root.symlink_metadata()?.is_symlink(),
        "invalid outbox"
    );
    let mut c = Channel::open(i)?;
    writeln!(
        c.socket.get_mut(),
        "{} {} {}",
        c.ticket,
        if guest.is_some() { "pull" } else { "capture" },
        STANDARD.encode(guest.unwrap_or_default())
    )?;
    c.wait("begin", 6)?;
    c.socket
        .get_ref()
        .set_read_timeout(Some(Duration::from_secs(30)))?;
    let header = String::from_utf8(c.line(256)?)?;
    let (size, digest) = header
        .trim()
        .strip_prefix(&format!("data-{}:", c.ticket))
        .and_then(|h| h.split_once(':'))
        .context("guest file unavailable")?;
    let len = size.parse::<u64>()?;
    ensure!(
        len <= MAX_FILE && digest.len() == 64 && digest.bytes().all(|x| x.is_ascii_hexdigit()),
        "invalid transfer header"
    );
    if guest.is_none() {
        ensure!(
            (8..=80 * 1024 * 1024).contains(&len),
            "invalid screenshot size"
        );
    }
    let dst = root.join(format!(
        "{}.{}",
        uid(),
        if guest.is_some() { "bin" } else { "png" }
    ));
    let mut out = File::create_new(&dst)?;
    let result = (|| -> Result<Value> {
        let mut buf = [0u8; 65536];
        let mut sha = Sha256::new();
        let mut remain = len;
        let until = Instant::now() + Duration::from_secs(135);
        while remain > 0 {
            ensure!(Instant::now() < until, "transfer timed out");
            let n = remain.min(buf.len() as u64) as usize;
            c.socket.read_exact(&mut buf[..n])?;
            if remain == len && guest.is_none() {
                ensure!(buf.starts_with(b"\x89PNG\r\n\x1a\n"), "invalid PNG header");
            }
            out.write_all(&buf[..n])?;
            sha.update(&buf[..n]);
            remain -= n as u64;
        }
        let hash: String = sha.finalize().iter().map(|b| format!("{b:02x}")).collect();
        ensure!(
            c.result(6)?["code"] == 0 && hash == digest,
            "guest transfer failed checksum"
        );
        out.sync_all()?;
        Ok(json!({"path":dst,"bytes":len,"sha256":hash}))
    })();
    drop(out);
    if result.is_err() {
        let _ = fs::remove_file(dst);
    }
    result
}

pub fn script(template: &str) -> String {
    template
        .replace("@AGENT@", include_str!("guest-agent.sh").trim_end())
        .replace("\r\n", "\n")
}
pub fn alpine_script(network: &str, mounts: &str) -> String {
    // Normalize line endings after inserting every shell fragment, even in a Windows ZIP.
    script(
        &include_str!("alpine-agent.sh")
            .replace("@NETWORK@", network.trim_end())
            .replace("@MOUNTS@", mounts),
    )
}

#[test]
fn alpine_boot_normalizes_windows_shell_fragments() {
    let boot = alpine_script(
        "modprobe virtio_net\r\nip link set eth0 up\r\n",
        "mount -a\r\n",
    );
    assert!(boot.contains("modprobe virtio_net\nip link set eth0 up\n"));
    assert!(boot.contains("mount -a\n"));
    assert!(!boot.contains('\r'));
    for marker in ["@NETWORK@", "@MOUNTS@", "@AGENT@"] {
        assert!(!boot.contains(marker));
    }
}

pub fn wait(i: &Instance, a: &Value) -> Result<Value> {
    let secs = number(a, "timeout", 90)?;
    ensure!((1..=180).contains(&secs), "timeout: 1..180");
    wait_with(i, secs, || Ok(()))
}

pub(crate) fn wait_with(i: &Instance, secs: u64, check: impl Fn() -> Result<()>) -> Result<Value> {
    ensure!(
        i.alpine || android::private(i),
        "requires managed Alpine or persistent Android"
    );
    ensure!(!i.run.as_ref().is_some_and(|r| r.paused), "instance paused");
    let start = Instant::now();
    loop {
        check()?;
        match Channel::open(i) {
            Ok(_) => {
                return Ok(
                    json!({"ready":true,"kind":i.kind,"elapsed_ms":start.elapsed().as_millis()}),
                );
            }
            Err(e) if start.elapsed() >= Duration::from_secs(secs) => {
                return Err(e.context("guest readiness timeout"));
            }
            Err(_) => {
                engine::verified_monitor_id(i)?;
                std::thread::sleep(Duration::from_millis(400));
            }
        }
    }
}

#[test]
fn validate_shared_paths() {
    for bad in [
        "", "..", "../a", "/a", "a//b", "a/./b", "a/../b", "C:/file", "x\\b", ".hidden", "x/ bad",
        "x/a.", "x/a\nb",
    ] {
        assert!(shared_relative(bad).is_err(), "{bad}");
    }
    assert!(shared_relative(&"x/".repeat(17)).is_err());
    assert!(shared_relative("旅行照片/风景 1.jpg").is_ok());
}
