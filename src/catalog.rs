use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use std::time::{Duration, Instant};
pub fn valid(pkg: &str) -> bool {
    !pkg.is_empty()
        && pkg.len() <= 220
        && pkg
            .bytes()
            .all(|c| c.is_ascii_alphanumeric() || b"._".contains(&c))
}

// Labels and icons are optional. A broken theme or disappearing package cannot
// prevent the rest of the launcher from working. Never use a label as a path.
pub fn enrich(i: &Instance, apps: &mut [Value], icons: bool) {
    let dex = format!("/data/local/tmp/violet-{}.dex", uid());
    let helper = include_str!("catalog-helper.b64").trim();
    let limit = apps.len().min(256);
    for group in apps[..limit].chunks_mut(16) {
        let packages = group
            .iter()
            .filter_map(|x| x["package"].as_str())
            .filter(|p| valid(p))
            .collect::<Vec<_>>()
            .join(" ");
        if packages.is_empty() {
            continue;
        }
        let cmd = format!(
            "umask 077; trap 'rm -f {dex}' EXIT; printf %s '{helper}' | base64 -d > {dex} && chmod 400 {dex} && CLASSPATH={dex} timeout 12 app_process /system/bin org.violet.Catalog {packages}"
        );
        let Ok(r) = agent::exec(i, &cmd) else { break };
        let mut lines = r["stdout"].as_str().unwrap_or_default().lines();
        while let (Some(pkg), Some(label), Some(icon)) = (lines.next(), lines.next(), lines.next())
        {
            let Some(app) = group.iter_mut().find(|x| x["package"] == pkg) else {
                continue;
            };
            if label.len() <= 1024
                && let Ok(bytes) = STANDARD.decode(label)
                && let Ok(text) = String::from_utf8(bytes)
            {
                let t: String = text
                    .chars()
                    .filter(|c| {
                        !c.is_control()
                            && !matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
                    })
                    .take(96)
                    .collect();
                if !t.trim().is_empty() {
                    app["label"] = json!(t.trim())
                }
            }
            if icons
                && icon.len() <= 32768
                && let Ok(png) = STANDARD.decode(icon)
                && png.starts_with(b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR\0\0\0H\0\0\0H")
            {
                app["icon_png"] = json!(icon);
            }
        }
    }
}
pub(super) fn component(text: &str) -> Option<(&str, &str)> {
    text.lines()
        .filter(|l| l.contains("ResumedActivity") || l.contains("mCurrentFocus"))
        .flat_map(str::split_whitespace)
        .filter_map(|x| x.trim_end_matches('}').split_once('/'))
        .find(|(p, a)| valid(p) && !a.is_empty() && a.len() <= 512)
}
pub fn foreground(i: &Instance, target: Option<&str>, timeout: u64) -> Result<Value> {
    ensure!(timeout <= 120, "expected timeout in seconds, maximum 120");
    let start = Instant::now();
    loop {
        let r = agent::exec(
            i,
            "dumpsys activity activities | grep ResumedActivity | head -4; dumpsys window windows | grep mCurrentFocus | head -1",
        )?;
        let active = component(string(&r, "stdout")?);
        let package = active.map(|x| x.0);
        if target.is_none() || target == package {
            return Ok(
                json!({"package":package,"activity":active.map(|x|x.1),"elapsed_ms":start.elapsed().as_millis()}),
            );
        }
        ensure!(
            start.elapsed() < Duration::from_secs(timeout),
            "foreground timeout, observed {}",
            package.unwrap_or("none")
        );
        std::thread::sleep(Duration::from_millis(350));
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn resumed_activity() {
        assert_eq!(
            component(" mResumedActivity: ActivityRecord{bb4 u0 org.app/.Main t42}"),
            Some(("org.app", ".Main"))
        );
        assert_eq!(
            component("mCurrentFocus=Window{25a u0 android/com.android.Chooser}"),
            Some(("android", "com.android.Chooser"))
        );
        assert_eq!(component("no ActivityRecord"), None);
        assert!(!valid("x.y;reboot"));
        assert!(!valid("-test"));
        assert!(!valid("a b"));
    }
}
