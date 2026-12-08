use std::{env, fs, path::PathBuf, process::Command};

fn main() {
    println!("cargo:rerun-if-changed=desktop/Violet.ico");
    println!("cargo:rerun-if-env-changed=RC");
    if env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows")
        || env::var("CARGO_CFG_TARGET_ENV").as_deref() != Ok("msvc")
    {
        return;
    }
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let rc = out.join("violet.rc");
    let res = out.join("violet.res");
    fs::write(&rc, "1 ICON \"desktop/Violet.ico\"\r\n").unwrap();
    let compiler = env::var_os("RC")
        .map(PathBuf::from)
        .or_else(|| {
            let kit = PathBuf::from(env::var_os("ProgramFiles(x86)")?).join("Windows Kits/10/bin");
            fs::read_dir(kit)
                .ok()?
                .flatten()
                .map(|d| d.path().join("x64/rc.exe"))
                .filter(|p| p.is_file())
                .max()
        })
        .unwrap_or_else(|| "rc.exe".into());
    let status = Command::new(compiler)
        .args(["/nologo", "/fo"])
        .arg(&res)
        .arg(&rc)
        .status()
        .expect("Install the Windows SDK or set RC to the path of rc.exe");
    assert!(status.success(), "Failed to compile the Violet icon");
    println!("cargo:rustc-link-arg-bins={}", res.display());
}
