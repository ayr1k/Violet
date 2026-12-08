#![windows_subsystem = "windows"]
use serde_json::{Value, json};
use std::{fs, sync::mpsc, time::Duration};
use tao::{
    dpi::LogicalSize,
    event::{Event, WindowEvent},
    event_loop::{ControlFlow, EventLoopBuilder},
    window::WindowBuilder,
};
use violet::Store;
use wry::{WebContext, WebViewBuilder};
fn main() {
    if let Err(e) = run() {
        let msg = format!("Violet failed to start: {e:#}");
        if let Ok(s) = Store::local() {
            let _ = fs::write(s.root.join("logs/desktop-error.log"), &msg);
        }
        if !std::env::args().any(|v| v == "--ui-check") {
            let text = msg.encode_utf16().chain([0]).collect::<Vec<_>>();
            unsafe {
                windows_sys::Win32::UI::WindowsAndMessaging::MessageBoxW(
                    std::ptr::null_mut(),
                    text.as_ptr(),
                    windows_sys::core::w!("Violet"),
                    16,
                );
            }
        }
        std::process::exit(1)
    }
}
fn run() -> anyhow::Result<()> {
    let check = std::env::args().any(|v| v == "--ui-check");
    let store = Store::local()?;
    let report = store.root.join("logs/ui-check.json");
    let mut web = WebContext::new(Some(store.root.join("webview")));
    let events = EventLoopBuilder::<Value>::with_user_event().build();
    let window = WindowBuilder::new()
        .with_title("Violet  ·  虚拟机管理器")
        .with_visible(!check)
        .with_inner_size(LogicalSize::new(1110., 740.))
        .with_min_inner_size(LogicalSize::new(850., 580.))
        .build(&events)?;
    let (tx, rx) = mpsc::channel::<String>();
    let proxy = events.create_proxy();
    std::thread::spawn(move || {
        for raw in rx {
            let Ok(v) = serde_json::from_str::<Value>(&raw) else {
                continue;
            };
            let op = v["op"].as_str().unwrap_or("");
            if check && op == "ui_check" {
                let _ = proxy.send_event(json!({"check":v["args"]}));
                continue;
            }
            let result = if op == "guest_exec" {
                Err(anyhow::anyhow!("disabled in desktop"))
            } else {
                store.call(op, v["args"].clone())
            };
            let data = match result {
                Ok(data) => json!({"seq":v["seq"],"data":data}),
                Err(e) => json!({"seq":v["seq"],"error":format!("{e:#}")}),
            };
            if proxy.send_event(data).is_err() {
                break;
            }
        }
    });
    let mut html = include_str!("../ui/index.html")
        .replace("/*STYLE*/", include_str!("../ui/style.css"))
        .replace("/*APP*/", include_str!("../ui/app.js"));
    if check {
        html = html.replace("/*CHECK*/", include_str!("../ui/check.js"));
        let log = report.clone();
        std::thread::spawn(move || {
            std::thread::sleep(Duration::from_secs(15));
            let _ = fs::write(&log, r#"{"error":"webview timeout"}"#);
            std::process::exit(2);
        });
    }
    if check {
        fs::write(report.with_extension("stage"), "creating webview")?;
    }
    let view = WebViewBuilder::new_with_web_context(&mut web)
        .with_html(html)
        .with_navigation_handler(|u| u == "about:blank" || u == "about:blank/")
        .with_new_window_req_handler(|_, _| wry::NewWindowResponse::Deny)
        .with_devtools(false)
        .with_ipc_handler(move |req| {
            if req.body().len() <= 65536 {
                let _ = tx.send(req.into_body());
            }
        })
        .build(&window)?;
    if check {
        fs::write(report.with_extension("stage"), "loaded webview")?;
    }
    events.run(move |e, _, flow| {
        *flow = ControlFlow::Wait;
        match e {
            Event::WindowEvent {
                event: WindowEvent::CloseRequested,
                ..
            } => *flow = ControlFlow::Exit,
            Event::UserEvent(data) if check && data.get("check").is_some() => {
                let _ = fs::write(&report, data["check"].to_string());
                *flow = ControlFlow::ExitWithCode(if data["check"]["ok"] == true { 0 } else { 1 });
            }
            Event::UserEvent(data) => {
                let _ = view.evaluate_script(&format!("window.reply({data})"));
            }
            _ => {}
        }
    })
}
