use super::*;
pub fn parse(s: &str) -> Result<BTreeMap<u16, u16>> {
    let mut ports = BTreeMap::new();
    if s.is_empty() {
        return Ok(ports);
    }
    ensure!(s.len() <= 256, "mapping too long");
    for spec in s.split(',') {
        let (h, g) = spec
            .trim()
            .split_once(':')
            .context("expected host:guest TCP ports")?;
        ensure!(
            [h, g].iter().all(|x| x.bytes().all(|c| c.is_ascii_digit())),
            "numeric ports required"
        );
        let (host, guest) = (h.parse::<u16>()?, g.parse::<u16>()?);
        ensure!(
            host >= 1024 && guest != 0,
            "host 1024..65535, guest 1..65535"
        );
        ensure!(ports.insert(host, guest).is_none(), "duplicate host port");
        ensure!(ports.len() <= 16, "at most 16 port mappings");
    }
    Ok(ports)
}
pub fn nic(s: &str) -> Result<String> {
    let mut arg = String::from("user,model=virtio-net-pci,ipv6=off");
    for (h, g) in parse(s)? {
        arg.push_str(&format!(",hostfwd=tcp:127.0.0.1:{h}-:{g}"))
    }
    Ok(arg)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn ports_cannot_change_nic_options() {
        for bad in [
            "22:1",
            "1024:0",
            "1024:65536",
            "65536:22",
            "1024:2,1024:3",
            "2048:80,hostfwd=tcp::1-:2",
            "0.0.0.0:2048:80",
            "1024:3,",
            "10 24:80",
        ] {
            assert!(parse(bad).is_err(), "{bad}");
        }
        assert!(
            nic("18080:80, 18081:443")
                .unwrap()
                .ends_with("hostfwd=tcp:127.0.0.1:18080-:80,hostfwd=tcp:127.0.0.1:18081-:443")
        );
    }
}
