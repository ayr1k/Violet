//! Versioned portable sparse disk archives. One private disk per file, no host paths.
//! SHA-256 detects damage, not provenance. Only restore files from trusted sources.
use super::*;
use sha2::{Digest, Sha256};
use std::{
    io::{Read, Seek, SeekFrom},
    os::windows::fs::OpenOptionsExt,
};

const MAGIC: &[u8; 8] = b"VIOLET01";
const CHUNK: usize = 1024 * 1024;
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Header {
    source: String,
    kind: String,
    size_gib: u64,
    cpu: u64,
    memory_mib: u64,
    alpine: bool,
    iso: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    previous_iso: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    boot: Option<boot::Boot>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    virtio_video: Option<bool>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    linux_compatibility: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    fedora_whpx: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    desktop_files: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    desktop_clipboard: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    fedora_auto: Option<bool>,
    #[serde(default)]
    ext4: bool,
    marker: Option<String>,
}
impl Header {
    fn instance(&self) -> bool {
        matches!(self.kind.as_str(), "android" | "linux")
    }
    fn validate(&self) -> Result<()> {
        ident(&json!({"name":self.source}), "name")?;
        ensure!(
            (1..=disk::LIMIT).contains(&self.size_gib),
            "invalid virtual size"
        );
        if self.instance() {
            ensure!(!self.ext4, "instance cannot be a managed volume");
            ensure!(
                (1..=64).contains(&self.cpu) && (512..=262144).contains(&self.memory_mib),
                "invalid guest resources"
            );
            for iso in self.iso.iter().chain(self.previous_iso.iter()) {
                valid_iso(iso)?;
            }
            ensure!(
                !self.alpine || (self.kind == "linux" && self.iso.is_some()),
                "invalid Alpine image"
            );
            if self.kind == "android" {
                ensure!(
                    self.iso.is_some() && (2..=512).contains(&self.size_gib),
                    "invalid Android profile"
                );
            }
        } else {
            ensure!(
                matches!(self.kind.as_str(), "shared" | "data")
                    && self.cpu == 0
                    && self.memory_mib == 0
                    && self.iso.is_none()
                    && self.previous_iso.is_none()
                    && self.virtio_video.is_none()
                    && !self.linux_compatibility
                    && !self.fedora_whpx
                    && !self.desktop_files
                    && self.desktop_clipboard.is_none()
                    && self.fedora_auto.is_none()
                    && !self.alpine,
                "invalid data volume"
            );
        }
        if let Some(id) = &self.marker {
            ensure!(
                self.kind == "android"
                    && id.len() == 32
                    && id.bytes().all(|c| c.is_ascii_hexdigit()),
                "invalid provision marker"
            );
        }
        Ok(())
    }
}
fn folder(store: &Store) -> Result<PathBuf> {
    let p = store.root.join("backups");
    ensure!(
        p.canonicalize()? == store.root.canonicalize()?.join("backups"),
        "invalid backup directory"
    );
    Ok(p)
}
fn hex(sha: &[u8]) -> String {
    sha.iter().map(|b| format!("{b:02x}")).collect()
}
pub fn create(store: &Store, state: &State, a: &Value) -> Result<Value> {
    ensure!(
        a.get("name").is_some() ^ a.get("volume").is_some(),
        "specify one instance or volume"
    );
    let (volume, mut h) = if a.get("name").is_some() {
        let n = ident(a, "name")?;
        let i = state.instances.get(&n).context("unknown instance")?;
        idle(i)?;
        ensure!(
            i.kind == "linux" || android::private(i),
            "a private system disk is required"
        );
        (
            format!("{n}-os"),
            Header {
                source: n,
                kind: i.kind.clone(),
                cpu: i.cpu,
                memory_mib: i.memory_mib,
                alpine: i.alpine,
                ext4: false,
                iso: i.iso.clone(),
                previous_iso: i.previous_iso.clone(),
                boot: i.boot.as_ref().map(boot::Boot::copy_settings),
                virtio_video: i.virtio_video,
                linux_compatibility: i.linux_compatibility,
                fedora_whpx: i.fedora_whpx,
                desktop_files: i.desktop_files,
                desktop_clipboard: i.desktop_clipboard,
                fedora_auto: i.fedora_auto,
                size_gib: 0,
                marker: None,
            },
        )
    } else {
        let n = ident(a, "volume")?;
        let v = state.volumes.get(&n).context("unknown volume")?;
        ensure!(
            matches!(v.kind.as_str(), "data" | "shared"),
            "use name for an instance disk"
        );
        (
            n.clone(),
            Header {
                source: n,
                kind: v.kind.clone(),
                cpu: 0,
                memory_mib: 0,
                alpine: false,
                ext4: v.ext4,
                iso: None,
                previous_iso: None,
                boot: None,
                virtio_video: None,
                linux_compatibility: false,
                fedora_whpx: false,
                desktop_files: false,
                desktop_clipboard: None,
                fedora_auto: None,
                size_gib: 0,
                marker: None,
            },
        )
    };
    ensure!(
        !state
            .instances
            .values()
            .any(|i| i.run.is_some() && i.disks.contains_key(&volume)),
        "stop all attached instances first"
    );
    let disk = state.volumes.get(&volume).context("missing disk")?;
    h.size_gib = disk.size_gib;
    let mut src = OpenOptions::new()
        .read(true)
        .share_mode(1)
        .open(store.path(&disk.id))?;
    if h.kind == "android" {
        let mut prefix = [0; 39];
        src.read_exact(&mut prefix)?;
        if prefix.as_slice() == format!("VIOLET:{}", disk.id).as_bytes() {
            h.marker = Some(disk.id.clone());
        }
    }
    h.validate()?;
    let len = src.metadata()?.len();
    ensure!(len == h.size_gib * disk::GIB, "disk changed");
    let dst = folder(store)?.join(format!("{}-{}.violet", h.source, uid()));
    let tmp = dst.with_extension("part");
    let mut out = File::create_new(&tmp)?;
    let result = (|| -> Result<Value> {
        let mut hash = Sha256::new();
        let mut put = |b: &[u8]| -> Result<()> {
            out.write_all(b)?;
            hash.update(b);
            Ok(())
        };
        let header = serde_json::to_vec(&h)?;
        put(MAGIC)?;
        put(&(header.len() as u32).to_le_bytes())?;
        put(&header)?;
        let mut buf = vec![0; CHUNK];
        disk::extents(&mut src, len, |f, offset, size| {
            f.seek(SeekFrom::Start(offset))?;
            let mut cursor = offset;
            while cursor < offset + size {
                let n = (offset + size - cursor).min(CHUNK as u64) as usize;
                let block = &mut buf[..n];
                f.read_exact(block)?;
                if block.iter().any(|b| *b != 0) {
                    put(&cursor.to_le_bytes())?;
                    put(&(n as u32).to_le_bytes())?;
                    put(block)?;
                }
                cursor += n as u64;
            }
            Ok(())
        })?;
        put(&[0; 12])?;
        let sum = hash.finalize();
        out.write_all(&sum)?;
        out.sync_all()?;
        let bytes = out.metadata()?.len();
        drop(out);
        // Same-directory publication without replacing an existing file.
        fs::hard_link(&tmp, &dst)?;
        Ok(
            json!({"path":dst,"file":dst.file_name().and_then(|s|s.to_str()),"bytes":bytes,"sha256":hex(&sum),"profile":h}),
        )
    })();
    let _ = fs::remove_file(tmp);
    result
}
fn open(store: &Store, a: &Value) -> Result<(File, Header, Sha256)> {
    let name = string(a, "file")?;
    transfer::valid_leaf(name)?;
    ensure!(
        name.to_ascii_lowercase().ends_with(".violet"),
        "expected .violet backup"
    );
    let dir = folder(store)?;
    let path = dir.join(name);
    ensure!(
        path.symlink_metadata()?.is_file()
            && path.canonicalize()?.parent() == Some(dir.canonicalize()?.as_path()),
        "expected regular file in backups/"
    );
    let mut f = OpenOptions::new().read(true).share_mode(1).open(&path)?;
    let mut head = [0; 12];
    f.read_exact(&mut head)?;
    ensure!(&head[..8] == MAGIC, "invalid backup signature or version");
    let n = u32::from_le_bytes(head[8..].try_into()?) as usize;
    ensure!((1..=4096).contains(&n), "header size out of range");
    let mut buf = vec![0; n];
    f.read_exact(&mut buf)?;
    let h: Header = serde_json::from_slice(&buf)?;
    h.validate()?;
    let mut hash = Sha256::new();
    hash.update(head);
    hash.update(buf);
    Ok((f, h, hash))
}
fn stream(
    mut input: File,
    h: &Header,
    mut hash: Sha256,
    mut dst: Option<&mut File>,
) -> Result<String> {
    let mut buf = vec![0; CHUNK];
    let mut cursor = 0;
    let mut prefix = [0; 39];
    loop {
        let mut item = [0; 12];
        input.read_exact(&mut item)?;
        hash.update(item);
        if item == [0; 12] {
            break;
        }
        let pos = u64::from_le_bytes(item[..8].try_into()?);
        let len = u32::from_le_bytes(item[8..].try_into()?) as usize;
        ensure!(
            (1..=CHUNK).contains(&len)
                && pos >= cursor
                && pos <= h.size_gib * disk::GIB - len as u64,
            "invalid or overlapping backup extent"
        );
        let data = &mut buf[..len];
        input.read_exact(data)?;
        hash.update(&*data);
        if pos < 39 {
            let count = len.min(39 - pos as usize);
            prefix[pos as usize..pos as usize + count].copy_from_slice(&data[..count]);
        }
        if let Some(f) = dst.as_mut() {
            f.seek(SeekFrom::Start(pos))?;
            f.write_all(data)?;
        }
        cursor = pos + len as u64;
    }
    let mut expected = [0; 32];
    input.read_exact(&mut expected)?;
    ensure!(input.read(&mut buf[..1])? == 0, "trailing data");
    ensure!(
        hash.finalize()[..] == expected,
        "SHA-256 verification failed"
    );
    if let Some(id) = &h.marker {
        ensure!(
            prefix.as_slice() == format!("VIOLET:{id}").as_bytes(),
            "missing disk marker"
        );
    }
    Ok(hex(&expected))
}
pub fn verify(store: &Store, a: &Value) -> Result<Value> {
    let (input, h, hash) = open(store, a)?;
    let sum = stream(input, &h, hash, None)?;
    Ok(json!({"profile":h,"sha256":sum,"verified":true}))
}
pub fn restore(store: &Store, state: &mut State, a: &Value) -> Result<(Value, PathBuf)> {
    let target = ident(a, "target")?;
    let (input, h, hash) = open(store, a)?;
    ensure!(
        h.instance() || !target.ends_with("-os"),
        "reserved data volume name"
    );
    let key = if h.instance() {
        format!("{target}-os")
    } else {
        target.clone()
    };
    ensure!(
        !state.volumes.contains_key(&key)
            && (!h.instance() || !state.instances.contains_key(&target)),
        "target already exists"
    );
    let id = uid();
    let path = store.path(&id);
    disk::create(&path, h.size_gib)?;
    let restore = (|| -> Result<String> {
        let mut dst = OpenOptions::new().write(true).open(&path)?;
        let sum = stream(input, &h, hash, Some(&mut dst))?;
        if h.marker.is_some() {
            dst.rewind()?;
            write!(dst, "VIOLET:{id}")?;
        }
        dst.sync_all()?;
        Ok(sum)
    })();
    let sum = match restore {
        Ok(s) => s,
        Err(e) => {
            let _ = fs::remove_file(&path);
            return Err(e);
        }
    };
    let missing = h
        .iso
        .as_ref()
        .filter(|n| !store.root.join("images").join(n).is_file());
    let result = json!({"target":target,"kind":h.kind,"sha256":sum,"missing_iso":missing});
    let kind = if h.kind == "linux" {
        "system".to_string()
    } else {
        h.kind.clone()
    };
    state.volumes.insert(
        key.clone(),
        Volume {
            kind,
            size_gib: h.size_gib,
            ext4: h.ext4,
            id,
        },
    );
    if h.instance() {
        state.instances.insert(
            target,
            Instance {
                kind: h.kind,
                cpu: h.cpu,
                memory_mib: h.memory_mib,
                iso: h.iso,
                previous_iso: h.previous_iso,
                boot: h.boot,
                virtio_video: h.virtio_video,
                linux_compatibility: h.linux_compatibility,
                fedora_whpx: h.fedora_whpx,
                desktop_clipboard: h.desktop_clipboard,
                desktop_files: h.desktop_files,
                desktop_setup: String::new(),
                fedora_auto: h.fedora_auto,
                avd: None,
                nat: false,
                gpu: false,
                forwards: String::new(),
                audio: false,
                audio_buffered: false,
                alpine: h.alpine,
                disks: BTreeMap::from([(key, "rw".into())]),
                run: None,
            },
        );
    }
    Ok((result, path))
}
