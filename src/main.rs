use anyhow::{Context, Result, ensure};
use serde_json::{Value, json};
use violet::{Store, protocol};
// PowerShell and the WPF bridge pass inheritable pipes to this process.
// A long-lived VM must not keep their read-to-EOF callers blocked until shutdown.
fn detach_parent_pipes() {
    use windows_sys::Win32::{
        Foundation::{HANDLE_FLAG_INHERIT, INVALID_HANDLE_VALUE, SetHandleInformation},
        System::Console::*,
    };
    for which in [STD_INPUT_HANDLE, STD_OUTPUT_HANDLE, STD_ERROR_HANDLE] {
        unsafe {
            let h = GetStdHandle(which);
            if !h.is_null() && h != INVALID_HANDLE_VALUE {
                SetHandleInformation(h, HANDLE_FLAG_INHERIT, 0);
            }
        }
    }
}
fn main() {
    detach_parent_pipes();
    if let Err(e) = run() {
        eprintln!("{}", json!({"error":format!("{e:#}")}));
        std::process::exit(1)
    }
}
fn run() -> Result<()> {
    let mut args = std::env::args().skip(1);
    let op = args.next().unwrap_or_else(|| "help".into());
    if matches!(op.as_str(), "help" | "--help" | "-h") {
        println!(
            "Violet {} | violet <tool> [--field value ...] | violet mcp | violet ai-mcp\nUse --json-stdin for a single JSON object. All results are JSON.",
            env!("CARGO_PKG_VERSION")
        );
        for t in protocol::tools() {
            println!(
                "  {:18} {}",
                t["name"].as_str().unwrap(),
                t["description"].as_str().unwrap()
            )
        }
        return Ok(());
    }
    if op == "schema" {
        println!("{}", json!(protocol::tools()));
        return Ok(());
    }
    if op == "fetch-media" {
        let id = args.next().context("fetch-media <catalog id>")?;
        ensure!(args.next().is_none(), "one catalog id expected");
        return violet::download::fetch(&id);
    }
    if op == "ai-worker" {
        let id = args.next().context("missing task ID")?;
        ensure!(args.next().is_none(), "one task ID expected");
        return violet::run_ai_worker(&id);
    }
    if op == "watch-boot" {
        let name = args.next().context("missing name")?;
        let birth = args.next().context("missing birth")?;
        return Store::local()?.watch_install(&name, &birth);
    }
    if op == "pointer" {
        return Store::local()?.pointer(&args.next().context("pointer <name>")?);
    }
    if op == "compositor" {
        return Store::local()?.display_stream(&args.next().context("compositor <name>")?, true);
    }
    if op == "viewer" {
        return Store::local()?.viewer(&args.next().context("viewer <name>")?);
    }
    if op == "mcp" {
        return protocol::serve(&Store::local()?);
    }
    if op == "ai-mcp" {
        return protocol::serve_ai(&Store::local()?);
    }
    let mut data = json!({});
    while let Some(k) = args.next() {
        if k == "--json-stdin" {
            ensure!(
                data == json!({}) && args.next().is_none(),
                "--json-stdin must be the only argument"
            );
            data = serde_json::from_reader(std::io::stdin().lock())?;
            break;
        }
        let field = k
            .strip_prefix("--")
            .context("expected --field")?
            .replace('-', "_");
        if op == "apk_install_set" && field == "file" {
            if data["files"].is_null() {
                data["files"] = json!([]);
            }
            data["files"]
                .as_array_mut()
                .context("expected files")?
                .push(Value::String(args.next().context("missing file")?));
            continue;
        }
        ensure!(data.get(&field).is_none(), "duplicate option {field}");
        let val = args.next().context("missing value")?;
        data[&field] = if matches!(
            field.as_str(),
            "x" | "y"
                | "end_x"
                | "end_y"
                | "duration_ms"
                | "cursor"
                | "index"
                | "timeout"
                | "cpu"
                | "memory_mib"
                | "installed_gib"
                | "data_gib"
                | "minimum_gib"
                | "size_gib"
                | "offset"
                | "limit"
        ) {
            Value::from(val.parse::<u64>()?)
        } else {
            Value::String(val)
        };
    }
    let result = if op == "host_probe" {
        Store::host_probe(&data)?
    } else {
        Store::local()?.call(&op, data)?
    };
    println!("{result}");
    Ok(())
}
