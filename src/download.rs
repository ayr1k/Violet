//! Private desktop helper: approved catalog entries only, never an arbitrary URL.
use anyhow::{Context, Result, ensure};
use reqwest::{StatusCode, blocking::Client, redirect::Policy};
use serde::Deserialize;
use std::{
    fs::File,
    io::{self, Read, Write},
    os::windows::io::AsHandle,
    time::Duration,
};

#[derive(Deserialize)]
struct Item {
    id: String,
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
        .find(|entry| entry.id == id)
        .context("unknown catalog entry")
}

fn client() -> Result<Client> {
    Ok(Client::builder()
        .use_rustls_tls()
        .https_only(true)
        .redirect(Policy::limited(7))
        .user_agent(concat!("Violet/", env!("CARGO_PKG_VERSION")))
        .connect_timeout(Duration::from_secs(12))
        .timeout(Duration::from_secs(2 * 60 * 60))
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
