use super::*;
use std::io::Read;

#[derive(Clone, Serialize, Deserialize)]
pub(crate) struct Checkpoint {
    pub source: String,
    pub kind: String,
    #[serde(default)]
    pub alpine: bool,
    pub cpu: u64,
    pub memory_mib: u64,
    pub iso: Option<String>,
    #[serde(default)]
    pub previous_iso: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub boot: Option<boot::Boot>,
    #[serde(default)]
    pub virtio_video: Option<bool>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub linux_compatibility: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub fedora_whpx: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub desktop_files: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub desktop_clipboard: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub fedora_auto: Option<bool>,
    pub size_gib: u64,
    pub created_at: u64,
    pub id: String,
}
impl Store {
    pub(crate) fn copy_disk(
        &self,
        from: &str,
        gib: u64,
        android: bool,
    ) -> Result<(String, PathBuf)> {
        let id = uid();
        let dst = self.path(&id);
        let src = self.path(from);
        let fresh = if android {
            let mut prefix = [0u8; 39];
            File::open(&src)?.read_exact(&mut prefix)?;
            prefix.as_slice() == format!("VIOLET:{from}").as_bytes()
        } else {
            false
        };
        disk::copy_sparse(&src, &dst, gib)?;
        if fresh && let Err(err) = disk::stamp(&dst, &id) {
            let _ = fs::remove_file(&dst);
            return Err(err);
        }
        Ok((id, dst))
    }
    pub(crate) fn checkpoint(
        &self,
        s: &mut State,
        op: &str,
        a: &Value,
    ) -> Result<(Value, PathBuf)> {
        let dst = ident(a, "target")?;
        let checkpoint = op == "checkpoint_create";
        let sys = format!("{dst}-os");
        if checkpoint {
            ensure!(!s.checkpoints.contains_key(&dst), "checkpoint exists");
        } else {
            ensure!(
                !s.instances.contains_key(&dst) && !s.volumes.contains_key(&sys),
                "target already exists"
            );
        }
        let mut info = if op == "checkpoint_restore" {
            s.checkpoints
                .get(&ident(a, "checkpoint")?)
                .context("unknown checkpoint")?
                .clone()
        } else {
            let name = ident(a, "name")?;
            let i = s.instances.get(&name).context("unknown instance")?;
            idle(i)?;
            ensure!(
                i.kind == "linux" || android::private(i),
                "requires a private system or Android data disk"
            );
            let v = s
                .volumes
                .get(&format!("{name}-os"))
                .context("no private disk")?;
            Checkpoint {
                source: name,
                kind: i.kind.clone(),
                alpine: i.alpine,
                cpu: i.cpu,
                memory_mib: i.memory_mib,
                iso: i.iso.clone(),
                previous_iso: i.previous_iso.clone(),
                boot: i.boot.as_ref().map(boot::Boot::copy_settings),
                virtio_video: i.virtio_video,
                linux_compatibility: i.linux_compatibility,
                fedora_whpx: i.fedora_whpx,
                desktop_files: i.desktop_files,
                desktop_clipboard: i.desktop_clipboard,
                fedora_auto: i.fedora_auto,
                size_gib: v.size_gib,
                id: v.id.clone(),
                created_at: std::time::SystemTime::now()
                    .duration_since(std::time::UNIX_EPOCH)?
                    .as_secs(),
            }
        };
        let android = info.kind == "android";
        let (id, path) = self.copy_disk(&info.id, info.size_gib, android)?;
        let new_id = id.clone();
        if checkpoint {
            info.id = id;
            s.checkpoints.insert(dst.clone(), info);
        } else {
            s.volumes.insert(
                sys.clone(),
                Volume {
                    kind: if android { "android" } else { "system" }.into(),
                    size_gib: info.size_gib,
                    ext4: false,
                    id,
                },
            );
            s.instances.insert(
                dst.clone(),
                Instance {
                    kind: info.kind,
                    cpu: info.cpu,
                    memory_mib: info.memory_mib,
                    iso: info.iso,
                    previous_iso: info.previous_iso,
                    boot: info.boot,
                    virtio_video: info.virtio_video,
                    linux_compatibility: info.linux_compatibility,
                    fedora_whpx: info.fedora_whpx,
                    desktop_clipboard: info.desktop_clipboard,
                    desktop_files: info.desktop_files,
                    desktop_setup: String::new(),
                    fedora_auto: info.fedora_auto,
                    avd: None,
                    nat: false,
                    gpu: false,
                    forwards: String::new(),
                    audio: false,
                    audio_buffered: false,
                    alpine: info.alpine,
                    disks: BTreeMap::from([(sys, "rw".into())]),
                    run: None,
                },
            );
        }
        Ok((
            json!({"target":dst,"disk_id":new_id,"allocated_bytes":disk::allocated(&path),"private_disk_only":true}),
            path,
        ))
    }
}
