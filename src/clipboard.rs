use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use std::{
    io::{BufRead, BufReader, Read},
    time::Duration,
};

const TEXT_LIMIT: usize = 65536;
const LINE_LIMIT: u64 = 88 * 1024;

pub fn path(id: &str) -> Result<PathBuf> {
    Ok(qmp::path(id)?.with_extension("clp"))
}

fn valid_text(text: &str) -> Result<()> {
    ensure!(
        text.len() <= TEXT_LIMIT && !text.contains('\0'),
        "clipboard text exceeds 64 KiB or contains NUL"
    );
    Ok(())
}

fn exchange(io: impl Read + Write, text: Option<&str>) -> Result<Value> {
    let mut stream = BufReader::new(io);
    let nonce = uid();
    let request = if let Some(text) = text {
        valid_text(text)?;
        format!("V1 {nonce} SET {}", STANDARD.encode(text))
    } else {
        format!("V1 {nonce} GET")
    };
    // The leading separator discards any partial request left by a disconnected peer.
    writeln!(stream.get_mut(), "\n{request}")?;
    let prefix = format!("V1 {nonce} ");
    for _ in 0..4 {
        let mut line = Vec::new();
        (&mut stream)
            .take(LINE_LIMIT)
            .read_until(b'\n', &mut line)?;
        ensure!(
            line.pop() == Some(b'\n'),
            "missing or oversized clipboard reply"
        );
        let Some(reply) = std::str::from_utf8(&line)?.strip_prefix(&prefix) else {
            continue;
        };
        if text.is_some() && reply == "OK" {
            return Ok(json!({"written":true}));
        }
        if text.is_none()
            && let Some(encoded) = reply.strip_prefix("TEXT ")
        {
            let text = String::from_utf8(STANDARD.decode(encoded)?)?;
            valid_text(&text)?;
            return Ok(json!({"text":text}));
        }
        bail!("Linux desktop clipboard unavailable");
    }
    bail!("clipboard reply did not match the request")
}

pub fn command(i: &Instance, a: &Value) -> Result<Value> {
    ensure!(
        boot::generic(i) && i.desktop_clipboard == Some(true),
        "enable shared clipboard for this Linux desktop"
    );
    let run = i.run.as_ref().context("instance is not running")?;
    ensure!(run.embedded && !run.paused, "instance display is inactive");
    let id = run
        .monitor
        .as_deref()
        .context("missing instance identity")?;
    let stream = qmp::Monitor::connect_local(path(id)?)
        .context("clipboard channel unavailable, restart the instance")?;
    stream.set_read_timeout(Some(Duration::from_millis(2600)))?;
    stream.set_write_timeout(Some(Duration::from_millis(2600)))?;
    exchange(stream, a["text"].as_str())
        .context("check that Violet Clipboard is running in the Linux desktop session")
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Cursor;

    struct Guest {
        request: Vec<u8>,
        reply: Option<Cursor<Vec<u8>>>,
        response: &'static str,
    }

    impl Read for Guest {
        fn read(&mut self, buffer: &mut [u8]) -> std::io::Result<usize> {
            let reply = self.reply.get_or_insert_with(|| {
                let request = std::str::from_utf8(&self.request).unwrap();
                let nonce = request.split_whitespace().nth(1).unwrap();
                Cursor::new(
                    format!("V1 stale TEXT c3RhbGU=\nV1 {nonce} {}\n", self.response).into_bytes(),
                )
            });
            reply.read(buffer)
        }
    }

    impl Write for Guest {
        fn write(&mut self, data: &[u8]) -> std::io::Result<usize> {
            self.request.write(data)
        }

        fn flush(&mut self) -> std::io::Result<()> {
            Ok(())
        }
    }

    fn guest(response: &'static str) -> Guest {
        Guest {
            request: Vec::new(),
            reply: None,
            response,
        }
    }

    #[test]
    fn handles_unicode_empty_text_and_stale_responses() {
        assert_eq!(
            exchange(guest("TEXT 5L2g5aW9Cg=="), None).unwrap()["text"],
            "你好\n"
        );
        assert_eq!(exchange(guest("TEXT "), None).unwrap()["text"], "");
        assert_eq!(
            exchange(guest("OK"), Some("剪贴板 ☕\n")).unwrap(),
            json!({"written":true})
        );
    }

    #[test]
    fn rejects_invalid_or_unexpected_clipboard_data() {
        assert!(exchange(guest("TEXT AA=="), None).is_err());
        assert!(exchange(guest("TEXT /w=="), None).is_err());
        assert!(exchange(guest("TEXT Zg=="), Some("text")).is_err());
        assert!(exchange(guest("OK"), Some(&"x".repeat(TEXT_LIMIT + 1))).is_err());
    }
}
