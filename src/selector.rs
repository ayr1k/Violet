//! Matching runs on the host. Selector text is never interpolated into shell commands.
use super::*;
use quick_xml::{Reader, events::Event};
use std::time::{Duration, Instant};

fn bounds(s: &str) -> Option<[u32; 4]> {
    let (a, b) = s.strip_prefix('[')?.strip_suffix(']')?.split_once("][")?;
    let (x, y) = a.split_once(',')?;
    let (r, d) = b.split_once(',')?;
    let v: [u32; 4] = [
        x.parse().ok()?,
        y.parse().ok()?,
        r.parse().ok()?,
        d.parse().ok()?,
    ];
    (v[0] < v[2] && v[1] < v[3] && v[2] <= 16384 && v[3] <= 16384).then_some(v)
}
const FIELDS: [(&str, &str); 4] = [
    ("text", "text"),
    ("resource", "resource-id"),
    ("description", "content-desc"),
    ("package", "package"),
];
fn validate(a: &Value) -> Result<()> {
    ensure!(
        FIELDS[..3].iter().any(|(k, _)| a.get(*k).is_some()),
        "provide text, resource or description"
    );
    for (k, _) in FIELDS {
        if let Some(s) = a.get(k) {
            ensure!(
                s.as_str().is_some_and(|s| !s.is_empty() && s.len() <= 1024),
                "invalid {k}"
            );
        }
    }
    Ok(())
}
fn matches(xml: &str, a: &Value) -> Result<Vec<Value>> {
    let mut reader = Reader::from_str(xml);
    let mut out = Vec::new();
    let mut depth = 0usize;
    let mut root = false;
    loop {
        let ev = reader.read_event()?;
        if matches!(ev, Event::Start(_)) {
            depth += 1;
            ensure!(depth <= 256, "UI tree too deep");
        }
        match ev {
            Event::Start(ref e) if depth == 1 => {
                ensure!(
                    !root && e.name().as_ref() == "hierarchy",
                    "invalid hierarchy"
                );
                root = true;
            }
            Event::Start(e) | Event::Empty(e) if e.name().as_ref() == "node" => {
                ensure!(root && depth > 0, "invalid node");
                let mut map = BTreeMap::new();
                for attr in e.attributes() {
                    let attr = attr?;
                    let key = attr.key.into_inner();
                    map.insert(
                        key,
                        attr.normalized_value(quick_xml::XmlVersion::Explicit1_0)?
                            .into_owned(),
                    );
                }
                let get = |k: &str| map.get(k).map(String::as_str).unwrap_or("");
                if get("password") == "true"
                    || FIELDS
                        .iter()
                        .any(|(k, attr)| a.get(*k).is_some_and(|query| query != get(attr)))
                {
                    continue;
                }
                let Some([x, y, r, d]) = bounds(get("bounds")) else {
                    continue;
                };
                ensure!(out.len() < 256, "too many matches, narrow your selector");
                out.push(json!({"text":get("text"),"description":get("content-desc"),"resource":get("resource-id"),
                    "package":get("package"),"class":get("class"),"enabled":get("enabled")=="true",
                    "clickable":get("clickable")=="true","bounds":[x,y,r,d],"x":(x+r)/2,"y":(y+d)/2}));
            }
            Event::End(_) => depth = depth.checked_sub(1).context("unbalanced XML")?,
            Event::DocType(_) => bail!("unexpected XML document type"),
            Event::Eof => break,
            _ => {}
        }
    }
    ensure!(root && depth == 0, "incomplete Android UI tree");
    Ok(out)
}
fn target<'a>(nodes: &'a [Value], a: &Value) -> Result<&'a Value> {
    ensure!(!nodes.is_empty(), "no visible match");
    ensure!(
        nodes.len() == 1 || a.get("index").is_some(),
        "{} matches; refine selector or supply zero-based index",
        nodes.len()
    );
    let node = nodes
        .get(number(a, "index", 0)? as usize)
        .context("match index out of range")?;
    ensure!(node["enabled"] == true, "target disabled");
    Ok(node)
}
pub fn run(store: &Store, i: &Instance, op: &str, a: &Value) -> Result<Value> {
    validate(a)?;
    ensure!(!i.run.as_ref().is_some_and(|r| r.paused), "instance paused");
    let secs = number(a, "timeout", if op == "android_wait_for" { 15 } else { 0 })?;
    ensure!(secs <= 120, "timeout must be 0..120 s");
    let end = Instant::now() + Duration::from_secs(secs);
    loop {
        let tree = match android::command(store, i, "android_ui", a) {
            Err(_) if Instant::now() < end && !i.run.as_ref().is_some_and(|r| r.paused) => {
                engine::verified_monitor_id(i)?;
                std::thread::sleep(Duration::from_millis(350));
                continue;
            }
            result => result?,
        };
        let found = matches(string(&tree, "xml")?, a)?;
        if op == "android_find" || !found.is_empty() {
            if op == "android_click" {
                let node = target(&found, a)?;
                let cmd = format!("input tap {} {}", node["x"], node["y"]);
                let r = agent::exec(i, &cmd)?;
                ensure!(r["code"] == 0, "Android rejected tap");
                return Ok(json!({"tapped":node}));
            }
            return Ok(json!({"count":found.len(),"matches":found}));
        }
        ensure!(Instant::now() < end, "no visible match within timeout");
        std::thread::sleep(Duration::from_millis(300));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const XML: &str = r#"<hierarchy><node text="中文 &amp; hi" resource-id="a:id/b" package="a" enabled="true" bounds="[3,4][13,20]"><node text="中文 &amp; hi" enabled="false" bounds="[1,2][4,6]"/><node text="secret" password="true" bounds="[0,0][10,10]"/></node></hierarchy>"#;
    #[test]
    fn entity_and_scope() {
        let n = matches(
            XML,
            &json!({"text":"中文 & hi","resource":"a:id/b","package":"a"}),
        )
        .unwrap();
        assert_eq!(n.len(), 1);
        assert_eq!(n[0]["x"], 8);
        assert_eq!(n[0]["y"], 12);
        assert!(matches(XML, &json!({"text":"secret"})).unwrap().is_empty());
    }
    #[test]
    fn reject_ambiguous_or_disabled() {
        let n = matches(XML, &json!({"text":"中文 & hi"})).unwrap();
        assert!(target(&n, &json!({})).is_err());
        assert!(target(&n, &json!({"index":1})).is_err());
        assert!(target(&n, &json!({"index":0})).is_ok());
        assert!(target(&n, &json!({"index":3})).is_err());
    }
    #[test]
    fn malformed_and_empty() {
        assert!(validate(&json!({"package":"a"})).is_err());
        assert!(matches("<hierarchy><node/>", &json!({})).is_err());
        for s in [
            "[0,0][0,4]",
            "[-1,0][3,5]",
            "[3,4][1,2]",
            "[1,2][99999,10]",
            "1,2,3,4",
        ] {
            assert!(bounds(s).is_none())
        }
    }
}
