//! Private desktop helper: approved catalog entries only, never an arbitrary URL.
use anyhow::{Context, Result, ensure};
use reqwest::{StatusCode, blocking::Client, redirect::Policy};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{self, Read, Write},
    os::windows::io::AsHandle,
    path::Path,
    time::Duration,
};

#[derive(Deserialize)]
struct Item {
    id: String,
    #[serde(default, rename = "officialOnly")]
    official_only: bool,
    #[serde(rename = "fileName")]
    file_name: String,
    hash: String,
    url: String,
    length: Option<u64>,
    #[serde(rename = "maxBytes")]
    max_bytes: Option<u64>,
}

impl Item {
    fn limit(&self) -> Result<u64> {
        let max = self
            .length
            .or(self.max_bytes)
            .context("missing media limit")?;
        ensure!(
            max > 0
                && max <= 8 * 1024 * 1024 * 1024
                && self.length.is_none() != self.max_bytes.is_none(),
            "invalid media limit"
        );
        Ok(max)
    }
    fn check_size(&self, n: u64) -> Result<()> {
        ensure!(
            n > 0 && n <= self.limit()? && self.length.is_none_or(|expected| expected == n),
            "unexpected media length"
        );
        Ok(())
    }
}

fn item(id: &str) -> Result<Item> {
    serde_json::from_str::<Vec<Item>>(include_str!("catalog.json"))?
        .into_iter()
        .find(|entry| !entry.official_only && entry.id == id)
        .context("unknown catalog entry")
}

fn client() -> Result<Client> {
    client_with_timeout(Duration::from_secs(2 * 60 * 60))
}

fn client_with_timeout(timeout: Duration) -> Result<Client> {
    Ok(Client::builder()
        .use_rustls_tls()
        .https_only(true)
        .redirect(Policy::limited(7))
        .user_agent(concat!("Violet/", env!("CARGO_PKG_VERSION")))
        .connect_timeout(Duration::from_secs(12))
        .timeout(timeout)
        .build()?)
}

fn transfer(client: &Client, item: &Item, out: &mut impl Write) -> Result<()> {
    let response = client.get(&item.url).send()?;
    ensure!(
        response.status() == StatusCode::OK,
        "unexpected HTTP status {}",
        response.status()
    );
    if let Some(n) = response.content_length() {
        item.check_size(n)?;
    }
    // The parent hashes the staged file and publishes it only on exact digest match.
    let mut body = response.take(item.limit()?);
    let n = io::copy(&mut body, out)?;
    item.check_size(n)?;
    let mut extra = [0u8; 1];
    ensure!(
        body.into_inner().read(&mut extra)? == 0,
        "excess media bytes"
    );
    out.flush()?;
    Ok(())
}

pub fn fetch(id: &str) -> Result<()> {
    let entry = item(id)?;
    let mut out = File::from(io::stdout().as_handle().try_clone_to_owned()?);
    transfer(&client()?, &entry, &mut out)
}

pub(crate) fn alpine_name() -> Result<String> {
    Ok(item("Alpine")?.file_name)
}

pub(crate) fn desktop_alpine(store: &super::Store) -> Result<(String, File)> {
    use std::os::windows::fs::OpenOptionsExt;
    let media = item("Alpine")?;
    let path = store.root.join("images").join(&media.file_name);
    if !path.try_exists()? {
        let staged = store
            .root
            .join("images")
            .join(format!(".violet-{}", super::uid()));
        prepare_alpine(&path, &staged, true, || Ok(()))?;
        let result = fs::rename(&staged, &path);
        if result.is_err() {
            let _ = fs::remove_file(staged);
            if !path.try_exists()? {
                result?;
            }
        }
    }
    ensure!(
        !path.symlink_metadata()?.is_symlink(),
        "invalid Alpine ISO link"
    );
    // Deny writes and deletion until the isolated QEMU process is finished.
    let mut file = fs::OpenOptions::new().read(true).share_mode(1).open(path)?;
    media.check_size(file.metadata()?.len())?;
    let mut digest = Sha256::new();
    let mut buffer = [0; 65536];
    loop {
        let count = file.read(&mut buffer)?;
        if count == 0 {
            break;
        }
        digest.update(&buffer[..count]);
    }
    let hash: String = digest
        .finalize()
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect();
    ensure!(hash == media.hash, "Alpine ISO SHA-256 mismatch");
    Ok((media.file_name, file))
}

// Copy and verify the same bytes that will be given to QEMU. The task's private
// copy does not refer back to the live workspace or to a downloaded URL.
pub(crate) fn prepare_alpine(
    source: &Path,
    dest: &Path,
    online: bool,
    check: impl Fn() -> Result<()>,
) -> Result<()> {
    let media = item("Alpine")?;
    let mut input: Box<dyn Read> = match fs::symlink_metadata(source) {
        Ok(meta) => {
            ensure!(meta.is_file() && !meta.is_symlink(), "invalid Alpine ISO");
            media.check_size(meta.len())?;
            Box::new(File::open(source)?)
        }
        Err(e) if e.kind() == io::ErrorKind::NotFound => {
            ensure!(
                online,
                "prepare the catalog Alpine ISO in Violet's Image Center, or enable network preparation for this connection"
            );
            let response = client_with_timeout(Duration::from_secs(180))?
                .get(&media.url)
                .send()
                .context("Alpine download failed. Import the catalog ISO in Violet's Image Center to run offline")?;
            ensure!(
                response.status() == StatusCode::OK,
                "Alpine download returned {}",
                response.status()
            );
            Box::new(response)
        }
        Err(e) => return Err(e.into()),
    };
    let temp = dest.with_extension("partial");
    let mut output = File::create_new(&temp)?;
    let result = (|| -> Result<()> {
        let max = media.limit()?;
        let mut digest = Sha256::new();
        let mut total = 0;
        let mut buf = [0; 65536];
        loop {
            check()?;
            let n = input.read(&mut buf)?;
            if n == 0 {
                break;
            }
            total += n as u64;
            ensure!(total <= max, "Alpine ISO exceeds its catalog size");
            digest.update(&buf[..n]);
            output.write_all(&buf[..n])?;
        }
        media.check_size(total)?;
        let hash: String = digest
            .finalize()
            .iter()
            .map(|b| format!("{b:02x}"))
            .collect();
        ensure!(hash == media.hash, "Alpine ISO SHA-256 mismatch");
        output.sync_all()?;
        drop(output);
        fs::rename(&temp, dest)?;
        Ok(())
    })();
    if result.is_err() {
        let _ = fs::remove_file(temp);
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_catalog_ids() {
        for id in [
            "QEMU",
            "Android13",
            "Android12L",
            "Android9",
            "Android81",
            "UbuntuServer",
            "Xubuntu",
            "Fedora",
            "SystemRescue",
            "Alpine",
        ] {
            let entry = item(id).unwrap();
            assert!(entry.url.starts_with("https://") && entry.limit().is_ok());
        }
        assert!(item("https://example.org/").is_err());
        assert!(item("../QEMU").is_err());
        assert!(item("ArchLinux").is_err());
        assert!(item("ManjaroKDE").is_err());
    }

    #[test]
    fn bounded_large_downloads_and_pinned_lengths() {
        let linux = item("Xubuntu").unwrap();
        assert!(linux.check_size(5_200_000_000).is_ok());
        assert!(linux.check_size(linux.limit().unwrap() + 1).is_err());
        assert!(linux.check_size(0).is_err());
        for id in ["QEMU", "Alpine", "Android13", "Android9", "Fedora"] {
            let media = item(id).unwrap();
            let expected = media.length.unwrap();
            assert!(media.check_size(expected).is_ok());
            assert!(media.check_size(expected - 1).is_err());
            assert!(media.check_size(expected + 1).is_err());
        }
    }
    #[test]
    fn cleartext_refused() {
        let mut entry = item("QEMU").unwrap();
        entry.url = "http://127.0.0.1:1/".into();
        let err = transfer(&client().unwrap(), &entry, &mut io::sink()).unwrap_err();
        assert!(err.downcast_ref::<reqwest::Error>().unwrap().is_builder());
    }

    #[test]
    fn rustls_sends_modern_hello_and_rejects_invalid_peer() {
        use std::net::TcpListener;
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let mut entry = item("QEMU").unwrap();
        entry.url = format!("https://{}/", listener.local_addr().unwrap());
        let worker =
            std::thread::spawn(move || transfer(&client().unwrap(), &entry, &mut io::sink()));
        listener.set_nonblocking(true).unwrap();
        let start = std::time::Instant::now();
        let mut socket = loop {
            if let Ok((s, _)) = listener.accept() {
                break s;
            }
            assert!(start.elapsed() < Duration::from_secs(5));
            std::thread::sleep(Duration::from_millis(20));
        };
        socket
            .set_read_timeout(Some(Duration::from_secs(3)))
            .unwrap();
        let mut hello = [0; 11];
        socket.read_exact(&mut hello).unwrap();
        assert_eq!((hello[0], hello[5], hello[9], hello[10]), (22, 1, 3, 3));
        drop(socket);
        assert!(worker.join().unwrap().is_err());
    }
}
