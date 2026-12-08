//! UiHost, found or started (M.ORCH-T4167): the Rust counterpart of the Electron kit's backend supervisor
//! (`@mindattic/electron-main` `backend/`), until the Tauri kit ships its own (M.COMP-T502). A running UiHost is
//! reused from its discovery file when its hello answers; otherwise the exe is started detached, so it outlives this
//! app (docs/electron/architecture.md section 4). The shell never stops a UiHost, and the token never leaves this
//! module's callers on the Rust side: it is not logged and not part of any message here.

use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use base64::Engine;
use futures_util::{SinkExt, StreamExt};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use tauri::Manager;
use tokio_tungstenite::tungstenite::Message;

/// UiHost's app name: its files are in `%LOCALAPPDATA%\MindAttic\Orchestrator` (`UiHostOptions.AppName`).
const APP_NAME: &str = "Orchestrator";
const EXE_STEM: &str = "MindAttic.Orchestrator.UiHost";
const EXE_ENV: &str = "MINDATTIC_UIHOST_EXE";
const INSTALL_FOLDER: &str = "UiHost";
/// From the Tauri project folder, as the Electron app's `devPath` is from its own.
const DEV_PATH: &str = "../MindAttic.Orchestrator.UiHost/bin/{configuration}/net10.0-windows";
const CONFIGURATION: &str = "{configuration}";
const TOKEN_ENV: &str = "MINDATTIC_UIHOST_TOKEN";
const PORT_ENV: &str = "MINDATTIC_UIHOST_PORT";
const DISCOVERY_FILE: &str = "uihost.json";
const TOKEN_FILE: &str = "uihost.token";
/// The socket path of a host whose discovery file names none.
const DEFAULT_PATH: &str = "/bridge";
pub const PROTOCOL_VERSION: i64 = 1;
/// The client role UiHost knows this shell by.
pub const ROLE: &str = "tauri";
const CLOSE_PROTOCOL_MISMATCH: u16 = 4426;

// architecture.md sections 3, 4 and 9 name these as settings (BackendStartTimeoutSeconds, BackendRestartLimit,
// BackendRestartWindowMinutes, UiHelloTimeoutSeconds) with these defaults. No settings code holds them yet, so they
// are constants here, in one place, until it does.
const START_TIMEOUT: Duration = Duration::from_secs(15);
const RESTART_LIMIT: usize = 5;
const RESTART_WINDOW: Duration = Duration::from_secs(10 * 60);
const HELLO_TIMEOUT: Duration = Duration::from_secs(5);
const DISCOVERY_POLL: Duration = Duration::from_millis(200);
const BACKOFF_INITIAL: Duration = Duration::from_millis(500);
const BACKOFF_MAX: Duration = Duration::from_secs(10);
const BACKOFF_JITTER: f64 = 0.3;
#[cfg(not(windows))]
const EXIT_POLL: Duration = Duration::from_secs(2);

/// A UiHost that answered: where it listens and its token. Not `Debug`, so the token can't be printed by accident.
#[derive(Clone)]
pub struct Live {
    pub port: u16,
    pub path: String,
    pub pid: u32,
    pub token: String,
}

impl Live {
    pub fn url(&self) -> String {
        format!("ws://127.0.0.1:{}{}", self.port, self.path)
    }
}

#[derive(Debug, PartialEq)]
enum Stale {
    NoDiscovery,
    Malformed,
    Protocol { min: i64, max: i64 },
    PidGone(u32),
    NoToken,
    TokenMismatch,
}

impl std::fmt::Display for Stale {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Stale::NoDiscovery => write!(f, "no readable {DISCOVERY_FILE}"),
            Stale::Malformed => write!(f, "{DISCOVERY_FILE} is malformed"),
            Stale::Protocol { min, max } => write!(f, "UiHost speaks protocol {min}-{max}, this app needs {PROTOCOL_VERSION}"),
            Stale::PidGone(pid) => write!(f, "host pid {pid} is not running"),
            Stale::NoToken => write!(f, "no readable {TOKEN_FILE}"),
            Stale::TokenMismatch => write!(f, "{TOKEN_FILE} does not match tokenHash"),
        }
    }
}

enum Failure {
    /// The host speaks another protocol version: reported, never retried.
    Protocol(String),
    Other(String),
}

/// The backend the shell is attached to now, if any; `None` while it is starting, restarting or down.
#[derive(Default)]
pub struct Backend {
    current: Mutex<Option<Live>>,
}

impl Backend {
    #[allow(dead_code)]
    pub fn live(&self) -> Option<Live> {
        self.current.lock().ok()?.clone()
    }

    fn set(&self, live: Option<Live>) {
        if let Ok(mut current) = self.current.lock() {
            *current = live;
        }
    }
}

/// Finds or starts UiHost in the background and keeps it found: a host that exits is started again with backoff.
pub fn start(app: &tauri::AppHandle) {
    let backend = Arc::new(Backend::default());
    app.manage(backend.clone());
    tauri::async_runtime::spawn(supervise(backend));
}

fn log(message: &str) {
    eprintln!("[backend] {message}");
}

async fn supervise(backend: Arc<Backend>) {
    let Some(folder) = discovery_folder() else {
        log("The per-user data folder is unknown; UiHost can't be found.");
        return;
    };
    let mut failures: Vec<Instant> = Vec::new();
    loop {
        let how = match launch(&folder).await {
            Ok(live) => {
                let pid = live.pid;
                backend.set(Some(live));
                wait_for_exit(pid).await;
                backend.set(None);
                "its process is gone".to_string()
            }
            Err(Failure::Protocol(why)) => {
                log(&format!("{why}; not retrying."));
                return;
            }
            Err(Failure::Other(why)) => why,
        };
        let now = Instant::now();
        failures.retain(|at| now.duration_since(*at) < RESTART_WINDOW);
        failures.push(now);
        if failures.len() > RESTART_LIMIT {
            log(&format!("UiHost failed ({how}) {} times in {} minutes; not restarting it.", failures.len(), RESTART_WINDOW.as_secs() / 60));
            return;
        }
        let delay = backoff_delay(failures.len(), random_unit());
        log(&format!("UiHost is not available ({how}); trying again in {} ms.", delay.as_millis()));
        tokio::time::sleep(delay).await;
    }
}

async fn launch(folder: &Path) -> Result<Live, Failure> {
    match read_discovery(folder, is_process_alive) {
        Ok(found) => match hello(&found).await {
            Ok(()) => {
                log(&format!("Reusing UiHost (pid {}) on port {}.", found.pid, found.port));
                return Ok(found);
            }
            Err(Failure::Other(why)) => log(&format!("Not reusing a backend: hello to port {} failed: {why}.", found.port)),
            Err(mismatch) => return Err(mismatch),
        },
        Err(stale @ Stale::Protocol { .. }) => return Err(Failure::Protocol(stale.to_string())),
        Err(stale) => log(&format!("Not reusing a backend: {stale}.")),
    }
    let candidates = exe_candidates(std::env::var(EXE_ENV).ok().as_deref(), &app_folder());
    let exe = candidates.iter().find(|path| path.is_file()).ok_or_else(|| {
        let searched: Vec<String> = candidates.iter().map(|path| path.display().to_string()).collect();
        Failure::Other(format!("UiHost was not found. Searched: {}", searched.join("; ")))
    })?;
    log(&format!("Starting {}.", exe.display()));
    let token = new_token().map_err(Failure::Other)?;
    let hash = token_hash(&token);
    let mut child = detached(exe, &token).spawn().map_err(|error| Failure::Other(format!("UiHost could not start: {error}")))?;
    let deadline = Instant::now() + START_TIMEOUT;
    loop {
        if let Ok(found) = read_discovery(folder, is_process_alive) {
            if found.pid == child.id() && token_hash(&found.token) == hash {
                log(&format!("UiHost is listening on 127.0.0.1:{} (pid {}).", found.port, found.pid));
                return Ok(found);
            }
        }
        if let Ok(Some(status)) = child.try_wait() {
            return Err(Failure::Other(format!("UiHost exited before it was ready ({status})")));
        }
        if Instant::now() >= deadline {
            // Only a host this call started and that never became ready is ended here.
            let _ = child.kill();
            return Err(Failure::Other("UiHost did not write its discovery file in time".into()));
        }
        tokio::time::sleep(DISCOVERY_POLL).await;
    }
}

/// Detached, with no console and no inherited handles, so the host outlives this app. The token goes in the
/// environment, never in an argument.
fn detached(exe: &Path, token: &str) -> Command {
    let mut command = Command::new(exe);
    command.env(TOKEN_ENV, token).env_remove(PORT_ENV).stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null());
    if let Some(folder) = exe.parent() {
        command.current_dir(folder);
    }
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NEW_PROCESS_GROUP: u32 = 0x0000_0200;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        command.creation_flags(CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW);
    }
    command
}

/// The `session.hello` this shell sends for itself, with the token.
fn hello_frame(token: &str) -> String {
    json!({
        "jsonrpc": "2.0",
        "id": 1,
        "method": "session.hello",
        "params": {
            "token": token,
            "protocolVersion": PROTOCOL_VERSION,
            "client": "tauri-shell",
            "clientVersion": env!("CARGO_PKG_VERSION"),
            "capabilities": [],
            "role": ROLE,
        },
    })
    .to_string()
}

/// Opens the host's socket, sends hello and closes again. A 4426 close is a protocol mismatch.
async fn hello(live: &Live) -> Result<(), Failure> {
    let answer = async {
        let (mut socket, _) = tokio_tungstenite::connect_async(live.url()).await.map_err(|error| Failure::Other(error.to_string()))?;
        socket.send(Message::text(hello_frame(&live.token))).await.map_err(|error| Failure::Other(error.to_string()))?;
        while let Some(message) = socket.next().await {
            match message.map_err(|error| Failure::Other(error.to_string()))? {
                Message::Text(text) => {
                    let answer: Value = serde_json::from_str(text.as_str()).unwrap_or(Value::Null);
                    if answer.get("id") != Some(&json!(1)) {
                        continue;
                    }
                    let _ = socket.close(None).await;
                    return match answer.get("error") {
                        None => Ok(()),
                        Some(error) => Err(Failure::Other(error.get("message").and_then(Value::as_str).unwrap_or("hello was refused").to_string())),
                    };
                }
                Message::Close(Some(frame)) if u16::from(frame.code) == CLOSE_PROTOCOL_MISMATCH => {
                    return Err(Failure::Protocol(format!("UiHost speaks another protocol version ({}), this app needs {PROTOCOL_VERSION}", frame.reason.as_str())));
                }
                Message::Close(frame) => {
                    return Err(Failure::Other(format!("closed with code {}", frame.map_or(1005, |frame| u16::from(frame.code)))));
                }
                _ => {}
            }
        }
        Err(Failure::Other("closed before hello was answered".into()))
    };
    tokio::time::timeout(HELLO_TIMEOUT, answer).await.unwrap_or_else(|_| Err(Failure::Other("hello timed out".into())))
}

fn discovery_folder() -> Option<PathBuf> {
    let home = || std::env::var_os(if cfg!(windows) { "USERPROFILE" } else { "HOME" }).map(PathBuf::from);
    let data = if cfg!(windows) {
        std::env::var_os("LOCALAPPDATA").map(PathBuf::from).or_else(|| Some(home()?.join("AppData").join("Local")))
    } else if cfg!(target_os = "macos") {
        Some(home()?.join("Library").join("Application Support"))
    } else {
        std::env::var_os("XDG_DATA_HOME").map(PathBuf::from).or_else(|| Some(home()?.join(".local").join("share")))
    };
    Some(data?.join("MindAttic").join(APP_NAME))
}

fn app_folder() -> PathBuf {
    std::env::current_exe().ok().and_then(|exe| exe.parent().map(Path::to_path_buf)).unwrap_or_default()
}

/// The paths searched for UiHost's exe, in order: `MINDATTIC_UIHOST_EXE` alone when set; else beside the app, the
/// installed `UiHost` folder next to the app's, `resources/backend`, then, for an exe run from cargo's `target`
/// folder, UiHost's own bin (Debug first for a debug build, Release first otherwise).
fn exe_candidates(given: Option<&str>, app_folder: &Path) -> Vec<PathBuf> {
    if let Some(given) = given.filter(|given| !given.is_empty()) {
        return vec![PathBuf::from(given)];
    }
    let file_name = format!("{EXE_STEM}{}", std::env::consts::EXE_SUFFIX);
    let mut candidates = vec![
        app_folder.join(&file_name),
        app_folder.join("..").join(INSTALL_FOLDER).join(&file_name),
        app_folder.join("resources").join("backend").join(&file_name),
    ];
    let profile = app_folder.file_name().and_then(|name| name.to_str()).unwrap_or_default();
    let under_target = app_folder.parent().and_then(Path::file_name).is_some_and(|name| name == "target");
    if under_target {
        // target/<profile> is in src-tauri, which is in the project folder.
        let project = app_folder.join("..").join("..").join("..");
        let configurations = if profile == "debug" { ["Debug", "Release"] } else { ["Release", "Debug"] };
        candidates.extend(configurations.iter().map(|configuration| project.join(DEV_PATH.replace(CONFIGURATION, configuration)).join(&file_name)));
    }
    candidates
}

/// Reads `uihost.json` and `uihost.token`. Stale when either is missing or unreadable, the host's protocol range
/// excludes this shell's, its pid is not running, or the token does not hash to `tokenHash`.
fn read_discovery(folder: &Path, alive: impl Fn(u32) -> bool) -> Result<Live, Stale> {
    let text = std::fs::read_to_string(folder.join(DISCOVERY_FILE)).map_err(|_| Stale::NoDiscovery)?;
    let file: Value = serde_json::from_str(&text).map_err(|_| Stale::NoDiscovery)?;
    let int = |key: &str| file.get(key).and_then(Value::as_i64).ok_or(Stale::Malformed);
    let (max, min) = (int("protocolVersion")?, int("minProtocolVersion")?);
    let pid = u32::try_from(int("pid")?).map_err(|_| Stale::Malformed)?;
    let port = u16::try_from(int("port")?).ok().filter(|port| *port > 0).ok_or(Stale::Malformed)?;
    let hash = file.get("tokenHash").and_then(Value::as_str).ok_or(Stale::Malformed)?;
    let path = match file.get("path") {
        None => DEFAULT_PATH,
        Some(path) => path.as_str().filter(|path| path.starts_with('/')).ok_or(Stale::Malformed)?,
    };
    if PROTOCOL_VERSION < min || PROTOCOL_VERSION > max {
        return Err(Stale::Protocol { min, max });
    }
    if !alive(pid) {
        return Err(Stale::PidGone(pid));
    }
    let token = std::fs::read_to_string(folder.join(TOKEN_FILE)).map_err(|_| Stale::NoToken)?;
    if !same_bytes(token_hash(&token).as_bytes(), hash.as_bytes()) {
        return Err(Stale::TokenMismatch);
    }
    Ok(Live { port, path: path.to_string(), pid, token })
}

/// `sha256:<lowercase hex>` of the token's UTF-8 bytes.
fn token_hash(token: &str) -> String {
    let hex: String = Sha256::digest(token.as_bytes()).iter().map(|byte| format!("{byte:02x}")).collect();
    format!("sha256:{hex}")
}

/// Compares in time that depends on the length only.
fn same_bytes(left: &[u8], right: &[u8]) -> bool {
    left.len() == right.len() && left.iter().zip(right).fold(0u8, |difference, (a, b)| difference | (a ^ b)) == 0
}

/// A per-launch token: 32 bytes from the system's generator, base64url without padding.
fn new_token() -> Result<String, String> {
    let mut bytes = [0u8; 32];
    getrandom::fill(&mut bytes).map_err(|error| format!("No random bytes for the token: {error}"))?;
    Ok(base64::engine::general_purpose::URL_SAFE_NO_PAD.encode(bytes))
}

fn random_unit() -> f64 {
    let mut bytes = [0u8; 4];
    match getrandom::fill(&mut bytes) {
        Ok(()) => f64::from(u32::from_le_bytes(bytes)) / f64::from(u32::MAX),
        Err(_) => 0.5,
    }
}

/// The wait before retry `attempt` (1-based): doubling from the initial delay to the cap, with symmetric jitter.
fn backoff_delay(attempt: usize, random: f64) -> Duration {
    let doublings = u32::try_from(attempt.saturating_sub(1)).unwrap_or(u32::MAX).min(16);
    let base = BACKOFF_INITIAL.saturating_mul(2u32.pow(doublings)).min(BACKOFF_MAX);
    base.mul_f64(1.0 - BACKOFF_JITTER + 2.0 * BACKOFF_JITTER * random.clamp(0.0, 1.0)).min(BACKOFF_MAX)
}

#[cfg(windows)]
fn is_process_alive(pid: u32) -> bool {
    use windows::Win32::Foundation::{CloseHandle, ERROR_ACCESS_DENIED, STILL_ACTIVE};
    use windows::Win32::System::Threading::{GetExitCodeProcess, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION};
    if pid == 0 {
        return false;
    }
    // SAFETY: the handle is used only here and closed before returning.
    unsafe {
        match OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) {
            Ok(handle) => {
                let mut code = 0u32;
                let running = GetExitCodeProcess(handle, &mut code).is_ok() && code == STILL_ACTIVE.0 as u32;
                let _ = CloseHandle(handle);
                running
            }
            Err(error) => error.code() == ERROR_ACCESS_DENIED.to_hresult(),
        }
    }
}

#[cfg(not(windows))]
fn is_process_alive(pid: u32) -> bool {
    pid != 0 && Command::new("kill").args(["-0", &pid.to_string()]).stderr(Stdio::null()).status().is_ok_and(|status| status.success())
}

/// Returns once the process is gone. On Windows it waits on the process itself, so nothing polls.
#[cfg(windows)]
async fn wait_for_exit(pid: u32) {
    use windows::Win32::Foundation::CloseHandle;
    use windows::Win32::System::Threading::{OpenProcess, WaitForSingleObject, INFINITE, PROCESS_SYNCHRONIZE};
    let _ = tauri::async_runtime::spawn_blocking(move || {
        // SAFETY: the handle is used only on this thread and closed before returning.
        unsafe {
            if let Ok(handle) = OpenProcess(PROCESS_SYNCHRONIZE, false, pid) {
                WaitForSingleObject(handle, INFINITE);
                let _ = CloseHandle(handle);
            }
        }
    })
    .await;
}

#[cfg(not(windows))]
async fn wait_for_exit(pid: u32) {
    while is_process_alive(pid) {
        tokio::time::sleep(EXIT_POLL).await;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn folder(name: &str) -> PathBuf {
        let folder = std::env::temp_dir().join(format!("mindattic-tauri-backend-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(&folder).unwrap();
        folder
    }

    fn discovery(hash: &str) -> Value {
        json!({ "protocolVersion": 1, "minProtocolVersion": 1, "host": "MindAttic.Orchestrator.UiHost", "hostVersion": "1.0.0", "pid": 4242,
            "startedAt": "2026-12-08T00:00:00Z", "port": 50123, "path": "/ui", "epoch": "e", "tokenHash": hash })
    }

    fn write(folder: &Path, file: Option<&Value>, token: Option<&str>) {
        if let Some(file) = file {
            std::fs::write(folder.join(DISCOVERY_FILE), file.to_string()).unwrap();
        }
        if let Some(token) = token {
            std::fs::write(folder.join(TOKEN_FILE), token).unwrap();
        }
    }

    fn stale(folder: &Path, alive: bool) -> Stale {
        read_discovery(folder, |_| alive).err().expect("the discovery should be stale")
    }

    #[test]
    fn the_given_exe_is_the_only_candidate() {
        let app = Path::new("C:/repo/src-tauri/target/debug");
        assert_eq!(exe_candidates(Some("D:/x/UiHost.exe"), app), vec![PathBuf::from("D:/x/UiHost.exe")]);
        assert!(exe_candidates(Some(""), app).len() > 1);
    }

    #[test]
    fn an_installed_app_looks_beside_itself_then_the_uihost_folder_then_resources() {
        let app = Path::new("R:/Apps/MindAttic.Orchestrator/Tauri");
        let name = format!("{EXE_STEM}{}", std::env::consts::EXE_SUFFIX);
        assert_eq!(
            exe_candidates(None, app),
            vec![app.join(&name), app.join("..").join("UiHost").join(&name), app.join("resources").join("backend").join(&name)]
        );
    }

    #[test]
    fn a_debug_build_under_target_adds_the_dev_bin_debug_first() {
        let app = Path::new("C:/repo/src/MindAttic.Orchestrator.Tauri/src-tauri/target/debug");
        let candidates = exe_candidates(None, app);
        let dev: Vec<String> = candidates[3..].iter().map(|path| path.to_string_lossy().replace('\\', "/")).collect();
        assert_eq!(dev.len(), 2);
        assert!(dev[0].contains("target/debug/../../../../MindAttic.Orchestrator.UiHost/bin/Debug/net10.0-windows/"));
        assert!(dev[1].contains("/bin/Release/net10.0-windows/"));
    }

    #[test]
    fn a_release_build_under_target_tries_release_first() {
        let candidates = exe_candidates(None, Path::new("C:/repo/src-tauri/target/release"));
        assert!(candidates[3].to_string_lossy().contains("Release"));
        assert!(candidates[4].to_string_lossy().contains("Debug"));
    }

    #[test]
    fn a_current_discovery_gives_the_port_path_pid_and_token() {
        let folder = folder("current");
        write(&folder, Some(&discovery(&token_hash("secret"))), Some("secret"));
        let live = read_discovery(&folder, |pid| pid == 4242).expect("the discovery should be current");
        assert_eq!((live.port, live.path.as_str(), live.pid, live.token.as_str()), (50123, "/ui", 4242, "secret"));
        assert_eq!(live.url(), "ws://127.0.0.1:50123/ui");
    }

    #[test]
    fn a_discovery_without_a_path_is_the_bridge_path() {
        let folder = folder("no-path");
        let mut file = discovery(&token_hash("secret"));
        file.as_object_mut().unwrap().remove("path");
        write(&folder, Some(&file), Some("secret"));
        assert_eq!(read_discovery(&folder, |_| true).ok().map(|live| live.path), Some(DEFAULT_PATH.to_string()));
    }

    #[test]
    fn missing_or_unreadable_files_are_stale() {
        let folder = folder("missing");
        assert_eq!(stale(&folder, true), Stale::NoDiscovery);
        std::fs::write(folder.join(DISCOVERY_FILE), "{ not json").unwrap();
        assert_eq!(stale(&folder, true), Stale::NoDiscovery);
        write(&folder, Some(&discovery(&token_hash("secret"))), None);
        assert_eq!(stale(&folder, true), Stale::NoToken);
    }

    #[test]
    fn a_malformed_discovery_is_stale() {
        let folder = folder("malformed");
        for (key, value) in [("port", json!(0)), ("port", json!(70000)), ("pid", json!("x")), ("path", json!("ui")), ("tokenHash", json!(1))] {
            let mut file = discovery(&token_hash("secret"));
            file[key] = value;
            write(&folder, Some(&file), Some("secret"));
            assert_eq!(stale(&folder, true), Stale::Malformed, "{key}");
        }
    }

    #[test]
    fn a_dead_pid_a_swapped_token_and_another_protocol_are_stale() {
        let folder = folder("stale");
        write(&folder, Some(&discovery(&token_hash("secret"))), Some("secret"));
        assert_eq!(stale(&folder, false), Stale::PidGone(4242));
        write(&folder, None, Some("another"));
        assert_eq!(stale(&folder, true), Stale::TokenMismatch);
        let mut file = discovery(&token_hash("secret"));
        file["protocolVersion"] = json!(3);
        file["minProtocolVersion"] = json!(2);
        write(&folder, Some(&file), Some("secret"));
        assert_eq!(stale(&folder, true), Stale::Protocol { min: 2, max: 3 });
    }

    #[test]
    fn the_token_hash_is_prefixed_lowercase_sha256() {
        assert_eq!(token_hash("abc"), "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    #[test]
    fn backoff_doubles_to_the_cap_with_jitter() {
        assert_eq!(backoff_delay(1, 0.5), BACKOFF_INITIAL);
        assert_eq!(backoff_delay(2, 0.5), BACKOFF_INITIAL * 2);
        assert_eq!(backoff_delay(1, 0.0), BACKOFF_INITIAL.mul_f64(1.0 - BACKOFF_JITTER));
        assert_eq!(backoff_delay(40, 1.0), BACKOFF_MAX);
    }
}
