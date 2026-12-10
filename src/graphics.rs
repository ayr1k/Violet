use super::*;
use std::io::{self, Read};
use std::time::Duration;

pub fn supported(i: &Instance) -> bool {
    android::private(i)
        && i.iso
            .as_ref()
            .is_some_and(|x| x.to_ascii_lowercase().contains("bliss-v16."))
}
fn dimensions(header: [u8; 16]) -> Result<(usize, usize)> {
    let field = |k| u32::from_le_bytes(header[k..k + 4].try_into().unwrap()) as usize;
    let (w, h) = (field(0), field(4));
    ensure!(
        w > 0 && h > 0 && w <= 8192 && h <= 8192 && w * h <= 16_777_216,
        "invalid frame dimensions"
    );
    ensure!(
        matches!(field(8), 1 | 2),
        "unsupported Android pixel format"
    );
    Ok((w, h))
}
// A disconnected screencap can still be blocked writing the old frame to virtio.
// Drain up to one maximum RGBA frame plus channel buffering. The unique leading
// '@' never occurs in the rest of a token. No frame request precedes this ack.
fn sync_channel(reader: impl Read, marker: &[u8]) -> Result<()> {
    let mut matched = 0;
    for byte in io::BufReader::new(reader.take(68 * 1024 * 1024)).bytes() {
        let b = byte?;
        if marker[matched] == b {
            matched += 1;
            if matched == marker.len() {
                return Ok(());
            }
        } else {
            matched = usize::from(b == b'@');
        }
    }
    bail!("display synchronization failed")
}
// Refuse unexpected dimensions before allocating or forwarding any guest pixels.
fn stream_size(reader: &mut impl Read, request: u8) -> Result<(u32, u32)> {
    let mut line = [0u8; 10];
    for n in 0..line.len() {
        reader.read_exact(&mut line[n..=n])?;
        if line[n] == b'\n' {
            let (w, h) = std::str::from_utf8(&line[..n])?
                .split_once('x')
                .context("missing RGB dimensions")?;
            let size = (w.parse::<u32>()?, h.parse::<u32>()?);
            let approved: &[(u32, u32)] = match request {
                7 => &[(960, 600), (600, 960), (540, 960), (960, 540)],
                8 => &[(1280, 800), (800, 1280), (720, 1280), (1280, 720)],
                _ => &[
                    (1280, 800),
                    (800, 1280),
                    (720, 1280),
                    (1280, 720),
                    (1600, 900),
                    (900, 1600),
                    (1920, 1080),
                    (1080, 1920),
                    (2560, 1440),
                    (1440, 2560),
                    (2560, 1600),
                    (1600, 2560),
                    (3840, 2160),
                    (2160, 3840),
                ],
            };
            ensure!(approved.contains(&size), "unsupported stream size");
            return Ok(size);
        }
    }
    bail!("oversized stream header")
}
// Stream complete RGB frames or serve individual screenshots on a dedicated channel.
pub fn stream(i: &Instance) -> Result<()> {
    ensure!(
        supported(i) && i.run.as_ref().is_some_and(|x| x.embedded),
        "embedded Bliss display required"
    );
    let id = engine::verified_monitor_id(i)?;
    let mut s = qmp::Monitor::connect_local(qmp::path(id)?.with_extension("vid"))?;
    s.set_read_timeout(Some(Duration::from_secs(240)))?;
    s.set_write_timeout(Some(Duration::from_secs(8)))?;
    let mut input = io::stdin().lock();
    let mut out = io::stdout().lock();
    let marker = format!("@{}\n", uid());
    s.write_all(marker.as_bytes())?;
    sync_channel(&mut s, marker.as_bytes())?;
    let mut pixels = Vec::new();
    let mut req = [0u8; 1];
    while input.read_exact(&mut req).is_ok() {
        if req[0] == 8 && !i.run.as_ref().is_some_and(|r| r.balanced_stream) {
            req[0] = 6;
        }
        if matches!(req[0], 3 | 5..=8) {
            // 3 and 5 keep the fixed-size headerless protocol for existing callers.
            let compact = matches!(req[0], 5 | 7);
            let adaptive = req[0] >= 6;
            let (w, h) = if adaptive {
                s.set_read_timeout(Some(Duration::from_secs(8)))?;
                s.write_all(match req[0] {
                    7 => b"smooth\n",
                    8 => b"balanced\n",
                    _ => b"adaptive\n",
                })?;
                stream_size(&mut s, req[0])?
            } else {
                s.write_all(if compact { b"compact\n" } else { b"stream\n" })?;
                if compact { (960, 600) } else { (1280, 800) }
            };
            s.set_read_timeout(None)?;
            use std::os::windows::io::AsHandle;
            let stdout = io::stdout();
            let mut pipe = File::from(stdout.as_handle().try_clone_to_owned()?);
            if adaptive {
                pipe.write_all(&w.to_le_bytes())?;
                pipe.write_all(&h.to_le_bytes())?;
            }
            // Never read across a frame boundary: a static guest may stop producing pixels.
            let frame = w as usize * h as usize * 3;
            let mut chunk = vec![0; frame.min(512 * 1024)];
            loop {
                let mut left = frame;
                while left > 0 {
                    let n = left.min(chunk.len());
                    if let Err(e) = s.read_exact(&mut chunk[..n]) {
                        if e.kind() == io::ErrorKind::UnexpectedEof && left == frame {
                            return Ok(());
                        }
                        return Err(e.into());
                    }
                    pipe.write_all(&chunk[..n])?;
                    left -= n;
                }
            }
        }
        ensure!(matches!(req[0], 2 | 4), "invalid pixel size");
        s.write_all(b"frame\n")?;
        let mut header = [0; 16];
        s.read_exact(&mut header)?;
        let (w, h) = dimensions(header)?;
        pixels.resize(w * h * 4, 0u8);
        s.read_exact(&mut pixels)?;
        let len = pack(&mut pixels, req[0]);
        out.write_all(&header[..8])?;
        out.write_all(&pixels[..len])?;
        out.flush()?;
    }
    Ok(())
}
fn pack(data: &mut [u8], bpp: u8) -> usize {
    if bpp == 4 {
        for p in data.as_chunks_mut::<4>().0 {
            p.swap(0, 2);
        }
        data.len()
    } else {
        for k in 0..data.len() / 4 {
            let [r, g, b] = [data[k * 4], data[k * 4 + 1], data[k * 4 + 2]];
            data[k * 2] = (g << 3 & 0xe0) | (b >> 3);
            data[k * 2 + 1] = (r & 0xf8) | (g >> 5);
        }
        data.len() / 2
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reconnect_discards_partial_frames() {
        let mut stale = vec![0xff; 8190];
        stale.extend_from_slice(b"@old\n@@ne@new\n");
        assert!(sync_channel(&stale[..], b"@new\n").is_ok());
        assert!(sync_channel(&stale[..], b"@wrong\n").is_err());
        assert!(sync_channel(&stale[..stale.len() - 1], b"@new\n").is_err());
    }
    #[test]
    fn adaptive_header_is_bounded_and_keeps_first_pixel() {
        for (w, h, compact) in [
            (1920, 1080, false),
            (1080, 1920, false),
            (2560, 1440, false),
            (1440, 2560, false),
            (2560, 1600, false),
            (1600, 2560, false),
            (3840, 2160, false),
            (2160, 3840, false),
            (1280, 800, false),
            (720, 1280, false),
            (1280, 720, false),
            (800, 1280, false),
            (960, 600, true),
            (540, 960, true),
            (960, 540, true),
            (600, 960, true),
        ] {
            let input = format!("{w}x{h}\nRGB");
            let mut src = input.as_bytes();
            assert_eq!(
                stream_size(&mut src, if compact { 7 } else { 6 }).unwrap(),
                (w, h)
            );
            assert_eq!(src, b"RGB");
        }
        for input in [
            "",
            "0x0\n",
            "100000x100000\n",
            "720x1280",
            "960x600\n",
            "NaNx800\n",
            "123456789012",
        ] {
            assert!(stream_size(&mut input.as_bytes(), 6).is_err());
        }
    }
    #[test]
    fn compact_stream_never_accepts_oversize_frames() {
        for header in ["3840x2160\n", "2560x1440\n", "8192x8192\n", "1920x1080\n"] {
            assert!(stream_size(&mut header.as_bytes(), 7).is_err());
            assert!(stream_size(&mut header.as_bytes(), 8).is_err());
        }
        assert!(stream_size(&mut "3840x2161\n".as_bytes(), 6).is_err());
        for (w, h) in [(1280, 720), (720, 1280), (1280, 800), (800, 1280)] {
            let data = format!("{w}x{h}\nRGB");
            let mut input = data.as_bytes();
            assert_eq!(stream_size(&mut input, 8).unwrap(), (w, h));
            assert_eq!(input, b"RGB");
        }
    }
    #[test]
    fn bounded_frames() {
        let mut h = [0; 16];
        assert!(dimensions(h).is_err());
        h[0] = 1;
        h[4] = 1;
        h[8] = 1;
        assert_eq!(dimensions(h).unwrap(), (1, 1));
        h[3] = 255;
        assert!(dimensions(h).is_err());
    }
    #[test]
    fn pixels() {
        let mut p = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255];
        let mut b = p;
        assert_eq!(pack(&mut b, 4), 12);
        assert_eq!(&b[..4], &[0, 0, 255, 255]);
        assert_eq!(pack(&mut p, 2), 6);
        assert_eq!(&p[..6], &[0, 248, 224, 7, 31, 0]);
    }
}
