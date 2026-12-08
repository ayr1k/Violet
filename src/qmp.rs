use super::*;
use std::{
    io::{BufRead, BufReader, Read},
    net::TcpStream,
    os::windows::io::FromRawSocket,
    sync::OnceLock,
    time::Duration,
};
use windows_sys::Win32::Networking::WinSock::*;

pub fn path(id: &str) -> Result<PathBuf> {
    let id = Uuid::parse_str(id)?;
    let p = std::env::temp_dir().join(format!("vi-{}.sock", id.simple()));
    ensure!(
        p.is_absolute() && p.to_string_lossy().len() < 108,
        "use a shorter absolute TEMP path for QMP"
    );
    Ok(p)
}
pub fn display(id: &str) -> Result<PathBuf> {
    Ok(path(id)?.with_extension("rfb"))
}
pub struct Monitor(BufReader<TcpStream>);
impl Monitor {
    pub fn connect_local(p: PathBuf) -> Result<TcpStream> {
        static INIT: OnceLock<i32> = OnceLock::new();
        let rc = INIT.get_or_init(|| unsafe { WSAStartup(0x202, &mut WSADATA::default()) });
        ensure!(*rc == 0, "Winsock startup failed: {rc}");
        let mut addr = SOCKADDR_UN {
            sun_family: AF_UNIX,
            ..Default::default()
        };
        for (dst, src) in addr.sun_path.iter_mut().zip(p.to_string_lossy().bytes()) {
            *dst = src as i8;
        }
        // Winsock streams support the same send/recv and close operations on AF_UNIX.
        let stream = unsafe {
            let s = socket(AF_UNIX as i32, SOCK_STREAM, 0);
            ensure!(s != INVALID_SOCKET, "socket error {}", WSAGetLastError());
            let stream = TcpStream::from_raw_socket(s as _);
            if connect(
                s,
                (&addr as *const SOCKADDR_UN).cast(),
                size_of::<SOCKADDR_UN>() as i32,
            ) != 0
            {
                bail!("QMP connect failed: {}", WSAGetLastError());
            }
            stream
        };
        Ok(stream)
    }
    pub fn open(id: &str) -> Result<Self> {
        Self::open_at(id, path(id)?)
    }
    pub fn open_at(id: &str, socket: PathBuf) -> Result<Self> {
        let stream = Self::connect_local(socket)?;
        stream.set_read_timeout(Some(Duration::from_secs(3)))?;
        stream.set_write_timeout(Some(Duration::from_secs(3)))?;
        let mut m = Self(BufReader::new(stream));
        ensure!(m.read()?["QMP"].is_object(), "unexpected monitor greeting");
        m.call("qmp_capabilities", json!({}))?;
        let reply = m.call("query-uuid", json!({}))?;
        ensure!(reply["UUID"] == id, "monitor identity mismatch");
        Ok(m)
    }
    pub fn wait_event(&mut self) -> Result<Value> {
        self.0.get_mut().set_read_timeout(None)?;
        self.read()
    }
    fn read(&mut self) -> Result<Value> {
        let mut line = Vec::new();
        (&mut self.0).take(65536).read_until(b'\n', &mut line)?;
        ensure!(
            line.last() == Some(&b'\n'),
            "closed or oversized QMP response"
        );
        Ok(serde_json::from_slice(&line)?)
    }
    pub fn call(&mut self, cmd: &str, args: Value) -> Result<Value> {
        writeln!(
            self.0.get_mut(),
            "{}",
            json!({"execute":cmd,"arguments":args,"id":1})
        )?;
        for _ in 0..64 {
            let r = self.read()?;
            if r["id"] != 1 {
                continue;
            }
            ensure!(r.get("return").is_some(), "{cmd}: {}", r["error"]);
            return Ok(r["return"].clone());
        }
        bail!("too many QMP events")
    }
}
