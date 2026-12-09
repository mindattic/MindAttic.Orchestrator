//! While the Tauri app is the default UI (M.ORCH-T4177), it is the OS handler for orchestrator:// links and starts at
//! login, as Electron registers its protocol only while MINDATTIC_ORCHESTRATOR_ELECTRON_DEFAULT_UI is on (M.ORCH-T4033).
//! Off by default, so WPF or Electron keep the links until the owner turns this variable on; nothing is unregistered.
//! The links themselves always route (tauriDeepLinks.ts).

/// The variable that makes this app the default UI: 1, true, yes or on, any case.
pub const DEFAULT_UI_ENV: &str = "MINDATTIC_ORCHESTRATOR_TAURI_DEFAULT_UI";

/// Whether `value` turns it on.
pub fn is_default_ui(value: Option<&str>) -> bool {
    matches!(value.map(|v| v.trim().to_ascii_lowercase()).as_deref(), Some("1" | "true" | "yes" | "on"))
}

/// Registers this exe for orchestrator:// and at login when the variable says it is the default UI; failures are
/// written to stderr and otherwise ignored, so the app starts either way.
pub fn register() {
    if !is_default_ui(std::env::var(DEFAULT_UI_ENV).ok().as_deref()) {
        return;
    }
    #[cfg(windows)]
    if let Err(error) = win::register() {
        eprintln!("Registering the Tauri app as the default UI failed: {error}");
    }
}

#[cfg(windows)]
mod win {
    use std::os::windows::process::CommandExt;
    use std::process::Command;

    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    const CLASSES: &str = r"HKCU\Software\Classes\orchestrator";
    const RUN: &str = r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    const RUN_VALUE: &str = "MindAttic.Orchestrator.Tauri";

    fn reg(args: &[&str]) -> Result<(), String> {
        let status = Command::new("reg.exe").args(args).creation_flags(CREATE_NO_WINDOW).status().map_err(|e| e.to_string())?;
        if status.success() { Ok(()) } else { Err(format!("reg {} exited {status}", args.first().copied().unwrap_or_default())) }
    }

    pub fn register() -> Result<(), String> {
        let exe = std::env::current_exe().map_err(|e| e.to_string())?;
        let exe = exe.to_string_lossy();
        let open = format!("\"{exe}\" \"%1\"");
        let icon = format!("\"{exe}\",0");
        reg(&["add", CLASSES, "/ve", "/d", "URL:MindAttic Orchestrator", "/f"])?;
        reg(&["add", CLASSES, "/v", "URL Protocol", "/d", "", "/f"])?;
        reg(&["add", &format!(r"{CLASSES}\DefaultIcon"), "/ve", "/d", &icon, "/f"])?;
        reg(&["add", &format!(r"{CLASSES}\shell\open\command"), "/ve", "/d", &open, "/f"])?;
        reg(&["add", RUN, "/v", RUN_VALUE, "/d", &format!("\"{exe}\""), "/f"])
    }
}
