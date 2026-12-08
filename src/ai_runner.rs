use super::*;
use std::{
    os::windows::io::{FromRawHandle, IntoRawHandle, OwnedHandle},
    time::Instant,
};
use windows_sys::Win32::System::{JobObjects::*, Threading::GetCurrentProcess};

const VM_FOLDER: &str = "vm";
const GUEST_FOLDER: &str = "/root/Violet/ai-task";
const GUEST_OUTPUT: &str = "/root/Violet/ai-task/result";
const WORKSPACE: &str = "/root/Violet/ai-task/work";

fn own_children() -> Result<()> {
    // Only the separate worker enters this Windows job. Its QEMU children all
    // leave with it, even if the worker crashes. Windows closes the handle on
    // process exit, after the worker has persisted its final state.
    unsafe {
        let raw = CreateJobObjectW(std::ptr::null(), std::ptr::null());
        ensure!(
            !raw.is_null(),
            "cannot create AI process job: {}",
            std::io::Error::last_os_error()
        );
        let handle = OwnedHandle::from_raw_handle(raw);
        let mut limits = JOBOBJECT_EXTENDED_LIMIT_INFORMATION::default();
        limits.BasicLimitInformation.LimitFlags =
            JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_PRIORITY_CLASS;
        limits.BasicLimitInformation.PriorityClass = BELOW_NORMAL_PRIORITY_CLASS;
        let ok = SetInformationJobObject(
            raw,
            JobObjectExtendedLimitInformation,
            (&limits as *const JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
            std::mem::size_of_val(&limits) as u32,
        );
        ensure!(
            ok != 0,
            "cannot configure AI process job: {}",
            std::io::Error::last_os_error()
        );
        ensure!(
            AssignProcessToJobObject(raw, GetCurrentProcess()) != 0,
            "cannot isolate AI worker processes: {}",
            std::io::Error::last_os_error()
        );
        let _ = handle.into_raw_handle();
    }
    Ok(())
}

pub(super) fn run(parent: &Store, job: &mut Job, spec: &Spec) -> Result<()> {
    if job.cancelled() {
        return Ok(());
    }
    job.phase(Phase::Preparing)?;
    let host = engine::doctor();
    ensure!(
        host["whp"] == true,
        "Windows Hypervisor Platform is unavailable"
    );
    ensure!(
        host["qemu"].is_string(),
        "prepare QEMU in Violet's Image Center"
    );
    own_children()?;
    let vm_root = safe_dir(&job.dir.root, VM_FOLDER, true)?;
    let vm = Store::open(vm_root)?;
    let result = execute(parent, &vm, job, spec);
    let stopped = shutdown(&vm, job);
    match stopped {
        Ok(()) => {
            // Disposable and uniquely owned by this task. Keep the result and
            // metadata in the parent directory. No existing VM is involved.
            let directory = safe_dir(&job.dir.root, VM_FOLDER, false)?;
            if let Err(e) = fs::remove_dir_all(directory) {
                job.record.error = Some(format!("未能清理临时虚拟机文件。{e}"));
            }
        }
        Err(e) => return Err(e.context("unable to stop private AI instance")),
    }
    if job.cancelled() {
        return Ok(());
    }
    result
}

fn active(vm: &Store, name: &str) -> Result<Option<Instance>> {
    Ok(vm
        .read()?
        .instances
        .remove(name)
        .filter(|instance| instance.run.is_some()))
}

fn execute(parent: &Store, vm: &Store, job: &mut Job, spec: &Spec) -> Result<()> {
    let iso = download::alpine_name()?;
    let images = safe_dir(&parent.root, "images", false)?;
    download::prepare_alpine(
        &images.join(&iso),
        &vm.root.join("images").join(&iso),
        spec.media_download,
        || job.check_cancel(),
    )?;
    job.check_cancel()?;
    let name = job.record.instance.clone();
    vm.call(
        "instance_create",
        json!({"name":name,"kind":"linux","profile":"alpine",
        "iso":iso,"cpu":spec.cpu,"memory_mib":spec.memory_mib,"installed_gib":8}),
    )?;
    if spec.nat {
        vm.call("linux_network", json!({"name":name,"network":"nat"}))?;
    }
    job.check_cancel()?;
    job.phase(Phase::Booting)?;
    vm.call("instance_start", json!({"name":name,"display":"headless"}))?;
    let instance = active(vm, &name)?.context("AI VM exited during boot")?;
    agent::wait_with(&instance, 90, || job.check_cancel())?;
    job.check_cancel()?;
    job.phase(Phase::Configuring)?;
    let input = send_input(parent, vm, &instance, spec)?;
    let script = vm.root.join("inbox").join("run-task.sh");
    fs::write(script, task_script(spec, input.as_deref()))?;
    let sent = agent::send(vm, &instance, "run-task.sh", "run-task.sh", "file")?;
    let runner = string(&sent, "guest_path")?;
    let launch = format!(
        "umask 077; mkdir -p {GUEST_FOLDER} && {{ nohup sh '{}' </dev/null >{GUEST_FOLDER}/log 2>&1 & }}",
        runner,
    );
    job.check_cancel()?;
    let r = agent::exec(&instance, &launch)?;
    ensure!(
        r["code"] == 0,
        "guest rejected task launch: {}",
        r["stdout"]
    );
    observe(&instance, job, spec.timeout)?;
    job.check_cancel()?;
    job.phase(Phase::Collecting)?;
    collect(vm, &instance, job, spec)?;
    Ok(())
}

fn send_input(
    parent: &Store,
    vm: &Store,
    instance: &Instance,
    spec: &Spec,
) -> Result<Option<String>> {
    let dest = vm.root.join("inbox").join("input.bin");
    if let Some(file) = &spec.input_file {
        let (mut source, _, _) = transfer::staged(parent, file)?;
        std::io::copy(&mut source, &mut File::create_new(dest)?)?;
    } else if let Some(data) = &spec.input_base64 {
        fs::write(dest, STANDARD.decode(data)?)?;
    } else {
        return Ok(None);
    }
    let r = agent::send(vm, instance, "input.bin", "input.bin", "file")?;
    Ok(Some(string(&r, "guest_path")?.into()))
}

fn task_script(spec: &Spec, input: Option<&str>) -> String {
    let marker = format!("VIOLET_PAYLOAD_{}", uid());
    let setup = spec.setup.replace("\r\n", "\n");
    let command = spec.command.replace("\r\n", "\n");
    let body = format!(
        "set -e\ncd \"$VIOLET_WORKDIR\"\n{setup}\nprintf 'running\\n' > {GUEST_FOLDER}/phase\n{command}\n"
    );
    include_str!("alpine-ai-task.sh")
        .replace("\r\n", "\n")
        .replace("@MARKER@", &marker)
        .replace("@INPUT@", input.unwrap_or(""))
        .replace("@WORKSPACE@", WORKSPACE)
        .replace("@OUTPUT@", GUEST_OUTPUT)
        .replace("@TASK@", GUEST_FOLDER)
        .replace("@BODY@", &body)
}

fn observe(instance: &Instance, job: &mut Job, timeout: u64) -> Result<()> {
    let start = Instant::now();
    let probe = format!(
        "cd {GUEST_FOLDER} && {{ printf '%s\\n' \"$(cat phase 2>/dev/null)\" \"$(cat exit 2>/dev/null)\"; tail -c {LOG_BYTES} log; }}"
    );
    let mut failures = 0;
    loop {
        job.check_cancel()?;
        ensure!(
            start.elapsed() < Duration::from_secs(timeout),
            "guest task timed out"
        );
        let response = agent::exec(instance, &probe);
        let data = match response {
            Ok(r) if r["code"] == 0 => r,
            failure => {
                failures += 1;
                if failures >= 3 {
                    return match failure {
                        Err(e) => Err(e.context("lost AI guest connection")),
                        Ok(_) => bail!("AI guest task directory is unavailable"),
                    };
                }
                std::thread::sleep(Duration::from_millis(600));
                continue;
            }
        };
        failures = 0;
        let mut output = string(&data, "stdout")?.splitn(3, '\n');
        let phase = if output.next() == Some("running") {
            Phase::Running
        } else {
            Phase::Configuring
        };
        let exit: Option<u8> = output
            .next()
            .filter(|s| !s.is_empty())
            .map(str::parse)
            .transpose()?;
        let log = output.next().unwrap_or_default();
        if phase != job.record.phase || log != job.record.log_tail || exit.is_some() {
            job.record.log_tail = log.into();
            job.record.exit_code = exit;
            job.phase(phase)?;
        }
        if exit.is_some() {
            return Ok(());
        }
        std::thread::sleep(Duration::from_millis(700));
    }
}

fn collect(vm: &Store, instance: &Instance, job: &mut Job, spec: &Spec) -> Result<()> {
    let check = agent::exec(instance, &format!("test -f {GUEST_OUTPUT}"))?;
    if check["code"] == 1 {
        return Ok(());
    }
    ensure!(check["code"] == 0, "could not check for task artifact");
    let r = agent::pull(vm, instance, GUEST_OUTPUT)?;
    let output = safe_dir(&job.dir.root, "artifacts", true)?;
    fs::rename(string(&r, "path")?, output.join(&spec.artifact_name))?;
    job.record.artifact = Some(Artifact {
        name: spec.artifact_name.clone(),
        bytes: number(&r, "bytes", 0)?,
        sha256: string(&r, "sha256")?.into(),
    });
    job.save()
}

fn shutdown(vm: &Store, job: &mut Job) -> Result<()> {
    let name = job.record.instance.clone();
    let Some(instance) = active(vm, &name)? else {
        return Ok(());
    };
    // Finish shutting down even if publishing this intermediate state fails.
    let phase = job.phase(Phase::Stopping);
    if engine::stop(&instance).is_ok() {
        for _ in 0..24 {
            if active(vm, &name)?.is_none() {
                return phase;
            }
            std::thread::sleep(Duration::from_millis(250));
        }
    }
    if let Some(instance) = active(vm, &name)? {
        engine::force_stop(&instance)?;
    }
    for _ in 0..20 {
        if active(vm, &name)?.is_none() {
            return phase;
        }
        std::thread::sleep(Duration::from_millis(250));
    }
    bail!("AI VM did not exit")
}
