//! Map an aspect-fitted frame to Android's logical display. QEMU USB tablet
//! coordinates cannot reach the entire logical desktop on letterboxed Bliss.
use super::*;
use std::{
    io::Read,
    net::TcpStream,
    time::{Duration, Instant},
};

const MAX: u16 = 32767;

#[derive(Default, Clone, Copy)]
struct Mapping {
    frame: (u16, u16),
    logical: (u16, u16),
}
impl Mapping {
    // Both outer WPF padding and inner Android padding must be excluded exactly once.
    fn project(self, x: u16, y: u16, clamp: bool) -> Option<(u16, u16)> {
        let (w, h) = self.logical;
        if w == 0 || h == 0 {
            return None;
        }
        let (fw, fh) = match self.frame {
            (0, _) | (_, 0) => (w, h),
            other => other,
        };
        let scale = (fw as f64 / w as f64).min(fh as f64 / h as f64);
        let axis = |v: u16, frame: u16, logical: u16| {
            let extent = (logical as f64 * scale).floor().max(1.);
            let pad = ((frame as f64 - extent) / 2.).floor();
            let pixel = v.min(MAX) as f64 * frame as f64 / MAX as f64 - pad;
            // A normalized endpoint denotes the last physical pixel.
            if !clamp && (pixel < -0.05 || (pixel >= extent && extent < frame as f64)) {
                return None;
            }
            Some(((pixel * logical as f64 / extent).floor() as u16).min(logical - 1))
        };
        Some((axis(x, fw, w)?, axis(y, fh, h)?))
    }
}

// Android action indices refer to positions in the current event, not stable IDs.
// Include the departing contact in POINTER_UP and compact only after serialization.
#[derive(Default)]
struct Touches(Vec<(u8, u16, u16)>);
impl Touches {
    fn packet(&mut self, mask: u8, x: u16, y: u16, bounds: (u16, u16)) -> Option<Vec<u8>> {
        let id = mask & 15;
        let index = self.0.iter().position(|p| p.0 == id);
        let scale = |v: u16, n: u16| {
            (((v.min(MAX) as u32 * n as u32 + MAX as u32 / 2) / MAX as u32) as u16)
                .min(n.saturating_sub(1))
        };
        let pos = (id, scale(x, bounds.0), scale(y, bounds.1));
        let action: u16 = match mask {
            144..=153 if index.is_none() && bounds.0 > 0 && bounds.1 > 0 => {
                let n = self.0.len();
                self.0.push(pos);
                if n == 0 { 0 } else { 5 | ((n as u16) << 8) }
            }
            160..=169 => {
                self.0[index?] = pos;
                2
            }
            176..=185 => {
                let n = index?;
                if self.0.len() == 1 {
                    1
                } else {
                    6 | ((n as u16) << 8)
                }
            }
            190 if !self.0.is_empty() => 3,
            _ => return None,
        };
        let mut data = vec![126, (action >> 8) as u8, action as u8, self.0.len() as u8];
        for &(finger, a, b) in &self.0 {
            data.push(finger);
            data.extend_from_slice(&a.to_be_bytes());
            data.extend_from_slice(&b.to_be_bytes());
        }
        if mask == 190 {
            self.0.clear();
        } else if mask >= 176 {
            self.0.remove(index?);
        }
        Some(data)
    }
}

pub struct AndroidPointer {
    touches: Touches,
    path: PathBuf,
    socket: Option<TcpStream>,
    map: Mapping,
    next_query: Instant,
    held: u8,
    outside: bool,
    last: (u16, u16),
}
impl AndroidPointer {
    pub fn new(id: &str) -> Result<Self> {
        Ok(Self {
            touches: Touches::default(),
            path: qmp::path(id)?.with_extension("vpt"),
            socket: None,
            map: Mapping::default(),
            next_query: Instant::now(),
            held: 0,
            outside: false,
            last: (0, 0),
        })
    }
    pub fn touch(&mut self, mask: u8, x: u16, y: u16) -> Result<()> {
        if (144..=153).contains(&mask) && self.touches.0.is_empty() {
            self.release()?;
            self.refresh()?;
        }
        if let Some(packet) = self.touches.packet(mask, x, y, self.map.logical) {
            self.socket
                .as_mut()
                .context("touch disconnected")?
                .write_all(&packet)?;
        }
        Ok(())
    }
    pub fn resize(&mut self, w: u16, h: u16) {
        self.map.frame = (w, h);
        self.next_query = Instant::now();
    }
    fn refresh(&mut self) -> Result<()> {
        if self.socket.is_none() {
            let s = qmp::Monitor::connect_local(self.path.clone())?;
            s.set_read_timeout(Some(Duration::from_millis(400)))?;
            s.set_write_timeout(Some(Duration::from_millis(400)))?;
            self.socket = Some(s);
        }
        let s = self.socket.as_mut().unwrap();
        s.write_all(&[127])?;
        let mut size = [0; 8];
        s.read_exact(&mut size)?;
        let w = u32::from_be_bytes(size[..4].try_into()?);
        let h = u32::from_be_bytes(size[4..].try_into()?);
        ensure!(
            (1..=8192).contains(&w) && (1..=8192).contains(&h),
            "invalid Android display bounds"
        );
        self.map.logical = (w as u16, h as u16);
        Ok(())
    }
    fn emit(&mut self, action: u8, button: u8, wheel: i8) -> Result<()> {
        let [xh, xl] = self.last.0.to_be_bytes();
        let [yh, yl] = self.last.1.to_be_bytes();
        self.socket
            .as_mut()
            .context("pointer disconnected")?
            .write_all(&[action, xh, xl, yh, yl, self.held, button, wheel as u8])?;
        Ok(())
    }
    fn release(&mut self) -> Result<()> {
        if self.held != 0 {
            let previous = self.held;
            self.held = 0;
            self.emit(12, previous, 0)?;
            self.emit(1, 0, 0)?;
        }
        Ok(())
    }
    // False permits QMP only before the guest receiver becomes available (boot/older images).
    pub fn send(&mut self, mask: u8, x: u16, y: u16) -> Result<bool> {
        if !self.touches.0.is_empty() {
            return Ok(true);
        }
        let now = Instant::now();
        let pressed = if mask & 1 != 0 {
            1
        } else if mask & 4 != 0 {
            2
        } else {
            0
        };
        if now >= self.next_query || (self.socket.is_some() && self.held == 0 && pressed != 0) {
            let previous = self.map.logical;
            self.next_query = now + Duration::from_millis(350);
            if let Err(err) = self.refresh() {
                self.socket = None;
                if previous != (0, 0) {
                    return Err(err);
                }
                self.next_query = now + Duration::from_secs(1);
                return Ok(false);
            }
            if previous != (0, 0) && previous != self.map.logical && self.held != 0 {
                self.emit(3, 0, 0)?;
                self.held = 0;
                self.outside = pressed != 0;
            }
        }
        if self.socket.is_none() {
            return Ok(false);
        }
        if self.outside {
            if pressed == 0 {
                self.outside = false;
            }
            return Ok(true);
        }
        let Some(point) = self.map.project(x, y, self.held != 0) else {
            // A press in a black bar cannot become a drag into the desktop.
            self.outside = pressed != 0;
            return Ok(true);
        };
        self.last = point;
        if pressed != self.held {
            self.release()?;
            if pressed != 0 {
                self.held = pressed;
                self.emit(0, 0, 0)?;
                self.emit(11, pressed, 0)?;
            }
        } else if mask & 24 != 0 {
            self.emit(8, 0, if mask & 8 != 0 { 1 } else { -1 })?;
        } else {
            self.emit(if pressed == 0 { 7 } else { 2 }, 0, 0)?;
        }
        Ok(true)
    }
}
impl Drop for AndroidPointer {
    fn drop(&mut self) {
        let _ = self.touch(190, 0, 0);
        let _ = self.release();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn touch_indices_stay_stable_and_cancel() {
        let mut t = Touches::default();
        let size = (720, 1280);
        assert_eq!(
            t.packet(147, 0, MAX, size).unwrap(),
            [126, 0, 0, 1, 3, 0, 0, 4, 255]
        );
        assert!(t.packet(147, 0, 0, size).is_none());
        assert_eq!(&t.packet(145, MAX, 0, size).unwrap()[..4], &[126, 1, 5, 2]);
        assert_eq!(
            &t.packet(163, 16384, 16384, size).unwrap()[..9],
            &[126, 0, 2, 2, 3, 1, 104, 2, 128]
        );
        assert_eq!(&t.packet(179, 0, 0, size).unwrap()[..4], &[126, 0, 6, 2]);
        assert_eq!(&t.packet(177, 0, 0, size).unwrap()[..5], &[126, 0, 1, 1, 1]);
        assert!(t.packet(177, 0, 0, size).is_none());
        for n in 0..10 {
            assert!(t.packet(144 + n, MAX, MAX, size).is_some());
        }
        assert_eq!(&t.packet(190, 0, 0, size).unwrap()[..4], &[126, 0, 3, 10]);
        assert!(t.0.is_empty());
        assert!(t.packet(190, 0, 0, size).is_none());
    }
    #[test]
    fn both_axes_and_black_bars() {
        let norm = |pos: f64, full: f64| (pos * 32767. / full).round() as u16;
        let phone = Mapping {
            frame: (1280, 800),
            logical: (720, 1280),
        };
        assert_eq!(phone.project(0, 0, false), None);
        assert_eq!(phone.project(MAX, MAX, false), None);
        assert_eq!(phone.project(0, 0, true), Some((0, 0)));
        assert_eq!(phone.project(MAX, MAX, true), Some((719, 1279)));
        assert_eq!(
            phone.project(norm(640., 1280.), norm(400., 800.), false),
            Some((360, 640))
        );
        let wide = Mapping {
            frame: (1280, 800),
            logical: (1600, 900),
        };
        assert_eq!(wide.project(16384, 0, false), None);
        assert_eq!(wide.project(16384, MAX, false), None);
        assert_eq!(wide.project(16384, 16384, false), Some((800, 450)));
    }
    #[test]
    fn uniform_and_demand_frames() {
        for logical in [
            (720, 1280),
            (1600, 900),
            (1280, 800),
            (1080, 1920),
            (1920, 1080),
            (2560, 1440),
            (2560, 1600),
            (3840, 2160),
        ] {
            let m = Mapping {
                frame: logical,
                logical,
            };
            assert_eq!(m.project(0, 0, false), Some((0, 0)));
            assert_eq!(
                m.project(MAX, MAX, false),
                Some((logical.0 - 1, logical.1 - 1))
            );
        }
        let compact = Mapping {
            frame: (960, 600),
            logical: (720, 1280),
        };
        let (x, y) = compact.project(16384, 16384, false).unwrap();
        assert!(x.abs_diff(360) <= 2 && y.abs_diff(640) <= 1);
    }
}
