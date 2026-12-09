use serde_json::{Value, json};
use std::{
    fs::{self, OpenOptions},
    io::{Seek, SeekFrom, Write},
    process::{Command, Stdio},
};
use uuid::Uuid;
use violet::{Store, protocol};
struct Temp(Store);
impl Temp {
    fn new() -> Self {
        Self(
            Store::open(std::env::temp_dir().join(format!("violet-test-{}", Uuid::new_v4())))
                .unwrap(),
        )
    }
    fn run(&self, k: &str, a: Value) -> Value {
        self.0.call(k, a).unwrap()
    }
    fn list(&self) -> Value {
        self.run("inventory", json!({}))
    }
    fn linux(&self, name: &str) {
        self.run(
            "instance_create",
            json!({"kind":"linux","name":name,"installed_gib":9}),
        );
    }
    fn volume(&self, k: &str) {
        self.run(
            "volume_create",
            json!({"volume":"work","kind":k,"size_gib":500}),
        );
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0.root);
    }
}
#[test]
fn host_probe_never_creates_an_instance_home() {
    let d = Temp::new();
    let home = d.0.root.join("unused");
    let result = Command::new(env!("CARGO_BIN_EXE_violet"))
        .env("VIOLET_HOME", &home)
        .arg("host_probe")
        .output()
        .unwrap();
    assert!(!home.exists());
    if result.status.success() {
        let reply: Value = serde_json::from_slice(&result.stdout).unwrap();
        assert_eq!(
            reply,
            json!({"ax":"0x5649","exit":"HLT","vcpus":1,"ram_bytes":4096})
        );
    } else {
        // Hyper-V may be unavailable on a build worker.
        let reply: Value = serde_json::from_slice(&result.stderr).unwrap();
        let reason = reply["error"].as_str().unwrap();
        assert!(
            reason.contains("Hypervisor Platform") || reason.contains("HRESULT"),
            "{reason}"
        );
    }
}

#[test]
fn host_probe_validates_options_even_with_an_invalid_home() {
    let d = Temp::new();
    let file = d.0.root.join("file");
    fs::write(&file, b"unchanged").unwrap();
    let result = Command::new(env!("CARGO_BIN_EXE_violet"))
        .env("VIOLET_HOME", &file)
        .args(["host_probe", "--name", "unexpected"])
        .output()
        .unwrap();
    assert!(!result.status.success());
    let reply: Value = serde_json::from_slice(&result.stderr).unwrap();
    assert_eq!(reply["error"], "unknown field name");
    assert_eq!(fs::read(file).unwrap(), b"unchanged");
}

#[test]
fn linux_has_one_sparse_system_disk() {
    let d = Temp::new();
    d.linux("Demo");
    let state = d.list();
    assert_eq!(state["volumes"].as_object().unwrap().len(), 1);
    assert_eq!(state["volumes"]["demo-os"]["size_gib"], 14);
    assert_eq!(state["volumes"]["demo-os"]["allocated_bytes"], 0);
    d.run(
        "instance_create",
        json!({"kind":"linux","name":"b","installed_gib":4,"minimum_gib":25}),
    );
    assert_eq!(d.list()["volumes"]["b-os"]["size_gib"], 25);
    assert!(
        d.0.call("instance_create", json!({"kind":"linux","name":"demo"}))
            .is_err()
    );
}
#[test]
fn shared_multi_reader_writer_exclusion() {
    let d = Temp::new();
    d.linux("one");
    d.linux("two");
    d.volume("shared");
    let a = json!({"name":"one","volume":"work"});
    let b = json!({"name":"two","volume":"work"});
    d.run("volume_attach", a.clone());
    d.run("volume_attach", b.clone());
    assert_eq!(
        d.list()["volumes"]["work"]["attachments"],
        json!({"one":"ro","two":"ro"})
    );
    d.run("volume_detach", b.clone());
    let w = json!({"name":"two","volume":"work","mode":"rw"});
    assert!(d.0.call("volume_attach", w.clone()).is_err());
    d.run("volume_detach", a.clone());
    d.run("volume_attach", w);
    assert!(d.0.call("volume_attach", a).is_err());
    assert!(
        d.0.call("volume_remove", json!({"volume":"work","confirm":"work"}))
            .is_err()
    );
}
#[test]
fn private_moves_and_survives_removal() {
    let d = Temp::new();
    d.linux("a");
    d.linux("b");
    d.volume("data");
    d.run("volume_attach", json!({"name":"a","volume":"work"}));
    assert!(
        d.0.call(
            "volume_attach",
            json!({"name":"b","volume":"work","mode":"ro"})
        )
        .is_err()
    );
    assert!(
        d.0.call("instance_remove", json!({"name":"a","confirm":"b"}))
            .is_err()
    );
    d.run("instance_remove", json!({"name":"a","confirm":"a"}));
    assert!(d.list()["volumes"].get("a-os").is_none());
    d.run("volume_attach", json!({"name":"b","volume":"work"}));
    assert_eq!(d.list()["instances"]["b"]["disks"]["work"], "rw");
}
#[test]
fn sparse_growth_preserves_bytes() {
    let d = Temp::new();
    d.volume("data");
    let path = fs::read_dir(d.0.root.join("disks"))
        .unwrap()
        .next()
        .unwrap()
        .unwrap()
        .path();
    let mut f = OpenOptions::new().write(true).open(&path).unwrap();
    f.seek(SeekFrom::Start(1 << 30)).unwrap();
    f.write_all(b"violet").unwrap();
    f.sync_all().unwrap();
    drop(f);
    d.run("volume_grow", json!({"volume":"work","size_gib":650}));
    assert_eq!(fs::metadata(&path).unwrap().len(), 650u64 << 30);
    let mut f = fs::File::open(&path).unwrap();
    f.seek(SeekFrom::Start(1 << 30)).unwrap();
    let mut buf = [0; 6];
    std::io::Read::read_exact(&mut f, &mut buf).unwrap();
    assert_eq!(&buf, b"violet");
    let used = d.list()["volumes"]["work"]["allocated_bytes"]
        .as_u64()
        .unwrap();
    assert!(used > 0 && used < 4 * 1024 * 1024);
    assert!(
        d.0.call("volume_grow", json!({"volume":"work","size_gib":1}))
            .is_err()
    );
}
#[test]
fn rejects_bad_inputs_before_mutation() {
    let d = Temp::new();
    for a in [
        json!({"name":"../x","kind":"linux"}),
        json!({"name":"a","kind":"linux","iso":"../bad.iso"}),
        json!({"name":"a","kind":"linux","iso":"x,if=ide.iso"}),
        json!({"name":"a","kind":"linux","cpu":0}),
        json!({"name":"a","kind":"linux","installed_gib":u64::MAX}),
        json!({"name":"a","kind":"android","avd":"-bad"}),
        json!({"name":"a","kind":"linux","cpus":8}),
    ] {
        assert!(d.0.call("instance_create", a).is_err());
    }
    assert!(d.list()["instances"].as_object().unwrap().is_empty());
    assert_eq!(fs::read_dir(d.0.root.join("disks")).unwrap().count(), 0)
}
#[test]
fn android_does_not_share_avd_or_raw_block_disks() {
    let d = Temp::new();
    d.volume("shared");
    d.run(
        "instance_create",
        json!({"kind":"android","name":"pixel","avd":"Pixel_API_35"}),
    );
    assert!(
        d.0.call(
            "instance_create",
            json!({"kind":"android","name":"second","avd":"pixel_api_35"})
        )
        .is_err()
    );
    assert!(
        d.0.call("volume_attach", json!({"name":"pixel","volume":"work"}))
            .is_err()
    );
    let p = d.run("instance_plan", json!({"name":"pixel"}));
    assert_eq!(p["args"][1], "Pixel_API_35");
}
#[test]
fn plan_orders_disks_and_reports_missing_iso() {
    let d = Temp::new();
    d.linux("z");
    d.volume("shared");
    d.run("volume_attach", json!({"name":"z","volume":"work"}));
    d.run("instance_media", json!({"name":"z","iso":"test os.iso"}));
    let plan = d.run("instance_plan", json!({"name":"z"}));
    let disks = plan["args"]
        .as_array()
        .unwrap()
        .iter()
        .filter_map(|v| v.as_str().filter(|s| s.starts_with("file=")))
        .collect::<Vec<_>>();
    assert!(disks[0].contains("readonly=off") && disks[1].contains("readonly=on"));
    assert!(
        plan["missing"]
            .as_array()
            .unwrap()
            .contains(&json!("ISO test os.iso"))
    );
    assert!(d.0.call("instance_start", json!({"name":"z"})).is_err());
    assert!(d.list()["instances"]["z"]["run"].is_null());
}
#[test]
fn concurrent_writers_do_not_lose_updates() {
    let d = Temp::new();
    std::thread::scope(|s| {
        for j in 0..12 {
            let db = &d;
            s.spawn(move || {
                db.linux(&format!("machine{j}"));
            });
        }
    });
    assert_eq!(d.list()["instances"].as_object().unwrap().len(), 12)
}
#[test]
fn corrupted_state_is_not_overwritten() {
    let d = Temp::new();
    let path = d.0.root.join("state.json");
    fs::write(&path, b"invalid").unwrap();
    assert!(
        d.0.call(
            "volume_create",
            json!({"volume":"disk","kind":"data","size_gib":10})
        )
        .is_err()
    );
    assert_eq!(fs::read(&path).unwrap(), b"invalid")
}
#[test]
fn mcp_denies_removal() {
    let d = Temp::new();
    d.linux("dev");
    let r=protocol::request(&d.0,json!({"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"instance_remove","arguments":{"name":"dev","confirm":"dev"}}})).unwrap();
    assert_eq!(r["error"]["code"], -32602);
    assert!(d.list()["instances"]["dev"].is_object())
}
#[test]
fn real_stdio_handshake_and_cross_process_persistence() {
    let d = Temp::new();
    let mut child = Command::new(env!("CARGO_BIN_EXE_violet"))
        .arg("mcp")
        .env("VIOLET_HOME", &d.0.root)
        .env_remove("VIOLET_EXEC")
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()
        .unwrap();
    let mut stdin = child.stdin.take().unwrap();
    writeln!(stdin, "bad json").unwrap();
    for req in [
        json!({"jsonrpc":"2.0","method":"initialize","id":1,"params":{"protocolVersion":"2025-06-18"}}),
        json!({"jsonrpc":"2.0","method":"notifications/initialized"}),
        json!({"jsonrpc":"2.0","id":2,"method":"tools/list"}),
        json!({"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"instance_create","arguments":{"kind":"linux","name":"from-mcp"}}}),
        json!({"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"inventory"}}),
    ] {
        writeln!(stdin, "{req}").unwrap();
    }
    drop(stdin);
    let out = child.wait_with_output().unwrap();
    assert!(out.status.success());
    let lines = String::from_utf8(out.stdout)
        .unwrap()
        .lines()
        .map(|l| serde_json::from_str::<Value>(l).unwrap())
        .collect::<Vec<_>>();
    assert_eq!(lines.len(), 5);
    assert_eq!(lines[0]["error"]["code"], -32700);
    assert_eq!(lines[1]["result"]["protocolVersion"], "2025-06-18");
    assert_eq!(lines[2]["result"]["tools"].as_array().unwrap().len(), 22);
    assert_eq!(lines[3]["result"]["isError"], false);
    assert_eq!(
        lines[4]["result"]["structuredContent"]["volumes"]["from-mcp-os"]["size_gib"],
        12
    );
    assert!(d.list()["instances"]["from-mcp"].is_object());
}

#[test]
fn ssh_forward_requires_explicit_local_configuration() {
    let d = Temp::new();
    d.linux("worker");
    let plan = || d.0.call("instance_plan", json!({"name":"worker"}));
    assert!(!plan().unwrap().to_string().contains("hostfwd"));
    let cfg = d.0.root.join("access/ssh-worker.json");
    fs::write(&cfg, r#"{"port":2222,"user":"build"}"#).unwrap();
    assert!(
        plan()
            .unwrap()
            .to_string()
            .contains("hostfwd=tcp:127.0.0.1:2222-:22")
    );
    fs::write(&cfg, r#"{"port":22,"user":"build"}"#).unwrap();
    assert!(plan().is_err());
    fs::write(&cfg, r#"{"port":2222,"user":"-ProxyCommand"}"#).unwrap();
    assert!(plan().is_err());
}
#[test]
fn reject_cross_attached_system_disks_in_state() {
    let d = Temp::new();
    d.linux("a");
    d.linux("b");
    let path = d.0.root.join("state.json");
    let mut s: Value = serde_json::from_reader(fs::File::open(&path).unwrap()).unwrap();
    s["instances"]["a"]["disks"]["b-os"] = json!("rw");
    fs::write(path, s.to_string()).unwrap();
    assert!(d.0.call("inventory", json!({})).is_err());
}
#[test]
fn qemu_serial_is_a_device_property() {
    let d = Temp::new();
    d.linux("a");
    let p = d.run("instance_plan", json!({"name":"a"}));
    let args = p["args"].as_array().unwrap();
    assert!(args.iter().any(|v| {
        v.as_str()
            .is_some_and(|v| v.starts_with("virtio-blk-pci,drive=") && v.contains(",serial="))
    }));
    assert!(!args.iter().any(|v| {
        v.as_str()
            .is_some_and(|v| v.starts_with("file=") && v.contains("serial="))
    }));
}

#[test]
fn android_live_is_offline_ephemeral_and_uses_a_nonblocking_monitor() {
    let d = Temp::new();
    d.run(
        "instance_create",
        json!({"kind":"android","name":"live","iso":"test.iso"}),
    );
    let plan = d.run("instance_plan", json!({"name":"live"}));
    let args = plan["args"].as_array().unwrap();
    assert!(args.windows(2).any(|a| a[0] == "-nic" && a[1] == "none"));
    assert!(
        args.windows(2)
            .any(|a| a[0] == "-qmp" && a[1].as_str().unwrap().ends_with("server=on,wait=off"))
    );
    assert!(d.list()["volumes"].as_object().unwrap().is_empty());
    assert!(
        plan["missing"]
            .as_array()
            .unwrap()
            .contains(&json!("ISO test.iso"))
    );
    let next = d.run("instance_plan", json!({"name":"live"}));
    assert_ne!(plan["monitor"], next["monitor"]);
    d.volume("data");
    assert!(
        d.0.call("volume_attach", json!({"name":"live","volume":"work"}))
            .is_err()
    );
}
#[test]
fn android_requires_exactly_one_boot_source() {
    let d = Temp::new();
    for a in [
        json!({"kind":"android","name":"a","iso":"a.iso","avd":"Pixel"}),
        json!({"kind":"android","name":"a","iso":"../outside.iso"}),
        json!({"kind":"android","name":"a","iso":"a.iso","installed_gib":20}),
        json!({"kind":"android","name":"a"}),
    ] {
        assert!(d.0.call("instance_create", a).is_err())
    }
}
#[test]
fn guest_control_schema_and_permissions() {
    let d = Temp::new();
    d.linux("worker");
    assert!(
        protocol::validate(
            "instance_start",
            &json!({"name":"worker","display":"bogus"})
        )
        .is_err()
    );
    assert!(protocol::validate("guest_tap", &json!({"name":"worker","x":-1,"y":0})).is_err());
    for (op, args) in [
        ("guest_run", json!({"name":"worker","command":"true"})),
        ("guest_key", json!({"name":"worker","key":"esc"})),
        ("guest_tap", json!({"name":"worker","x":1,"y":2})),
        ("instance_screen", json!({"name":"worker"})),
    ] {
        let out = Command::new(env!("CARGO_BIN_EXE_violet"))
            .env("VIOLET_HOME", &d.0.root)
            .env("VIOLET_EXEC", "other")
            .args([op, "--json-stdin"])
            .stdin(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .map(|mut c| {
                c.stdin
                    .take()
                    .unwrap()
                    .write_all(args.to_string().as_bytes())
                    .unwrap();
                c.wait_with_output().unwrap()
            })
            .unwrap();
        assert!(!out.status.success());
        assert!(String::from_utf8_lossy(&out.stderr).contains("requires VIOLET_EXEC"));
    }
}
#[test]
fn stopped_resources_update_atomically() {
    let d = Temp::new();
    d.linux("worker");
    d.run(
        "instance_configure",
        json!({"name":"worker","cpu":4,"memory_mib":4096}),
    );
    for (cpu, ram) in [(0, 1024), (65, 1024), (6, 1), (8, 262145)] {
        assert!(
            d.0.call(
                "instance_configure",
                json!({"name":"worker","cpu":cpu,"memory_mib":ram})
            )
            .is_err()
        );
    }
    let s = d.list();
    assert_eq!(s["instances"]["worker"]["cpu"], 4);
    assert_eq!(s["instances"]["worker"]["memory_mib"], 4096);
    assert!(d.0.viewer("worker").is_err());
    assert!(
        protocol::validate(
            "instance_start",
            &json!({"name":"worker","display":"embedded"})
        )
        .is_ok()
    );
    assert!(protocol::validate("viewer", &json!({"name":"worker"})).is_err());
}
fn backing(d: &Temp, volume: &str) -> std::path::PathBuf {
    let state: Value =
        serde_json::from_slice(&fs::read(d.0.root.join("state.json")).unwrap()).unwrap();
    d.0.root.join("disks").join(format!(
        "{}.raw",
        state["volumes"][volume]["id"].as_str().unwrap()
    ))
}
fn at(path: &std::path::Path, pos: u64) -> u8 {
    use std::io::Read;
    let mut f = fs::File::open(path).unwrap();
    f.seek(SeekFrom::Start(pos)).unwrap();
    let mut byte = [0u8];
    f.read_exact(&mut byte).unwrap();
    byte[0]
}
#[test]
fn android_persist_is_opt_in_and_idempotent_on_error() {
    let d = Temp::new();
    d.run(
        "instance_create",
        json!({"name":"a","kind":"android","iso":"android.iso"}),
    );
    for size in [0, 1, 513, 65536] {
        assert!(
            d.0.call("instance_persist", json!({"name":"a","data_gib":size}))
                .is_err()
        );
    }
    assert!(d.list()["volumes"].as_object().unwrap().is_empty());
    d.run("instance_persist", json!({"name":"a"}));
    let original = backing(&d, "a-os");
    assert!(d.0.call("instance_persist", json!({"name":"a"})).is_err());
    assert_eq!(backing(&d, "a-os"), original);
    let v = d.list()["volumes"]["a-os"].clone();
    assert_eq!(v["kind"], "android");
    assert_eq!(v["size_gib"], 16);
    assert!(v["allocated_bytes"].as_u64().unwrap() < 1024 * 1024);
    d.linux("host");
    for (op, a) in [
        ("volume_attach", json!({"name":"host","volume":"a-os"})),
        ("volume_detach", json!({"name":"a","volume":"a-os"})),
        ("volume_clone", json!({"volume":"a-os","target":"user"})),
        ("volume_grow", json!({"volume":"a-os","size_gib":513})),
        ("instance_persist", json!({"name":"host"})),
        (
            "instance_create",
            json!({"name":"emu","kind":"android","avd":"avd","data_gib":8}),
        ),
    ] {
        assert!(d.0.call(op, a).is_err(), "{op}");
    }
    let result = d.run("volume_grow", json!({"volume":"a-os","size_gib":24}));
    assert_eq!(result["resize_on_boot"], true);
    assert_eq!(fs::metadata(&original).unwrap().len(), 24 << 30);
    d.run("instance_remove", json!({"name":"a","confirm":"a"}));
    assert!(!original.exists());
}
#[test]
fn fresh_android_clones_get_unique_one_shot_markers_and_offline_network() {
    use std::io::Read;
    let d = Temp::new();
    d.run(
        "instance_create",
        json!({"kind":"android","name":"a","data_gib":4,"iso":"android.iso"}),
    );
    d.run("android_network", json!({"name":"a","network":"nat"}));
    d.run("checkpoint_create", json!({"name":"a","target":"empty"}));
    d.run(
        "checkpoint_restore",
        json!({"checkpoint":"empty","target":"b"}),
    );
    d.run("instance_clone", json!({"name":"a","target":"c"}));
    let mut ids = std::collections::BTreeSet::new();
    for n in ["a", "b", "c"] {
        let path = backing(&d, &format!("{n}-os"));
        let id = path.file_stem().unwrap().to_str().unwrap();
        assert!(ids.insert(id.to_string()));
        let mut marker = [0; 39];
        fs::File::open(&path)
            .unwrap()
            .read_exact(&mut marker)
            .unwrap();
        assert_eq!(marker.as_slice(), format!("VIOLET:{id}").as_bytes());
        let plan = d.run("instance_plan", json!({"name":n}));
        let args = plan["args"].to_string();
        assert!(args.contains("virtserialport") && !args.contains("hostfwd"));
        assert_eq!(args.contains("user,model=e1000"), n == "a");
    }
}
#[test]
fn frozen_disk_survives_source_changes_removal_and_collision() {
    let d = Temp::new();
    d.linux("base");
    d.volume("shared");
    d.run("volume_attach", json!({"name":"base","volume":"work"}));
    let src = backing(&d, "base-os");
    let pos = (13u64 << 30) + 774;
    {
        let mut f = OpenOptions::new().write(true).open(&src).unwrap();
        f.seek(SeekFrom::Start(pos)).unwrap();
        f.write_all(b"A").unwrap();
    }
    d.run("checkpoint_create", json!({"name":"base","target":"clean"}));
    assert!(
        d.0.call("checkpoint_create", json!({"name":"base","target":"clean"}))
            .is_err()
    );
    {
        let mut f = OpenOptions::new().write(true).open(&src).unwrap();
        f.seek(SeekFrom::Start(pos)).unwrap();
        f.write_all(b"B").unwrap();
    }
    assert!(
        d.0.call(
            "checkpoint_restore",
            json!({"checkpoint":"clean","target":"base"})
        )
        .is_err()
    );
    assert_eq!(at(&src, pos), b'B');
    d.run("instance_remove", json!({"name":"base","confirm":"base"}));
    d.run(
        "checkpoint_restore",
        json!({"checkpoint":"clean","target":"recovered"}),
    );
    assert_eq!(
        d.list()["instances"]["recovered"]["disks"],
        json!({"recovered-os":"rw"})
    );
    assert!(
        d.0.call(
            "checkpoint_remove",
            json!({"checkpoint":"clean","confirm":"wrong"})
        )
        .is_err()
    );
    d.run(
        "checkpoint_remove",
        json!({"checkpoint":"clean","confirm":"clean"}),
    );
    assert_eq!(at(&backing(&d, "recovered-os"), pos), b'A');
    assert!(d.list()["checkpoints"].as_object().unwrap().is_empty());
}
#[test]
fn sparse_copy_handles_more_than_one_extent_page_and_far_tail() {
    let d = Temp::new();
    d.volume("shared");
    let src = backing(&d, "work");
    let last = (500u64 << 30) - 1;
    {
        let mut f = OpenOptions::new().write(true).open(&src).unwrap();
        for j in 0..300u64 {
            f.seek(SeekFrom::Start(j << 20)).unwrap();
            f.write_all(&[j as u8]).unwrap();
        }
        f.seek(SeekFrom::Start(last)).unwrap();
        f.write_all(&[75]).unwrap();
    }
    d.run("volume_clone", json!({"volume":"work","target":"build"}));
    let dst = backing(&d, "build");
    assert_ne!(src, dst);
    for j in 0..300u64 {
        assert_eq!(at(&dst, j << 20), j as u8);
    }
    assert_eq!(at(&dst, last), 75);
    let v = d.list()["volumes"]["build"].clone();
    assert_eq!(v["kind"], "data");
    assert_eq!(v["attachments"], json!({}));
    assert!(v["allocated_bytes"].as_u64().unwrap() < 1 << 30);
}
#[test]
fn mcp_disallows_forced_power_network_and_destructive_actions() {
    let d = Temp::new();
    for op in [
        "android_network",
        "linux_network",
        "volume_compact",
        "instance_force_stop",
        "app_remove",
        "checkpoint_remove",
        "volume_remove",
    ] {
        let req = json!({"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":op,"arguments":{}}});
        assert_eq!(
            protocol::request(&d.0, req).unwrap()["error"]["code"],
            -32602
        );
    }
}
#[test]
fn old_state_without_snapshots_or_nat_remains_readable() {
    let d = Temp::new();
    d.linux("old");
    let path = d.0.root.join("state.json");
    let mut s: Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    s.as_object_mut().unwrap().remove("checkpoints");
    for k in ["nat", "gpu", "forwards"] {
        s["instances"]["old"].as_object_mut().unwrap().remove(k);
    }
    fs::write(path, s.to_string()).unwrap();
    assert_eq!(d.list()["instances"]["old"]["nat"], false);
    d.run("checkpoint_create", json!({"name":"old","target":"known"}));
}
#[test]
fn malformed_snapshot_or_duplicate_backing_is_rejected() {
    let d = Temp::new();
    d.linux("base");
    d.run("checkpoint_create", json!({"name":"base","target":"clean"}));
    let path = d.0.root.join("state.json");
    let mut s: Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    s["checkpoints"]["clean"]["id"] = s["volumes"]["base-os"]["id"].clone();
    fs::write(&path, s.to_string()).unwrap();
    assert!(d.0.call("inventory", json!({})).is_err());
    assert!(
        d.0.call(
            "checkpoint_remove",
            json!({"checkpoint":"clean","confirm":"clean"})
        )
        .is_err()
    );
    assert!(backing(&d, "base-os").exists());
}
#[test]
fn failed_managed_install_never_publishes_an_empty_profile() {
    let d = Temp::new();
    for args in [
        json!({"kind":"linux","name":"bad","profile":"alpine","iso":"missing.iso"}),
        json!({"kind":"linux","name":"bad","profile":"alpine","iso":"bad.iso","memory_mib":512}),
        json!({"kind":"linux","name":"bad","profile":"unknown"}),
        json!({"kind":"android","name":"bad","profile":"alpine","iso":"a.iso"}),
        json!({"kind":"linux","name":"bad","profile":"alpine"}),
    ] {
        assert!(d.0.call("instance_create", args).is_err());
        assert!(d.list()["instances"].as_object().unwrap().is_empty());
        assert_eq!(fs::read_dir(d.0.root.join("disks")).unwrap().count(), 0);
    }
}
#[test]
fn android_automation_obeys_instance_scope_and_validates_upload_paths() {
    let d = Temp::new();
    d.run(
        "instance_create",
        json!({"name":"device","kind":"android","iso":"a.iso","data_gib":4}),
    );
    for (op, a, why) in [
        ("guest_push", json!({"file":"../state.json"}), "filename"),
        (
            "guest_push",
            json!({"file":"C:\\Windows\\win.ini"}),
            "filename",
        ),
        (
            "guest_push",
            json!({"file":"hello","filename":"bad/name"}),
            "filename",
        ),
        (
            "guest_pull",
            json!({"guest_path":"/sdcard/Download/../other"}),
            "filename",
        ),
        (
            "guest_pull",
            json!({"guest_path":"/system/build.prop"}),
            "Download",
        ),
        ("apk_install", json!({"file":"evil.txt"}), "apk"),
        ("android_text", json!({"text":"a\nb"}), "ASCII"),
        ("android_wait", json!({"timeout":181}), "timeout"),
        (
            "android_swipe",
            json!({"x":0,"y":5,"end_x":1,"end_y":4,"duration_ms":9999}),
            "duration",
        ),
        ("app_start", json!({"package":"foo.bar;id"}), "package"),
    ] {
        for who in ["device", "elsewhere"] {
            let mut data = a.clone();
            data["name"] = json!("device");
            let mut c = Command::new(env!("CARGO_BIN_EXE_violet"))
                .env("VIOLET_HOME", &d.0.root)
                .env("VIOLET_EXEC", who)
                .args([op, "--json-stdin"])
                .stdin(Stdio::piped())
                .stderr(Stdio::piped())
                .spawn()
                .unwrap();
            c.stdin
                .take()
                .unwrap()
                .write_all(data.to_string().as_bytes())
                .unwrap();
            let out = c.wait_with_output().unwrap();
            assert!(!out.status.success());
            let msg = String::from_utf8_lossy(&out.stderr);
            assert!(
                msg.contains(if who == "device" { why } else { "VIOLET_EXEC" }),
                "{op}: {msg}"
            );
        }
    }
}
#[test]
fn archived_sparse_disk_roundtrip_and_damage_rejection() {
    use std::io::Read;
    let d = Temp::new();
    d.volume("shared");
    let raw = fs::read_dir(d.0.root.join("disks"))
        .unwrap()
        .next()
        .unwrap()
        .unwrap()
        .path();
    let mut src = OpenOptions::new().write(true).open(&raw).unwrap();
    let end = (500_u64 << 30) - 6;
    src.seek(SeekFrom::Start(end)).unwrap();
    src.write_all(b"violet").unwrap();
    drop(src);
    let info = d.run("backup_create", json!({"volume":"work"}));
    assert!(info["bytes"].as_u64().unwrap() < 1 << 20);
    let file = info["file"].as_str().unwrap();
    let other = Temp::new();
    let dest = other.0.root.join("backups").join(file);
    fs::copy(info["path"].as_str().unwrap(), &dest).unwrap();
    assert_eq!(
        other.run("backup_verify", json!({"file":file}))["sha256"],
        info["sha256"]
    );
    let req = json!({"file":file,"target":"restored"});
    other.run("backup_restore", req.clone());
    assert!(other.0.call("backup_restore", req).is_err());
    let new = fs::read_dir(other.0.root.join("disks"))
        .unwrap()
        .next()
        .unwrap()
        .unwrap()
        .path();
    let mut f = fs::File::open(new).unwrap();
    f.seek(SeekFrom::Start(end)).unwrap();
    let mut tail = [0; 6];
    f.read_exact(&mut tail).unwrap();
    assert_eq!(&tail, b"violet");
    assert_eq!(other.list()["volumes"]["restored"]["kind"], "shared");
    let mut data = fs::read(&dest).unwrap();
    let len = data.len();
    data[len - 1] ^= 1;
    for bad in [&data[..], &data[..len - 20], &data[..13]] {
        fs::write(&dest, bad).unwrap();
        assert!(
            other
                .0
                .call("backup_restore", json!({"file":file,"target":"bad"}))
                .is_err()
        );
        assert_eq!(fs::read_dir(other.0.root.join("disks")).unwrap().count(), 1);
        assert!(other.list()["volumes"]["bad"].is_null());
    }
}
#[test]
fn archive_scopes_and_private_resources() {
    let d = Temp::new();
    d.linux("main");
    d.volume("data");
    d.run("volume_attach", json!({"volume":"work","name":"main"}));
    let b = d.run("backup_create", json!({"name":"main"}));
    d.run(
        "backup_restore",
        json!({"file":b["file"],"target":"second"}),
    );
    assert_eq!(
        d.list()["instances"]["second"]["disks"],
        json!({"second-os":"rw"})
    );
    for a in [
        json!({}),
        json!({"name":"main","volume":"work"}),
        json!({"volume":"main-os"}),
    ] {
        assert!(d.0.call("backup_create", a).is_err());
    }
    for file in [
        "../state.json",
        "..\\x.violet",
        "X:stream.violet",
        "untrusted.raw",
    ] {
        assert!(d.0.call("backup_verify", json!({"file":file})).is_err());
    }
}
#[test]
fn bliss_plan_and_restore_defaults() {
    let d = Temp::new();
    d.run("instance_create",json!({"kind":"android","name":"phone","iso":"Bliss-v16.9.7.iso","memory_mib":4096,"data_gib":8}));
    d.run("android_network", json!({"name":"phone","network":"nat"}));
    d.run(
        "instance_configure",
        json!({"name":"phone","audio":"dsound"}),
    );
    let plan = d.run("instance_plan", json!({"name":"phone"}));
    let args = plan["args"].to_string();
    assert!(args.contains("hda-output") && !args.contains("GRALLOC=gbm"));
    let b = d.run("backup_create", json!({"name":"phone"}));
    let r = d.run("backup_restore", json!({"file":b["file"],"target":"new"}));
    assert_eq!(r["missing_iso"], "Bliss-v16.9.7.iso");
    let v = d.list();
    let new = &v["instances"]["new"];
    assert_eq!(new["audio"], false);
    assert_eq!(new["nat"], false);
    assert_eq!(new["memory_mib"], 4096);
    for file in fs::read_dir(d.0.root.join("disks")).unwrap() {
        use std::io::Read;
        let p = file.unwrap().path();
        let mut prefix = [0; 39];
        fs::File::open(&p).unwrap().read_exact(&mut prefix).unwrap();
        assert_eq!(
            prefix.as_slice(),
            format!("VIOLET:{}", p.file_stem().unwrap().to_str().unwrap()).as_bytes()
        );
    }
    for cmd in ["instance_pause", "instance_resume", "instance_stats"] {
        assert!(d.0.call(cmd, json!({"name":"new"})).is_err());
    }
}
#[test]
fn selector_schemas_and_scope() {
    for op in [
        "guest_wait",
        "guest_files",
        "android_find",
        "android_click",
        "android_wait_for",
        "app_catalog",
        "android_info",
    ] {
        let temp = Temp::new();
        assert!(
            temp.0
                .call(op, json!({"name":"forbidden"}))
                .unwrap_err()
                .to_string()
                .contains("VIOLET_EXEC")
        );
    }
    assert!(
        protocol::validate(
            "android_click",
            &json!({"name":"x","text":"输入","index":0})
        )
        .is_ok()
    );
    assert!(
        protocol::validate(
            "android_click",
            &json!({"name":"x","text":"输入","index":-1})
        )
        .is_err()
    );
    assert!(protocol::validate("android_find", &json!({"name":"x","x":22})).is_err());
    assert!(protocol::validate("instance_configure", &json!({"name":"x","audio":"mic"})).is_err());
}

#[test]
fn utf8_and_split_tools_are_scoped_and_bounded() {
    let d = Temp::new();
    for (op, request) in [
        (
            "android_set_text",
            json!({"name":"denied","text":"普通文字"}),
        ),
        (
            "apk_install_set",
            json!({"name":"denied","files":["base.apk","split.apk"]}),
        ),
    ] {
        assert!(
            d.0.call(op, request)
                .unwrap_err()
                .to_string()
                .contains("VIOLET_EXEC")
        );
    }
    for files in [
        json!([]),
        json!(["base.apk"]),
        json!(["base.apk", "BASE.apk"]),
        json!([false, "b.apk"]),
        json!("x"),
    ] {
        assert!(
            protocol::validate("apk_install_set", &json!({"name":"phone","files":files})).is_err()
        );
    }
}
#[test]
fn no_backup_tools_are_advertised_to_mcp() {
    let d = Temp::new();
    for op in ["backup_create", "backup_verify", "backup_restore"] {
        let ret=protocol::request(&d.0,json!({"jsonrpc":"2.0","id":77,"method":"tools/call","params":{"name":op,"arguments":{}}})).unwrap();
        assert!(ret["error"].is_object());
    }
}
#[test]
fn failed_format_removes_new_disk_and_keeps_old_ones() {
    let d = Temp::new();
    d.volume("data");
    let before = d.list();
    for iso in ["../evil.iso", "missing-alpine.iso"] {
        assert!(
            d.0.call(
                "volume_create",
                json!({"volume":"new","kind":"shared","size_gib":1,"ext4_iso":iso})
            )
            .is_err()
        );
    }
    assert_eq!(d.list()["volumes"], before["volumes"]);
    assert_eq!(fs::read_dir(d.0.root.join("disks")).unwrap().count(), 1);
}

#[test]
fn app_metadata_is_instance_scoped() {
    let d = Temp::new();
    let err =
        d.0.call(
            "app_info",
            json!({"name":"forbidden","package":"org.violet.probe"}),
        )
        .unwrap_err();
    assert!(err.to_string().contains("VIOLET_EXEC"));
}

#[test]
fn compact_only_deallocates_verified_zero_pages() {
    use std::io::Read;
    let d = Temp::new();
    d.volume("data");
    let id = d.list()["volumes"]["work"]["id"]
        .as_str()
        .unwrap()
        .to_string();
    let path = d.0.root.join("disks").join(format!("{id}.raw"));
    let mut bytes = vec![0u8; 4 << 20];
    for pos in [0, 65535, 65536, 1048575, 1048576, 4194303] {
        bytes[pos] = 0xad;
    }
    let mut f = OpenOptions::new().write(true).open(&path).unwrap();
    f.write_all(&bytes).unwrap();
    f.sync_all().unwrap();
    let apply = json!({"volume":"work","disk_id":id,"action":"reclaim"});
    assert!(d.0.call("volume_compact", apply.clone()).is_err());
    drop(f);
    let estimate = d.run("volume_compact", json!({"volume":"work"}));
    assert_eq!(estimate["released_bytes"], 0);
    assert_eq!(estimate["zero_bytes"], (4 << 20) - 5 * 65536);
    let r = d.run("volume_compact", apply.clone());
    assert_eq!(r["released_bytes"], estimate["zero_bytes"]);
    assert_eq!(d.run("volume_compact", apply)["released_bytes"], 0);
    let mut actual = vec![0; bytes.len()];
    fs::File::open(&path)
        .unwrap()
        .read_exact(&mut actual)
        .unwrap();
    assert!(actual == bytes);
    assert_eq!(fs::metadata(&path).unwrap().len(), 500u64 << 30);
    for args in [
        json!({"cursor":65536}),
        json!({"disk_id":"other"}),
        json!({"disk_id":id,"cursor":32}),
        json!({"disk_id":id,"cursor":500u64<<30}),
    ] {
        let mut a = args;
        a["volume"] = json!("work");
        assert!(d.0.call("volume_compact", a).is_err());
    }
}
#[test]
fn graphics_defaults_and_limits() {
    let d = Temp::new();
    d.linux("dev");
    for (name, iso) in [("a", "Bliss-v16.9.7.iso"), ("b", "android.iso")] {
        d.run(
            "instance_create",
            json!({"kind":"android","name":name,"iso":iso,"data_gib":2}),
        );
    }
    for name in ["b", "dev"] {
        assert!(
            d.0.call(
                "instance_configure",
                json!({"name":name,"graphics":"virgl"})
            )
            .is_err()
        );
    }
    let plan = || d.run("instance_plan", json!({"name":"a"}))["args"].to_string();
    assert!(plan().contains("HWACCEL=0"));
    d.run("instance_configure", json!({"name":"a","graphics":"virgl"}));
    assert!(
        plan().contains("virtio-vga-gl")
            && plan().contains("violetvideo")
            && !plan().contains("HWACCEL=0")
    );
    assert!(
        d.0.call("instance_start", json!({"name":"a","display":"window"}))
            .unwrap_err()
            .to_string()
            .contains("embedded")
    );
    d.run("instance_clone", json!({"name":"a","target":"cloned"}));
    assert_eq!(d.list()["instances"]["cloned"]["gpu"], false);
    d.run(
        "instance_configure",
        json!({"name":"a","graphics":"software"}),
    );
    assert!(plan().contains("violetvideo") && plan().contains("HWACCEL=0"));
    assert!(
        !d.run("instance_plan", json!({"name":"b"}))["args"]
            .to_string()
            .contains("violetvideo")
    );
}
#[test]
fn loopback_nat_stays_on_approved_profile() {
    let d = Temp::new();
    d.linux("dev");
    let args = json!({"name":"dev","network":"nat","forwards":"18080:80,18543:443"});
    assert!(d.0.call("linux_network", args.clone()).is_err());
    let path = d.0.root.join("state.json");
    let mut s: Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    s["instances"]["dev"]["alpine"] = json!(true);
    s["instances"]["dev"]["iso"] = json!("alpine-virt.iso");
    fs::write(&path, s.to_string()).unwrap();
    d.run("linux_network", args);
    let plan = || d.run("instance_plan", json!({"name":"dev"}))["args"].to_string();
    assert!(plan().contains("hostfwd=tcp:127.0.0.1:18080-:80,hostfwd=tcp:127.0.0.1:18543-:443"));
    for network in ["nat", "offline"] {
        assert!(
            d.0.call(
                "linux_network",
                json!({"name":"dev","network":network,"forwards":"18080:80,18080:81"})
            )
            .is_err()
        );
    }
    d.run("instance_clone", json!({"name":"dev","target":"clone"}));
    let v = d.list();
    assert_eq!(v["instances"]["clone"]["forwards"], "");
    assert_eq!(v["instances"]["clone"]["nat"], false);
    d.run("linux_network", json!({"name":"dev","network":"offline"}));
    assert!(!plan().contains("hostfwd"));
}
#[test]
fn foreground_and_boot_cannot_escape_guest_scope() {
    let d = Temp::new();
    for op in ["app_open", "app_wait", "app_foreground"] {
        let mut a = json!({"name":"denied"});
        if op != "app_foreground" {
            a["package"] = json!("com.android.settings");
        }
        assert!(
            d.0.call(op, a)
                .unwrap_err()
                .to_string()
                .contains("VIOLET_EXEC")
        );
    }
}

#[test]
fn cleanup_is_bound_to_the_original_disk() {
    let d = Temp::new();
    d.linux("origin");
    d.run(
        "checkpoint_create",
        json!({"name":"origin","target":"base"}),
    );
    let first = d.run(
        "checkpoint_restore",
        json!({"checkpoint":"base","target":"attempt"}),
    );
    let remove = json!({"name":"attempt","confirm":"attempt","if_disk_id":first["disk_id"]});
    d.run("instance_remove", remove.clone());
    d.linux("attempt");
    assert!(d.0.call("instance_remove", remove).is_err());
    let bad = json!({"name":"attempt","if_disk_id":first["disk_id"]});
    assert!(
        d.0.call("instance_start", bad)
            .unwrap_err()
            .to_string()
            .contains("disk changed")
    );
    assert_ne!(d.list()["volumes"]["attempt-os"]["id"], first["disk_id"]);
}

#[test]
fn resource_sample_is_read_only_and_counts_sparse_bytes() {
    let d = Temp::new();
    d.linux("stopped");
    let path = d.0.root.join("state.json");
    let original = fs::read(&path).unwrap();
    let r = d.run("resource_usage", json!({}));
    assert_eq!(r["processes"], json!({}));
    assert_eq!(r["volume_bytes"], 0);
    assert!(r["physical_bytes"].as_u64().unwrap() > 0);
    assert!(r["available_bytes"].as_u64().unwrap() <= r["physical_bytes"].as_u64().unwrap());
    assert_eq!(fs::read(&path).unwrap(), original);
}

#[test]
fn transfers_and_installation_reject_replaced_disks() {
    let d = Temp::new();
    d.linux("phone");
    let before = d.list();
    for (op, mut args) in [
        ("apk_install", json!({"file":"one.apk"})),
        ("apk_install_set", json!({"files":["base.apk","cfg.apk"]})),
        ("android_wait", json!({})),
        ("android_set_text", json!({"text":"hello"})),
        ("guest_files", json!({})),
        ("guest_push", json!({"file":"pic.jpg"})),
        (
            "guest_share_push",
            json!({"file":"pic.jpg","relative":"album/pic.jpg"}),
        ),
        ("guest_share_list", json!({})),
        ("android_clipboard_get", json!({})),
        ("android_clipboard_set", json!({"text":"abc"})),
        ("guest_pull", json!({"guest_path":"/sdcard/Download/a.txt"})),
    ] {
        args["name"] = json!("phone");
        args["if_disk_id"] = json!("replaced");
        assert_eq!(
            d.0.call(op, args).unwrap_err().to_string(),
            "instance disk changed",
            "{op}"
        );
    }
    assert_eq!(d.list()["instances"], before["instances"]);
}

#[test]
fn guided_creation_is_explicit_and_graphics_are_atomic() {
    let d = Temp::new();
    assert_eq!(d.list()["instances"], json!({}));
    assert_eq!(d.list()["volumes"], json!({}));
    for a in [
        json!({"name":"bad","kind":"linux","graphics":"virgl"}),
        json!({"name":"bad","kind":"android","iso":"Bliss-v16.9.iso","graphics":"virgl"}),
        json!({"name":"bad","kind":"android","iso":"android.iso","data_gib":4,"graphics":"virgl"}),
    ] {
        assert!(d.0.call("instance_create", a).is_err());
        assert_eq!(d.list()["instances"], json!({}));
        assert_eq!(fs::read_dir(d.0.root.join("disks")).unwrap().count(), 0);
    }
    d.run("instance_create",json!({"kind":"android","iso":"Bliss-v16.9.iso","name":"fast","graphics":"virgl","data_gib":4}));
    assert_eq!(d.list()["instances"]["fast"]["gpu"], true);
}

#[test]
fn batch_resources_are_atomic_and_process_actions_are_guarded() {
    let d = Temp::new();
    d.linux("one");
    d.linux("two");
    let before = d.list()["instances"].clone();
    for names in [
        json!([]),
        json!(["one", "one"]),
        json!(["one", "missing"]),
        json!(["one", 1]),
    ] {
        assert!(
            d.0.call(
                "instances_configure",
                json!({"names":names,"cpu":3,"memory_mib":1536})
            )
            .is_err()
        );
        assert_eq!(before, d.list()["instances"]);
    }
    for op in [
        "instance_pause",
        "instance_resume",
        "instance_stop",
        "instance_force_stop",
    ] {
        let mut args = json!({"name":"one","if_birth":"1"});
        if op == "instance_force_stop" {
            args["confirm"] = json!("one");
        }
        assert!(
            d.0.call(op, args)
                .unwrap_err()
                .to_string()
                .contains("identity changed")
        );
    }
    d.run(
        "instances_configure",
        json!({"names":["one","two"],"cpu":3,"memory_mib":1536}),
    );
    for n in ["one", "two"] {
        let i = &d.list()["instances"][n];
        assert_eq!(i["cpu"], 3);
        assert_eq!(i["memory_mib"], 1536);
        assert_eq!(i["disks"], before[n]["disks"]);
    }
}

#[test]
fn machine_settings_are_atomic_and_guarded() {
    let d = Temp::new();
    d.linux("demo");
    let before = d.list()["instances"]["demo"].clone();
    for extra in [
        json!({"iso":"../bad.iso"}),
        json!({"network":"nat"}),
        json!({"if_disk_id":"old"}),
        json!({"forwards":"22:22"}),
    ] {
        let mut args = json!({"name":"demo","cpu":3,"memory_mib":1536,"audio":"dsound"});
        args.as_object_mut()
            .unwrap()
            .extend(extra.as_object().unwrap().clone());
        assert!(d.0.call("instance_settings", args).is_err());
        assert_eq!(d.list()["instances"]["demo"], before);
    }
    let inv = d.list();
    d.run("instance_settings",json!({"name":"demo","cpu":3,"memory_mib":1536,"audio":"dsound","iso":"","if_disk_id":inv["volumes"]["demo-os"]["id"]}));
    let after = &d.list()["instances"]["demo"];
    assert_eq!(after["cpu"], 3);
    assert_eq!(after["memory_mib"], 1536);
    assert_eq!(after["audio"], true);
    assert_eq!(after["disks"], before["disks"]);
}

#[test]
fn linux_cpu_compatibility_is_persistent_and_scoped() {
    let d = Temp::new();
    d.linux("fedora");
    d.linux("other");
    let args = |name| {
        d.run("instance_plan", json!({"name":name}))["args"]
            .as_array()
            .unwrap()
            .clone()
    };
    let uses = |name, accel| {
        args(name)
            .windows(2)
            .any(|p| p[0] == "-accel" && p[1] == accel)
    };
    let toggle = |cpu, clipboard| {
        d.run(
            "instance_settings",
            json!({"name":"fedora", "cpu":4, "memory_mib":4096, "linux_cpu":cpu, "clipboard":clipboard}),
        );
    };
    assert!(uses("fedora", "whpx"));
    toggle("compatibility", "shared");
    assert!(uses("fedora", "tcg,thread=multi"));
    assert!(uses("other", "whpx"));
    assert!(
        args("fedora")
            .windows(2)
            .any(|p| p[0] == "-cpu" && p[1] == "max,cet-ss=off,cet-ibt=off")
    );
    assert_eq!(d.list()["instances"]["fedora"]["desktop_clipboard"], true);
    assert!(
        d.list()["instances"]["other"]
            .get("desktop_clipboard")
            .is_none()
    );
    toggle("fedora_whpx", "shared");
    assert!(uses("fedora", "whpx"));
    assert_eq!(d.list()["instances"]["fedora"]["fedora_whpx"], true);
    assert!(
        d.list()["instances"]["fedora"]
            .get("linux_compatibility")
            .is_none()
    );
    assert!(
        args("fedora")
            .windows(2)
            .any(|p| p[0] == "-cpu" && p[1] == "max,cet-ss=off,cet-ibt=off")
    );
    let drives = args("fedora");
    assert!(
        drives
            .iter()
            .any(|a| a == "iothread,id=violetdisk,poll-max-ns=0")
    );
    assert!(drives.iter().any(|a| a.as_str().is_some_and(|s| {
        s.starts_with("virtio-blk-pci,drive=") && s.ends_with(",iothread=violetdisk")
    })));
    toggle("whpx", "off");
    assert!(uses("fedora", "whpx"));
    assert!(!args("fedora").iter().any(|a| a == "-cpu"));
    assert!(d.list()["instances"]["fedora"].get("fedora_whpx").is_none());
    assert_eq!(d.list()["instances"]["fedora"]["desktop_clipboard"], false);
}

#[test]
fn buffered_audio_is_explicit_output_only_and_reversible() {
    let d = Temp::new();
    d.linux("studio");
    let plan = || d.run("instance_plan", json!({"name":"studio"}))["args"].to_string();
    assert!(!plan().contains("audiodev"));
    for mode in ["dsound-buffered", "dsound", "off"] {
        let reply = d.run("instance_configure", json!({"name":"studio","audio":mode}));
        let args = plan();
        assert_eq!(reply["audio_buffered"], mode == "dsound-buffered");
        assert_eq!(
            args.contains("out.buffer-length=80000"),
            mode == "dsound-buffered"
        );
        assert_eq!(args.contains("hda-output"), mode != "off");
        assert!(!args.contains("hda-duplex") && !args.contains("hda-micro"));
    }
}

#[test]
fn recovery_validates_the_latest_mirror_and_preserves_bad_input() {
    let d = Temp::new();
    d.linux("first");
    let stale = fs::read(d.0.root.join("state.recovery")).unwrap();
    d.linux("next");
    let index = d.0.root.join("state.json");
    let mirror = d.0.root.join("state.recovery");
    let before = fs::read(&index).unwrap();
    let restore = || d.0.call("state_recover", json!({"confirm":"restore"}));
    assert!(restore().is_err());
    fs::remove_file(&mirror).unwrap();
    d.list();
    let original = fs::read(&mirror).unwrap();
    fs::write(&mirror, stale).unwrap();
    d.list();
    assert_eq!(fs::read(&mirror).unwrap(), original);
    fs::write(&index, b"{broken").unwrap();
    assert!(d.0.call("inventory", json!({})).is_err());
    assert!(d.0.call("state_recover", json!({"confirm":"bad"})).is_err());
    let mut bad = original.clone();
    bad[0] ^= 1;
    fs::write(&mirror, bad).unwrap();
    assert!(restore().is_err());
    assert_eq!(fs::read(&index).unwrap(), b"{broken");
    fs::write(&mirror, original).unwrap();
    assert_eq!(restore().unwrap()["instances"], 2);
    assert_eq!(fs::read(&index).unwrap(), before);
    assert!(
        fs::read_dir(d.0.root.join("backups"))
            .unwrap()
            .any(|e| fs::read(e.unwrap().path()).unwrap() == b"{broken")
    );
    fs::remove_file(&index).unwrap();
    assert!(d.0.call("inventory", json!({})).is_err());
    assert_eq!(restore().unwrap()["volumes"], 2);
    let disk = d.list()["volumes"]["first-os"]["id"]
        .as_str()
        .unwrap()
        .to_string();
    fs::remove_file(d.0.root.join("disks").join(format!("{disk}.raw"))).unwrap();
    fs::remove_file(&index).unwrap();
    assert!(restore().is_err() && !index.exists());
}

#[test]
fn linux_video_selection_and_detached_cover_metadata() {
    let d = Temp::new();
    d.linux("workstation");
    let plan = || d.run("instance_plan", json!({"name":"workstation"}))["args"].clone();
    let virtio = || {
        plan()
            .as_array()
            .unwrap()
            .windows(2)
            .any(|p| p[0] == "-vga" && p[1] == "virtio")
    };
    assert!(!virtio());
    let iso = "xubuntu-24.04.5-desktop-amd64.iso";
    d.run("instance_media", json!({"name":"workstation","iso":iso}));
    assert!(virtio());
    d.run(
        "instance_settings",
        json!({"name":"workstation","iso":"","cpu":2,"memory_mib":2048,"linux_video":"std"}),
    );
    assert!(!virtio());
    let inv = d.run("inventory", json!({}));
    assert_eq!(inv["instances"]["workstation"]["previous_iso"], iso);
    assert!(!plan().to_string().contains(iso));
    d.run(
        "instance_settings",
        json!({"name":"workstation","cpu":2,"memory_mib":2048,"linux_video":"auto"}),
    );
    assert!(virtio());
    d.run(
        "instance_media",
        json!({"name":"workstation","iso":"custom.iso"}),
    );
    assert!(!virtio());
    d.run(
        "instance_settings",
        json!({"name":"workstation","cpu":2,"memory_mib":2048,"linux_video":"virtio"}),
    );
    assert!(virtio());
    assert!(
        d.0.call(
            "instance_settings",
            json!({"name":"workstation","cpu":2,"memory_mib":2048,"linux_video":"unknown"})
        )
        .is_err()
    );
}

// Simulate an offline transition without executing a guest or touching user data.
fn linux_installer(d: &Temp) -> String {
    fs::create_dir_all(d.0.root.join("images")).unwrap();
    fs::write(d.0.root.join("images/arch.iso"), b"qa").unwrap();
    d.run(
        "instance_create",
        json!({"kind":"linux","name":"arch","iso":"arch.iso"}),
    );
    d.list()["volumes"]["arch-os"]["id"]
        .as_str()
        .unwrap()
        .to_owned()
}
fn offline_install(d: &Temp, id: &str, legacy: bool, code: bool) {
    let path = d.0.root.join("state.json");
    let mut state: Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    let vm = &mut state["instances"]["arch"];
    if legacy {
        vm.as_object_mut().unwrap().remove("boot");
    } else {
        vm["boot"]["stage"] = json!("installing");
    }
    fs::write(&path, serde_json::to_vec(&state).unwrap()).unwrap();
    let mut sector = [0u8; 512];
    if code {
        sector[..64].fill(0x90);
    }
    sector[450] = 0x83;
    sector[454] = 1;
    sector[458] = 10;
    sector[510..].copy_from_slice(&[0x55, 0xaa]);
    OpenOptions::new()
        .write(true)
        .open(d.0.root.join("disks").join(format!("{id}.raw")))
        .unwrap()
        .write_all(&sector)
        .unwrap();
}
#[test]
fn legacy_arch_review_finish_recover_and_continue() {
    let d = Temp::new();
    let id = linux_installer(&d);
    let plan = || d.run("instance_plan", json!({"name":"arch"}))["args"].to_string();
    assert!(plan().contains("order=c,once=d"));
    offline_install(&d, &id, true, true);
    let vm = &d.list()["instances"]["arch"];
    assert_eq!(vm["boot"]["stage"], "pending");
    assert_eq!(vm["iso"], "arch.iso");
    assert!(!plan().contains("once=d"));
    let op = |action: &str| {
        d.run(
            "instance_optical",
            json!({"name":"arch","operation":action,"if_disk_id":id,"expected_iso":"arch.iso"}),
        )
    };
    assert_eq!(op("continue")["boot"]["stage"], "waiting");
    assert_eq!(d.list()["instances"]["arch"]["boot"]["stage"], "waiting");
    assert!(plan().contains("order=c,once=d"));
    offline_install(&d, &id, false, true);
    assert_eq!(d.list()["instances"]["arch"]["boot"]["stage"], "pending");
    assert_eq!(op("finish")["previous_iso"], "arch.iso");
    let vm = &d.list()["instances"]["arch"];
    assert!(vm["iso"].is_null());
    assert_eq!(vm["boot"]["stage"], "installed");
    assert!(
        plan().contains("ide-cd,id=violet-optical,drive=violetcd") && !plan().contains("arch.iso")
    );
    assert_eq!(fs::read(d.0.root.join("images/arch.iso")).unwrap(), b"qa");
    d.run("instance_optical",json!({"name":"arch","operation":"mount","iso":"arch.iso","expected_iso":"","if_disk_id":id,"next_boot":"cdrom"}));
    for _ in 0..2 {
        assert!(plan().contains("order=c,once=d"));
    }
    assert_eq!(op("status")["boot"]["next"], "cdrom");
}
#[test]
fn empty_disk_and_partition_table_alone_never_trigger_ejection() {
    let d = Temp::new();
    let id = linux_installer(&d);
    d.run(
        "instance_settings",
        json!({"name":"arch","cpu":2,"memory_mib":2048,"after_install":"auto"}),
    );
    offline_install(&d, &id, false, false);
    let vm = &d.list()["instances"]["arch"];
    assert_eq!(vm["boot"]["stage"], "waiting");
    assert_eq!(vm["iso"], "arch.iso");
    offline_install(&d, &id, true, false);
    assert_eq!(d.list()["instances"]["arch"]["boot"]["stage"], "waiting");
}
#[test]
fn automatic_and_keep_media_policies_survive_restart() {
    for policy in ["auto", "keep"] {
        let d = Temp::new();
        let id = linux_installer(&d);
        d.run(
            "instance_settings",
            json!({"name":"arch","cpu":2,"memory_mib":2048,"after_install":policy}),
        );
        offline_install(&d, &id, false, true);
        for _ in 0..2 {
            let vm = &d.list()["instances"]["arch"];
            assert_eq!(vm["boot"]["stage"], "installed");
            assert_eq!(vm["iso"].is_null(), policy == "auto");
            assert_eq!(vm["boot"]["after"], policy);
        }
    }
}
#[test]
fn stale_optical_actions_and_unsafe_mounts_do_not_change_media() {
    let d = Temp::new();
    let id = linux_installer(&d);
    for extra in [
        json!({"if_disk_id":"wrong"}),
        json!({"expected_iso":"other.iso"}),
        json!({"if_birth":"123"}),
        json!({"operation":"mount","iso":"../arch.iso"}),
        json!({"operation":"mount","iso":"missing.iso"}),
        json!({"operation":"review"}),
        json!({"operation":"next","next_boot":"bad"}),
    ] {
        let mut a = json!({"name":"arch","operation":"finish","if_disk_id":id});
        a.as_object_mut()
            .unwrap()
            .extend(extra.as_object().unwrap().clone());
        assert!(d.0.call("instance_optical", a).is_err());
    }
    assert_eq!(d.list()["instances"]["arch"]["iso"], "arch.iso");
}
#[test]
fn rescue_and_custom_live_media_repeat_without_review_and_android_is_excluded() {
    let d = Temp::new();
    d.run(
        "instance_create",
        json!({"name":"rescue","kind":"linux","iso":"systemrescue-12.iso"}),
    );
    d.run(
        "instance_create",
        json!({"name":"custom","kind":"linux","iso":"custom.iso","media_mode":"live"}),
    );
    for name in ["rescue", "custom"] {
        assert_eq!(d.list()["instances"][name]["boot"]["stage"], "live");
        assert!(
            d.run("instance_plan", json!({"name":name}))["args"]
                .to_string()
                .contains("order=dc")
        );
    }
    d.run(
        "instance_create",
        json!({"name":"phone","kind":"android","iso":"android.iso"}),
    );
    assert!(d.list()["instances"]["phone"]["boot"].is_null());
    assert!(
        d.0.call(
            "instance_settings",
            json!({"name":"phone","cpu":2,"memory_mib":2048,"boot_order":"disk"})
        )
        .is_err()
    );
    assert!(
        !d.run("instance_plan", json!({"name":"phone"}))["args"]
            .to_string()
            .contains("violetcd")
    );
}

#[test]
fn managed_install_and_format_use_batch_media_without_interactive_boot_state() {
    let d = Temp::new();
    for (op, params) in [
        (
            "instance_create",
            json!({"name":"managed","kind":"linux","profile":"alpine","iso":"missing-alpine.iso","memory_mib":2048}),
        ),
        (
            "volume_create",
            json!({"volume":"scratch","kind":"data","size_gib":1,"ext4_iso":"missing-alpine.iso"}),
        ),
    ] {
        let err = d.0.call(op, params).unwrap_err().to_string();
        assert!(err.contains("ISO missing-alpine.iso"), "{err}");
        assert_eq!(d.list()["volumes"], json!({}));
        assert_eq!(d.list()["instances"], json!({}));
    }
}
