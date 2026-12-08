use super::*;
use sha2::{Digest, Sha256};

// Store lock required. A recovery copy must never describe an older generation:
// it could forget a running VM or refer to a retired system disk.
impl Store {
    pub(super) fn write_atomic(&self, name: &str, bytes: &[u8]) -> Result<()> {
        let tmp = self.root.join(format!("{}.partial", uid()));
        let mut out = File::create_new(&tmp)?;
        let result = (|| -> Result<()> {
            out.write_all(bytes)?;
            out.sync_all()?;
            drop(out);
            fs::rename(&tmp, self.root.join(name))?;
            Ok(())
        })();
        if result.is_err() {
            let _ = fs::remove_file(tmp);
        }
        result
    }
    fn mirror(&self, bytes: &[u8]) -> Result<()> {
        let mut record = Sha256::digest(bytes).to_vec();
        record.extend_from_slice(bytes);
        self.write_atomic("state.recovery", &record)
    }
    pub(super) fn seed_index(&self) {
        // A previous version may have committed a newer index without a mirror.
        // Inventory has just validated the primary under this same store lock.
        if let Ok(bytes) = fs::read(self.root.join("state.json")) {
            let mirror = self.root.join("state.recovery");
            if let Ok(record) = fs::read(&mirror)
                && record.get(32..) == Some(&bytes[..])
                && record[..32] == Sha256::digest(&bytes)[..]
            {
                return;
            }
            if self.mirror(&bytes).is_err() {
                // A stale snapshot is worse than an unavailable one.
                let _ = fs::remove_file(mirror);
            }
        }
    }
    pub(super) fn commit_index(&self, bytes: &[u8]) -> Result<()> {
        let backup = self.root.join("state.recovery");
        if backup.try_exists()? {
            fs::remove_file(backup)?;
        }
        self.write_atomic("state.json", bytes)?;
        // The transaction is already committed. Failure to mirror must not roll it back.
        let _ = self.mirror(bytes);
        Ok(())
    }
    pub(super) fn recover_index(&self, a: &Value) -> Result<Value> {
        ensure!(a["confirm"] == "restore", "confirm restore required");
        let primary = self.root.join("state.json");
        let exists = primary.try_exists()?;
        if exists {
            let raw = fs::read(&primary)?;
            ensure!(
                serde_json::from_slice::<Value>(&raw).is_err(),
                "index parses; refusing to overwrite"
            );
        }
        let copy = fs::read(self.root.join("state.recovery")).context("no local recovery copy")?;
        ensure!(copy.len() > 32, "truncated recovery copy");
        let (expected, bytes) = copy.split_at(32);
        ensure!(
            &Sha256::digest(bytes)[..] == expected,
            "recovery checksum mismatch"
        );
        let checked = self.checked_state(serde_json::from_slice(bytes)?)?;
        if exists {
            let mut original = File::create_new(
                self.root
                    .join("backups")
                    .join(format!("index-{}.damaged", uid())),
            )?;
            std::io::copy(&mut File::open(&primary)?, &mut original)?;
            original.sync_all()?;
        }
        self.write_atomic("state.json", bytes)?;
        Ok(
            json!({"instances":checked.instances.len(),"volumes":checked.volumes.len(),"preserved":exists}),
        )
    }
}
