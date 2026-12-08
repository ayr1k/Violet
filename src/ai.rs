//! Persistent queue for the restricted AI MCP endpoint. Each task gets a fresh,
//! private Store, so provisioning can never lock the user's interactive library.
use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use std::{
    io::{Read, Seek, SeekFrom},
    os::windows::process::CommandExt,
    process::{Command, Stdio},
    time::{Duration, SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::System::Threading::{BELOW_NORMAL_PRIORITY_CLASS, CREATE_NO_WINDOW};

#[path = "ai_runner.rs"]
mod runner;

const LIMIT: usize = 8;
const LOG_BYTES: usize = 16 * 1024;
const ARTIFACT_CHUNK: u64 = 64 * 1024;
const MAX_INLINE: usize = 256 * 1024;
const START_GRACE_MS: u64 = 20_000;

#[derive(Debug, Serialize, Deserialize, PartialEq, Eq)]
struct Spec {
    title: String,
    command: String,
    setup: String,
    input_file: Option<String>,
    input_base64: Option<String>,
    artifact_name: String,
    cpu: u64,
    memory_mib: u64,
    timeout: u64,
    nat: bool,
    media_download: bool,
}

#[derive(Clone, Copy, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
enum Phase {
    Queued,
    Preparing,
    Booting,
    Configuring,
    Running,
    Collecting,
    Stopping,
    Succeeded,
    Failed,
    Cancelled,
    Interrupted,
}

impl Phase {
    fn finished(self) -> bool {
        matches!(
            self,
            Self::Succeeded | Self::Failed | Self::Cancelled | Self::Interrupted
        )
    }
}

#[derive(Debug, Serialize, Deserialize)]
struct Artifact {
    name: String,
    bytes: u64,
    sha256: String,
}

#[derive(Debug, Serialize, Deserialize)]
struct Record {
    id: String,
    title: String,
    instance: String,
    phase: Phase,
    created: u64,
    updated: u64,
    exit_code: Option<u8>,
    error: Option<String>,
    log_tail: String,
    artifact: Option<Artifact>,
}

struct Job {
    dir: Store,
    record: Record,
}

fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis() as u64
}

fn enabled(key: &str) -> bool {
    std::env::var(key).is_ok_and(|v| v == "1")
}

fn id_ok(id: &str) -> bool {
    id.len() == 32
        && id
            .bytes()
            .all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c))
}

fn safe_dir(parent: &Path, name: &str, create: bool) -> Result<PathBuf> {
    let dir = parent.join(name);
    if create {
        match fs::create_dir(&dir) {
            Ok(()) => {}
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => {}
            Err(e) => return Err(e.into()),
        }
    }
    let meta = dir.symlink_metadata()?;
    ensure!(
        meta.is_dir()
            && !meta.is_symlink()
            && dir.canonicalize()?.parent() == Some(parent.canonicalize()?.as_path()),
        "invalid AI task directory"
    );
    Ok(dir)
}

fn lock_file(path: &Path) -> Result<File> {
    Ok(OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(path)?)
}

fn read_json<T: serde::de::DeserializeOwned>(path: &Path) -> Result<T> {
    let file = File::open(path)?;
    ensure!(
        file.metadata()?.len() <= 512 * 1024,
        "invalid AI task metadata"
    );
    Ok(serde_json::from_reader(file)?)
}

impl Job {
    fn open(root: &Path, id: &str) -> Result<Self> {
        ensure!(id_ok(id), "expected a 32-digit lowercase hex task ID");
        let directory = safe_dir(root, id, false)?;
        let record: Record = read_json(&directory.join("task.json"))?;
        ensure!(record.id == id, "AI task ID mismatch");
        Ok(Self {
            dir: Store { root: directory },
            record,
        })
    }

    fn save(&mut self) -> Result<()> {
        self.record.updated = now();
        self.dir
            .write_atomic("task.json", &serde_json::to_vec(&self.record)?)
    }

    fn phase(&mut self, phase: Phase) -> Result<()> {
        self.record.phase = phase;
        self.save()
    }

    fn cancelled(&self) -> bool {
        self.dir.root.join("cancel").is_file()
    }

    fn check_cancel(&self) -> Result<()> {
        ensure!(!self.cancelled(), "task cancellation requested");
        Ok(())
    }

    fn refresh(&mut self) -> Result<()> {
        if self.record.phase.finished()
            || (self.record.phase == Phase::Queued
                && now().saturating_sub(self.record.created) < START_GRACE_MS)
        {
            return Ok(());
        }
        let lock = lock_file(&self.dir.root.join("worker.lock"))?;
        match lock.try_lock() {
            Ok(()) => {
                // The worker could have published a terminal result just before
                // releasing the lock. Re-read it before marking a crash.
                self.record = read_json(&self.dir.root.join("task.json"))?;
                if !self.record.phase.finished() {
                    self.record.error = Some("后台进程中断。可提交新任务重新执行。".into());
                    self.phase(Phase::Interrupted)?;
                }
                Ok(())
            }
            Err(fs::TryLockError::WouldBlock) => Ok(()),
            Err(fs::TryLockError::Error(e)) => Err(e.into()),
        }
    }

    fn status(&self, include_log: bool) -> Value {
        let mut status = json!(&self.record);
        if !include_log {
            status.as_object_mut().unwrap().remove("log_tail");
        }
        status["cancel_requested"] = json!(self.cancelled() && !self.record.phase.finished());
        status["terminal"] = json!(self.record.phase.finished());
        if let Some(artifact) = &self.record.artifact {
            status["artifact"]["path"] =
                json!(self.dir.root.join("artifacts").join(&artifact.name));
        }
        status
    }
}

fn recent(root: &Path) -> Result<Vec<Job>> {
    let mut jobs = Vec::new();
    for entry in fs::read_dir(root)? {
        let entry = entry?;
        if !entry.file_type()?.is_dir() {
            continue;
        }
        let id = entry.file_name().to_string_lossy().into_owned();
        if !id_ok(&id) || !entry.path().join("task.json").is_file() {
            continue;
        }
        let mut job = Job::open(root, &id)?;
        job.refresh()?;
        jobs.push(job);
    }
    jobs.sort_by(|a, b| (b.record.created, &b.record.id).cmp(&(a.record.created, &a.record.id)));
    Ok(jobs)
}

fn parse_spec(a: &Value) -> Result<Spec> {
    let title = string(a, "title")?.trim();
    ensure!(
        !title.is_empty() && title.chars().count() <= 100 && !title.chars().any(char::is_control),
        "title: use 1..100 printable characters"
    );
    let command = string(a, "command")?;
    let setup = a["setup"].as_str().unwrap_or("");
    ensure!(
        !command.trim().is_empty()
            && [command, setup]
                .iter()
                .all(|s| s.len() <= 8192 && !s.contains('\0')),
        "command and setup must each be at most 8192 bytes"
    );
    let input_file = a["input_file"].as_str();
    let input_base64 = a["input_base64"].as_str();
    ensure!(
        input_file.is_none() || input_base64.is_none(),
        "choose one input type"
    );
    if let Some(name) = input_file {
        transfer::valid_leaf(name)?;
    }
    if let Some(b64) = input_base64 {
        ensure!(
            b64.len() <= MAX_INLINE.div_ceil(3) * 4,
            "inline input too large"
        );
        let data = STANDARD.decode(b64).context("invalid input_base64")?;
        ensure!(
            (1..=MAX_INLINE).contains(&data.len()),
            "inline input: 1 byte..256 KiB"
        );
    }
    let artifact_name = a["artifact_name"].as_str().unwrap_or("result.bin");
    valid_artifact_name(artifact_name)?;
    let cpu = number(a, "cpu", 2)?;
    let memory_mib = number(a, "memory_mib", 1024)?;
    let timeout = number(a, "timeout", 600)?;
    ensure!(
        (1..=4).contains(&cpu) && (1024..=4096).contains(&memory_mib),
        "AI tasks support 1..4 vCPUs and 1024..4096 MiB RAM"
    );
    ensure!(
        (1..=3600).contains(&timeout),
        "task timeout: 1..3600 seconds"
    );
    let nat = a["network"] == "nat";
    ensure!(
        !nat || enabled("VIOLET_AI_NETWORK"),
        "this MCP connection permits offline guests only"
    );
    Ok(Spec {
        title: title.into(),
        command: command.into(),
        setup: setup.into(),
        input_file: input_file.map(str::to_owned),
        input_base64: input_base64.map(str::to_owned),
        artifact_name: artifact_name.into(),
        cpu,
        memory_mib,
        timeout,
        nat,
        media_download: enabled("VIOLET_AI_DOWNLOAD"),
    })
}

fn valid_artifact_name(name: &str) -> Result<()> {
    transfer::valid_leaf(name)?;
    let stem = name
        .split('.')
        .next()
        .unwrap_or("")
        .trim_end()
        .to_ascii_uppercase();
    let reserved_port = ["COM", "LPT"].iter().any(|prefix| {
        stem.strip_prefix(prefix).is_some_and(|tail| {
            matches!(
                tail,
                "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
            )
        })
    });
    ensure!(
        !matches!(
            stem.as_str(),
            "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
        ) && !reserved_port,
        "reserved Windows artifact name"
    );
    Ok(())
}

fn submit(store: &Store, root: &Path, a: &Value) -> Result<Value> {
    let id = string(a, "request_id")?;
    ensure!(id_ok(id), "request_id must be 32 lowercase hex digits");
    let spec = parse_spec(a)?;
    let lock = lock_file(&root.join("submit.lock"))?;
    lock.lock()?;
    let directory = root.join(id);
    if directory.join("task.json").exists() {
        let mut job = Job::open(root, id)?;
        let previous: Spec = read_json(&job.dir.root.join("request.json"))?;
        ensure!(
            previous == spec,
            "request_id already used for a different task"
        );
        job.refresh()?;
        return Ok(job.status(false));
    }
    ensure!(
        recent(root)?
            .iter()
            .filter(|j| !j.record.phase.finished())
            .count()
            < LIMIT,
        "AI task queue is full"
    );
    let directory = safe_dir(root, id, true)?;
    let stamp = now();
    let mut job = Job {
        dir: Store { root: directory },
        record: Record {
            id: id.into(),
            title: spec.title.clone(),
            instance: format!("ai-{id}"),
            phase: Phase::Queued,
            created: stamp,
            updated: stamp,
            exit_code: None,
            error: None,
            log_tail: String::new(),
            artifact: None,
        },
    };
    job.dir
        .write_atomic("request.json", &serde_json::to_vec(&spec)?)?;
    job.save()?;
    let child = Command::new(std::env::current_exe()?)
        .args(["ai-worker", id])
        .env("VIOLET_HOME", &store.root)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW | BELOW_NORMAL_PRIORITY_CLASS)
        .spawn();
    if let Err(e) = child {
        job.record.error = Some(format!("cannot start AI worker: {e}"));
        job.phase(Phase::Failed)?;
    }
    Ok(job.status(false))
}

fn read_artifact(job: &Job, a: &Value) -> Result<Value> {
    let artifact = job
        .record
        .artifact
        .as_ref()
        .context("no artifact available")?;
    let offset = number(a, "offset", 0)?;
    let limit = number(a, "limit", ARTIFACT_CHUNK)?;
    ensure!(
        offset <= artifact.bytes && (1..=ARTIFACT_CHUNK).contains(&limit),
        "invalid artifact range"
    );
    valid_artifact_name(&artifact.name)?;
    let dir = safe_dir(&job.dir.root, "artifacts", false)?;
    let path = dir.join(&artifact.name);
    let meta = path.symlink_metadata()?;
    ensure!(
        meta.is_file()
            && !meta.is_symlink()
            && path.canonicalize()?.parent() == Some(dir.canonicalize()?.as_path()),
        "invalid task artifact"
    );
    let mut file = File::open(path)?;
    ensure!(
        file.metadata()?.len() == artifact.bytes,
        "artifact size changed"
    );
    file.seek(SeekFrom::Start(offset))?;
    let mut bytes = vec![0; limit.min(artifact.bytes - offset) as usize];
    file.read_exact(&mut bytes)?;
    let next = offset + bytes.len() as u64;
    Ok(
        json!({"name":artifact.name,"bytes":artifact.bytes,"sha256":artifact.sha256,
        "offset":offset,"next_offset":(next < artifact.bytes).then_some(next),
        "base64":STANDARD.encode(bytes)}),
    )
}

pub(super) fn call(store: &Store, op: &str, a: &Value) -> Result<Value> {
    let iso = download::alpine_name()?;
    if op == "ai_capabilities" {
        let host = engine::doctor();
        let cached = store.root.join("images").join(&iso).is_file();
        let can_download = enabled("VIOLET_AI_DOWNLOAD");
        return Ok(
            json!({"version":env!("CARGO_PKG_VERSION"),"engine_ready":host["qemu"].is_string(),
            "whp":host["whp"],"alpine_iso":iso,"media_cached":cached,"media_download":can_download,
            "guest_network":enabled("VIOLET_AI_NETWORK"),"maximum_active":1,"maximum_queued":LIMIT-1,
            "ready":host["qemu"].is_string() && host["whp"] == true && (cached || can_download)}),
        );
    }
    let root = safe_dir(&store.root, "ai-tasks", true)?;
    match op {
        "ai_task_submit" => submit(store, &root, a),
        "ai_task_list" => Ok(json!({"tasks":recent(&root)?.iter().take(40)
            .map(|j| j.status(false)).collect::<Vec<_>>()})),
        _ => {
            let mut job = Job::open(&root, string(a, "task_id")?)?;
            job.refresh()?;
            match op {
                "ai_task_status" => Ok(job.status(true)),
                "ai_task_cancel" => {
                    if !job.record.phase.finished() {
                        OpenOptions::new()
                            .write(true)
                            .create(true)
                            .truncate(false)
                            .open(job.dir.root.join("cancel"))?;
                    }
                    Ok(job.status(false))
                }
                "ai_task_artifact" => read_artifact(&job, a),
                _ => bail!("unknown AI tool"),
            }
        }
    }
}

pub(super) fn worker(store: &Store, id: &str) -> Result<()> {
    let root = safe_dir(&store.root, "ai-tasks", false)?;
    let mut job = Job::open(&root, id)?;
    let own = lock_file(&job.dir.root.join("worker.lock"))?;
    own.try_lock()?;
    // Re-read after acquiring the lock to reject a duplicate worker.
    job = Job::open(&root, id)?;
    if job.record.phase != Phase::Queued {
        return Ok(());
    }
    let queue = lock_file(&root.join("execution.lock"))?;
    while !job.cancelled() {
        match queue.try_lock() {
            Ok(()) => {
                let key = (job.record.created, job.record.id.as_str());
                let earlier = recent(&root)?.into_iter().any(|other| {
                    other.record.phase == Phase::Queued
                        && !other.cancelled()
                        && (other.record.created, other.record.id.as_str()) < key
                });
                if !earlier {
                    break;
                }
                queue.unlock()?;
            }
            Err(fs::TryLockError::WouldBlock) => {}
            Err(fs::TryLockError::Error(e)) => return Err(e.into()),
        }
        std::thread::sleep(Duration::from_millis(250));
    }
    if job.cancelled() {
        return job.phase(Phase::Cancelled);
    }
    let result = (|| {
        let spec: Spec = read_json(&job.dir.root.join("request.json"))?;
        runner::run(store, &mut job, &spec)
    })();
    if let Err(e) = result {
        job.record.error = Some(format!("{e:#}"));
        return job.phase(Phase::Failed);
    }
    let phase = if job.cancelled() {
        Phase::Cancelled
    } else if job.record.exit_code == Some(0) {
        Phase::Succeeded
    } else {
        Phase::Failed
    };
    job.phase(phase)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_host_paths_in_input_and_artifact_names() {
        for value in [
            "../test",
            "C:\\test.txt",
            "NUL.md",
            "Lpt1.csv",
            "COM²",
            "a.",
        ] {
            assert!(valid_artifact_name(value).is_err(), "{value}");
        }
        assert!(valid_artifact_name("构建结果.tar.gz").is_ok());
        assert!(
            parse_spec(&json!({"title":"Test","command":"true","input_file":"../secret"})).is_err()
        );
        assert!(
            parse_spec(&json!({"title":"Test","command":"true","input_base64":"abc!"})).is_err()
        );
    }
}
