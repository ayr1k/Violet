use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};

const FAILURE_PREFIX: &str = "VIOLET-LINUX-UNSUPPORTED ";

pub fn needs(i: &Instance) -> bool {
    let fedora_media = i
        .previous_iso
        .as_deref()
        .or(i.iso.as_deref())
        .is_some_and(|name| name.to_ascii_lowercase().starts_with("fedora"));
    boot::generic(i)
        && i.boot
            .as_ref()
            .is_some_and(|b| b.installed_disk(i.iso.is_some()))
        && matches!(
            i.desktop_setup.as_str(),
            "" | "unsupported" | "unsupported:root" | "unsupported:mount"
        )
        && (i.desktop_files
            || i.desktop_clipboard == Some(true)
            || (i.fedora_auto != Some(false) && (fedora_media || i.fedora_whpx)))
}

pub fn files_enabled(i: &Instance) -> bool {
    boot::generic(i) && i.desktop_files && i.desktop_setup == "ready"
}

fn bundle(i: &Instance) -> String {
    include_str!("linux-setup.sh")
        .replace(
            "@AUTO@",
            if i.fedora_auto != Some(false) {
                "1"
            } else {
                "0"
            },
        )
        .replace(
            "@CLIP@",
            if i.desktop_clipboard == Some(true) {
                "1"
            } else {
                "0"
            },
        )
        .replace("@FILES@", if i.desktop_files { "1" } else { "0" })
        .replace(
            "@CLIPBOARD_SCRIPT@",
            include_str!("../examples/violet-clipboard.py").trim_end(),
        )
        .replace("@FILES_SCRIPT@", include_str!("linux-files.py").trim_end())
        .replace("\r\n", "\n")
}

pub fn prepare(
    store: &Store,
    s: &mut State,
    name: &str,
    media: Result<(String, File)>,
) -> Result<()> {
    let (iso, _verified) =
        media.context("Linux desktop integration needs the verified Alpine maintenance image")?;
    let disk = &s.volumes[&format!("{name}-os")];
    let i = s.instances.get_mut(name).context("unknown instance")?;
    let log = store
        .root
        .join("logs")
        .join(format!("linux-setup-{name}.log"));
    let r = match live::disk_job(store, &disk.id, disk.size_gib, &iso, &bundle(i)) {
        Ok(result) => result,
        Err(error) => {
            let _ = fs::write(&log, format!("{error:#}\n"));
            return Err(error)
                .with_context(|| format!("Linux 桌面集成启动失败。日志位于 {}", log.display()));
        }
    };
    let output = string(&r, "output")?;
    let _ = fs::write(&log, output);
    if let Some(reason) = output
        .lines()
        .find_map(|line| line.strip_prefix(FAILURE_PREFIX))
    {
        let (code, message) = setup_failure(reason);
        i.desktop_setup = format!("unsupported-v2:{code}");
        bail!("{message}\n\n日志位于 {}", log.display());
    }
    ensure!(
        r["code"] == 0,
        "Linux 桌面集成未完成。日志位于 {}",
        log.display()
    );
    let fedora = output.lines().any(|line| line == "VIOLET-LINUX-FEDORA");
    ensure!(
        fedora || output.lines().any(|line| line == "VIOLET-LINUX-READY"),
        "Linux desktop integration did not complete"
    );
    if fedora {
        i.linux_compatibility = false;
        i.fedora_whpx = true;
    }
    i.desktop_setup = "ready".into();
    Ok(())
}

fn setup_failure(reason: &str) -> (&'static str, &'static str) {
    match reason {
        "encrypted" => (
            "encrypted",
            "系统盘使用 LUKS 加密。离线维护无法访问已锁定的 Linux 系统。",
        ),
        "lvm" => (
            "lvm",
            "系统盘使用 LVM 卷。此版离线维护支持直接挂载的 Linux 分区。",
        ),
        "immutable" => (
            "immutable",
            "检测到 OSTree 系统布局。此版自动配置适用于可写的标准 Linux 系统。",
        ),
        "multiple" => (
            "multiple",
            "磁盘上找到多个 Linux 系统。已跳过自动配置，避免修改另一个系统。",
        ),
        "disk" => (
            "disk",
            "维护环境未检测到 Violet 系统盘。实例会继续正常启动。",
        ),
        "mount" => (
            "mount",
            "维护环境未能以只读模式挂载系统盘。日志记录了分区类型和挂载错误。",
        ),
        _ => (
            "root",
            "维护环境能读取磁盘，但未找到标准 Linux 系统根目录。",
        ),
    }
}

const GUEST: &str = "/Violet/Shared/";

pub fn files(store: &Store, i: &Instance, op: &str, a: &Value) -> Result<Value> {
    ensure!(
        files_enabled(i),
        "enable Linux file exchange, then restart and log in"
    );
    match op {
        "guest_push" => agent::send(store, i, string(a, "file")?, string(a, "filename")?, "file"),
        "guest_share_push" => agent::send(
            store,
            i,
            string(a, "file")?,
            string(a, "relative")?,
            "share",
        ),
        "guest_pull" => {
            let guest = string(a, "guest_path")?;
            agent::shared_relative(
                guest
                    .strip_prefix(GUEST)
                    .context("expected /Violet/Shared/ path")?,
            )?;
            agent::receive(store, i, Some(guest))
        }
        "guest_files" | "guest_share_list" => {
            let r = agent::index(i)?;
            let encoded = string(&r, "stdout")?.split_whitespace().collect::<String>();
            let bytes = STANDARD.decode(encoded)?;
            ensure!(bytes.len() <= 262144, "shared directory listing too large");
            let paths = std::str::from_utf8(&bytes)?
                .split_terminator('\0')
                .filter(|p| agent::shared_relative(p).is_ok())
                .take(if op == "guest_files" { 200 } else { 4096 })
                .map(|p| {
                    if op == "guest_files" {
                        format!("{GUEST}{p}")
                    } else {
                        p.to_owned()
                    }
                })
                .collect::<Vec<_>>();
            Ok(json!({"paths":paths}))
        }
        _ => bail!("unsupported Linux desktop operation"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn profile(iso: &str) -> Instance {
        let mut i: Instance = serde_json::from_value(json!({
            "kind":"linux", "cpu":2, "memory_mib":2048, "iso":iso, "avd":null, "disks":{}
        }))
        .unwrap();
        boot::initialize(&mut i);
        i
    }

    #[test]
    fn setup_only_runs_on_installed_system_disks() {
        let mut i = profile("Fedora-KDE-Desktop-Live-45.iso");
        assert!(!needs(&i));
        boot::set_iso(&mut i, "").unwrap();
        assert!(needs(&i));
        i.fedora_auto = Some(false);
        assert!(!needs(&i));
        i.desktop_clipboard = Some(true);
        assert!(needs(&i));
        i.desktop_setup = "ready".into();
        assert!(!needs(&i));
        assert!(!files_enabled(&i));
        i.desktop_files = true;
        assert!(files_enabled(&i));

        let mut live = profile("SystemRescue.iso");
        live.desktop_files = true;
        assert!(!needs(&live));
    }

    #[test]
    fn generated_setup_embeds_only_fixed_scripts_and_flags() {
        let mut i = profile("distributor.iso");
        i.desktop_clipboard = Some(true);
        let script = bundle(&i);
        assert!(!script.contains('\r'));
        assert!(!script.contains("@CLIP@"));
        assert!(!script.contains("@FILES_SCRIPT@"));
        assert!(script.contains("if [ '1' = 1 ]; then\n        tmp=$(mktemp \"$lib/clipboard."));
        assert!(script.contains("if [ '0' = 1 ]; then\n        tmp=$(mktemp \"$lib/files."));
        assert!(script.contains("def clipboard(command, data=None):"));
    }

    #[test]
    fn previous_generic_failure_is_retried_on_the_same_instance() {
        let mut i = profile("Fedora-KDE-Desktop-Live-45.iso");
        boot::set_iso(&mut i, "").unwrap();
        i.desktop_setup = "unsupported".into();
        assert!(needs(&i));
        i.desktop_setup = "unsupported:root".into();
        assert!(needs(&i));
        i.desktop_setup = "unsupported:mount".into();
        assert!(needs(&i));
        i.desktop_setup = "unsupported-v2:root".into();
        assert!(!needs(&i));
        i.desktop_setup = format!("unsupported:{}", setup_failure("encrypted").0);
        assert!(!needs(&i));
        assert_ne!(setup_failure("mount"), setup_failure("root"));
    }

    #[test]
    #[ignore = "requires WHPX, the pinned QEMU runtime and VIOLET_TEST_ALPINE_ISO"]
    fn offline_maintenance_prepares_a_partitioned_fedora_fixture() -> Result<()> {
        use std::io::{Seek, SeekFrom};

        let source = PathBuf::from(
            std::env::var_os("VIOLET_TEST_ALPINE_ISO").context("Alpine fixture ISO")?,
        );
        let root = std::env::temp_dir().join(format!("violet-maintenance-test-{}", uid()));
        let store = Store::open(root)?;
        let iso = download::alpine_name()?;
        fs::copy(source, store.root.join("images").join(&iso))?;
        let (iso, _guard) = download::desktop_alpine(&store)?;

        let id = uid();
        let path = store.path(&id);
        disk::create(&path, 1)?;
        let mut mbr = [0u8; 512];
        for (index, (start, count)) in [(2048u32, 131072u32), (133120, 1500000)]
            .into_iter()
            .enumerate()
        {
            let entry = &mut mbr[446 + index * 16..462 + index * 16];
            entry[4] = 0x83;
            entry[8..12].copy_from_slice(&start.to_le_bytes());
            entry[12..16].copy_from_slice(&count.to_le_bytes());
        }
        mbr[510..].copy_from_slice(&[0x55, 0xaa]);
        let mut raw = OpenOptions::new().write(true).open(&path)?;
        raw.write_all(&mbr)?;
        let btrfs = std::env::var_os("VIOLET_TEST_BTRFS_IMAGE");
        if let Some(image) = &btrfs {
            let mut image = File::open(image)?;
            ensure!(
                image.metadata()?.len() <= 1_500_000 * 512,
                "Btrfs fixture exceeds partition"
            );
            raw.seek(SeekFrom::Start(133_120 * 512))?;
            std::io::copy(&mut image, &mut raw)?;
        }
        raw.sync_all()?;
        drop(raw);
        let (root_fs, no_replay, format_root) = if btrfs.is_some() {
            ("btrfs", "rescue=nologreplay", "")
        } else {
            (
                "ext4",
                "noload",
                "mkfs.ext4 -q -F -L VioletQaRoot /dev/vda2",
            )
        };

        let result = live::disk_job(
            &store,
            &id,
            1,
            &iso,
            &format!(
                r#"
set -eu
test ! -e /dev/vdb
modprobe btrfs
apk --no-network add e2fsprogs >/dev/null
mkfs.ext4 -q -F -L VioletQaBoot /dev/vda1
{format_root}
mkdir -p /mnt/root
blkid /dev/vda1 /dev/vda2 || :
mount -t {root_fs} /dev/vda2 /mnt/root || {{ dmesg | tail -18; exit 1; }}
mkdir -p /mnt/root/boot /mnt/root/usr/lib /mnt/root/etc/systemd/system
printf 'ID=fedora\n' >/mnt/root/usr/lib/os-release
printf 'root:x:0:0:root:/root:/bin/sh\n' >/mnt/root/etc/passwd
printf 'LABEL=VioletQaBoot /boot ext4 defaults 0 2\n' >/mnt/root/etc/fstab
mount -t ext4 /dev/vda1 /mnt/root/boot || {{ dmesg | tail -18; exit 1; }}
mkdir -p /mnt/root/boot/loader/entries
printf 'title Fedora test\noptions root=LABEL=VioletQaRoot\n' >/mnt/root/boot/loader/entries/test.conf
umount /mnt/root/boot
umount /mnt/root
"#
            ),
        )?;
        ensure!(result["code"] == 0, "writing fixture failed: {result}");

        let mut i = profile("Fedora-Workstation-Live.iso");
        i.desktop_clipboard = Some(true);
        i.desktop_files = true;
        // Exercise the same guest when its blkid output has no filesystem TYPE.
        // Keep kernel diagnostics from the real maintenance VM on test failure.
        let setup = format!(
            "blkid() {{ command blkid \"$@\" | sed 's/ TYPE=\"[^\"]*\"//g'; }}\n(\n{}\n)\nstatus=$?\n[ \"$status\" -eq 0 ] || dmesg | tail -48\nexit \"$status\"\n",
            bundle(&i)
        );
        let result = live::disk_job(&store, &id, 1, &iso, &setup)?;
        let output = string(&result, "output")?;
        ensure!(
            result["code"] == 0
                && output.contains("Probe /dev/vda2: unknown")
                && output.contains(&format!("Selected /dev/vda2 {root_fs}"))
                && output.contains("VIOLET-LINUX-FEDORA"),
            "offline provisioning failed: {result}"
        );
        let result = live::disk_job(
            &store,
            &id,
            1,
            &iso,
            &format!(
                r#"
set -eu
mkdir -p /mnt/root
mount -t {root_fs} -o ro,{no_replay} /dev/vda2 /mnt/root
mount -t ext4 -o ro,noload /dev/vda1 /mnt/root/boot
grep -Fx 'options root=LABEL=VioletQaRoot nousershstk' /mnt/root/boot/loader/entries/test.conf
test -s /mnt/root/usr/local/lib/violet/violet-clipboard.py
test -s /mnt/root/usr/local/lib/violet/violet-files.py
test -s /mnt/root/etc/xdg/autostart/violet-clipboard.desktop
test -s /mnt/root/etc/xdg/autostart/violet-files.desktop
umount /mnt/root/boot
umount /mnt/root
"#
            ),
        )?;
        ensure!(result["code"] == 0, "verifying fixture failed: {result}");
        Ok(())
    }
}
