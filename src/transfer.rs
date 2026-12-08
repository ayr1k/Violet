use super::*;
use sha2::{Digest, Sha256};
use std::{io::Read, os::windows::fs::OpenOptionsExt};
pub const MAX_FILE: u64 = 512 * 1024 * 1024;
pub fn valid_leaf(name: &str) -> Result<()> {
    ensure!(
        !name.is_empty()
            && name.len() <= 200
            && name != "."
            && !name.ends_with(['.', ' '])
            && !name.contains(['\\', '/', ':', '<', '>', '|', '?', '*', '"'])
            && !name.chars().any(char::is_control),
        "invalid filename"
    );
    Ok(())
}
pub fn staged(store: &Store, name: &str) -> Result<(File, u64, String)> {
    valid_leaf(name)?;
    let root = store.root.join("inbox");
    let p = root.join(name);
    ensure!(
        p.is_file()
            && !p.symlink_metadata()?.is_symlink()
            && !root.symlink_metadata()?.is_symlink()
            && root.canonicalize()?.parent() == Some(store.root.canonicalize()?.as_path()),
        "place regular files in inbox/"
    );
    ensure!(
        p.canonicalize()?.parent() == Some(root.canonicalize()?.as_path()),
        "inbox escape"
    );
    let mut f = OpenOptions::new().read(true).share_mode(1).open(p)?;
    let size = f.metadata()?.len();
    ensure!(
        (1..=MAX_FILE).contains(&size),
        "file size must be 1 byte..512 MiB"
    );
    let mut hash = Sha256::new();
    let mut buf = [0u8; 65536];
    loop {
        let n = f.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hash.update(&buf[..n]);
    }
    use std::io::Seek;
    f.rewind()?;
    Ok((
        f,
        size,
        hash.finalize().iter().map(|b| format!("{b:02x}")).collect(),
    ))
}

pub fn artifact(store: &Store, encoded: &str) -> Result<Value> {
    use base64::{Engine, engine::general_purpose::STANDARD};
    let (digest, b64) = encoded
        .split_once('\n')
        .context("invalid artifact header")?;
    let bytes = STANDARD.decode(b64.replace('\n', ""))?;
    ensure!(bytes.len() <= 262144, "artifact too large");
    let hash: String = Sha256::digest(&bytes)
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect();
    ensure!(hash == digest, "artifact checksum mismatch");
    let root = store.root.join("outbox");
    ensure!(
        root.canonicalize()?.parent() == Some(store.root.canonicalize()?.as_path())
            && !root.symlink_metadata()?.is_symlink(),
        "invalid outbox"
    );
    let path = root.join(format!("{}.bin", uid()));
    let mut file = File::create_new(&path)?;
    if let Err(e) = file.write_all(&bytes).and_then(|_| file.sync_all()) {
        drop(file);
        let _ = fs::remove_file(&path);
        return Err(e.into());
    }
    Ok(json!({"path":path,"bytes":bytes.len(),"sha256":digest}))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn verify_before_publishing_artifacts() {
        let root = std::env::temp_dir().join(format!("violet-artifact-{}", uid()));
        let store = Store::open(root.clone()).unwrap();
        assert!(artifact(&store, "00\nYWJj").is_err());
        assert!(artifact(&store, "malformed").is_err());
        assert_eq!(fs::read_dir(root.join("outbox")).unwrap().count(), 0);
        let data = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\nYWJj\n";
        let first = artifact(&store, data).unwrap();
        let second = artifact(&store, data).unwrap();
        assert_ne!(first["path"], second["path"]);
        assert_eq!(fs::read(first["path"].as_str().unwrap()).unwrap(), b"abc");
        fs::remove_dir_all(root).unwrap();
    }
}
