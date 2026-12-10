//! Orchestrator's own native calls (M.ORCH-T4164), the ones Electron's main process answers for the page: carrying out the
//! HostInstruction a cmd.* returns, starting an admin shell, the window handle cmd.desktop.pin takes and the timelapse frame.
//! Each makes the checks Electron main makes before anything is opened or started; the Windows calls sit in `win` and compile
//! out elsewhere, where `native_capabilities` reports every call off.

use serde_json::{json, Value};

/// The program a ticket instruction may start; nothing else is started.
const TICKETS_DESKTOP_EXE: &str = "MindAttic.Tickets.Desktop.exe";

/// The shells started elevated; nothing else is.
const ADMIN_SHELLS: [&str; 2] = ["cmd.exe", "powershell.exe"];

const NOT_AN_INSTRUCTION: &str = "Not a host instruction.";
const NO_TICKETS_LAUNCH: &str = "Tickets Desktop's location didn't come with the instruction.";
const NOT_AN_ADMIN_SHELL: &str = "Only Command Prompt or PowerShell, in a whole folder path, can be started.";
#[cfg(not(windows))]
const WINDOWS_ONLY: &str = "This call is only answered on Windows.";

/// What a valid host instruction asks for.
#[derive(Debug, PartialEq)]
enum HostAction {
    Open(String),
    Reveal(String),
    Start { program: String, args: Vec<String> },
}

/// Whether `path` is a whole drive or UNC path of at most 1024 UTF-16 units with no control characters.
fn is_whole_path(path: &str) -> bool {
    path.encode_utf16().count() <= 1024 && is_absolute(path) && !path.chars().any(|c| (c as u32) < 32)
}

fn is_absolute(path: &str) -> bool {
    let is_separator = |c: char| c == '\\' || c == '/';
    let mut chars = path.chars();
    if let (Some(drive), Some(':'), Some(separator)) = (chars.next(), chars.next(), chars.next()) {
        if drive.is_ascii_alphabetic() && is_separator(separator) {
            return true;
        }
    }
    let Some(share) = path.strip_prefix("\\\\") else {
        return false;
    };
    let mut parts = share.splitn(2, is_separator);
    let server = parts.next().unwrap_or("");
    let rest = parts.next().unwrap_or("");
    !server.is_empty() && !rest.is_empty() && !rest.starts_with(is_separator)
}

fn file_name(path: &str) -> &str {
    path.rsplit(['\\', '/']).next().unwrap_or(path)
}

/// Tickets Desktop's whole path and its arguments from an instruction's `launch`, or None for anything else.
fn launch_of(launch: Option<&Value>) -> Option<(String, Vec<String>)> {
    let launch = launch?.as_object()?;
    let program = launch.get("program")?.as_str()?;
    if !is_whole_path(program) || !file_name(program).eq_ignore_ascii_case(TICKETS_DESKTOP_EXE) {
        return None;
    }
    let args = launch.get("arguments")?.as_array()?;
    let args: Option<Vec<String>> = args.iter().map(|a| a.as_str().map(str::to_owned)).collect();
    Some((program.to_owned(), args?))
}

/// What `raw` asks for, or why it isn't carried out.
fn host_action(raw: &Value) -> Result<HostAction, String> {
    let instruction = raw.as_object().ok_or(NOT_AN_INSTRUCTION)?;
    let text = |name: &str| instruction.get(name).and_then(Value::as_str);
    let (Some(kind), Some(target)) = (text("kind"), text("target")) else {
        return Err(NOT_AN_INSTRUCTION.to_owned());
    };
    match kind {
        "openFile" | "revealFile" => {
            if !is_whole_path(target) {
                return Err(format!("Not a whole path: {target}"));
            }
            Ok(if kind == "revealFile" { HostAction::Reveal(target.to_owned()) } else { HostAction::Open(target.to_owned()) })
        }
        "openTicket" | "openTicketsApp" | "openRoadmap" => launch_of(instruction.get("launch"))
            .map(|(program, args)| HostAction::Start { program, args })
            .ok_or_else(|| NO_TICKETS_LAUNCH.to_owned()),
        _ => Err(format!("The Tauri app can't carry out {kind} yet.")),
    }
}

/// The arguments `exe` takes to open in `root`: an elevated start ignores its working directory and lands in System32, so
/// the shell changes to the root itself. None for any other program, a root that isn't a whole path, or one holding a
/// double quote, which no Windows path has and which would end the quoted folder.
fn admin_shell_arguments(exe: &str, root: &str) -> Option<String> {
    if !ADMIN_SHELLS.contains(&exe) || !is_whole_path(root) || root.contains('"') {
        return None;
    }
    Some(if exe == "cmd.exe" {
        format!("/k cd /d \"{root}\"")
    } else {
        format!("-NoExit -Command \"Set-Location -LiteralPath '{}'\"", root.replace('\'', "''"))
    })
}

/// The handle in decimal, the text cmd.desktop.pin takes, or None for no window.
fn window_handle_text(handle: usize) -> Option<String> {
    (handle != 0).then(|| handle.to_string())
}

/// Which native calls this build answers, in the page's NativeCapabilities shape.
#[tauri::command]
pub fn native_capabilities() -> Value {
    let on = cfg!(windows);
    json!({ "hostInstructions": on, "desktopPin": on, "timelapse": on, "adminShell": on })
}

/// This app's own vN and build for Dashboard > About, in the page's AppBuild shape (M.ORCH-T4621): `version` "v1191" from the
/// package version version.mjs stamps as N.0.0 (left out at the config's 1.0.0), `build` from the profile.
#[tauri::command]
pub fn app_build(app: tauri::AppHandle) -> Value {
    app_build_of(app.package_info().version.major, cfg!(debug_assertions))
}

fn app_build_of(major: u64, debug: bool) -> Value {
    let build = if debug { "Debug" } else { "Release" };
    if major > 1 {
        json!({ "version": format!("v{major}"), "build": build })
    } else {
        json!({ "build": build })
    }
}

/// The orchestrator:// link this start's command line holds, handed out once (M.ORCH-T4171), as Electron's
/// takeDeepLink: the page routes it, and a later start's link reaches the page as the kit's second-instance event.
#[tauri::command]
pub fn launch_link() -> Option<String> {
    static TAKEN: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
    if TAKEN.swap(true, std::sync::atomic::Ordering::SeqCst) {
        return None;
    }
    std::env::args().skip(1).find(|arg| arg.len() <= 2048 && arg.to_ascii_lowercase().starts_with("orchestrator://"))
}

/// Carries out the HostInstruction `instruction`; answers why it couldn't, or null once done.
#[tauri::command]
pub fn carry_out(instruction: Value) -> Option<String> {
    match host_action(&instruction) {
        Ok(action) => perform(action).err(),
        Err(refusal) => Some(refusal),
    }
}

/// Starts Command Prompt or PowerShell elevated in `root`; answers why it couldn't, or null once started.
#[tauri::command]
pub fn open_admin_shell(exe: Value, root: Value) -> Option<String> {
    let arguments = exe.as_str().zip(root.as_str()).and_then(|(exe, root)| Some((exe, admin_shell_arguments(exe, root)?)));
    match arguments {
        Some((exe, arguments)) => start_elevated(exe, &arguments).err(),
        None => Some(NOT_AN_ADMIN_SHELL.to_owned()),
    }
}

/// The main window's native handle in decimal, or null when there is none.
#[tauri::command]
pub fn window_handle(window: tauri::Window) -> Option<String> {
    window_handle_text(handle_of(&window))
}

/// The page as PNG bytes. An error says the webview couldn't capture, a hidden window included: the page turns its
/// timelapse capability off on it.
#[tauri::command(async)]
pub fn capture_window(webview: tauri::Webview) -> Result<tauri::ipc::Response, String> {
    let png = capture(&webview)?;
    if png.is_empty() {
        return Err("The webview captured nothing.".to_owned());
    }
    Ok(tauri::ipc::Response::new(png))
}

#[cfg(windows)]
use win::{capture, handle_of, perform, start_elevated};

#[cfg(not(windows))]
fn perform(_action: HostAction) -> Result<(), String> {
    Err(WINDOWS_ONLY.to_owned())
}

#[cfg(not(windows))]
fn start_elevated(_exe: &str, _arguments: &str) -> Result<(), String> {
    Err(WINDOWS_ONLY.to_owned())
}

#[cfg(not(windows))]
fn handle_of(_window: &tauri::Window) -> usize {
    0
}

#[cfg(not(windows))]
fn capture(_webview: &tauri::Webview) -> Result<Vec<u8>, String> {
    Err(WINDOWS_ONLY.to_owned())
}

#[cfg(windows)]
mod win {
    use super::HostAction;
    use std::path::Path;
    use std::process::{Command, Stdio};
    use std::sync::mpsc;
    use std::time::Duration;
    use webview2_com::CapturePreviewCompletedHandler;
    use webview2_com::Microsoft::Web::WebView2::Win32::COREWEBVIEW2_CAPTURE_PREVIEW_IMAGE_FORMAT_PNG;
    use windows::core::{w, HSTRING, PCWSTR};
    use windows::Win32::Foundation::E_OUTOFMEMORY;
    use windows::Win32::System::Com::{IStream, STREAM_SEEK_END, STREAM_SEEK_SET};
    use windows::Win32::UI::Shell::{SHCreateMemStream, ShellExecuteW};
    use windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;

    /// How long a capture may take before the webview is taken not to answer, as it doesn't for a hidden window.
    const CAPTURE_TIMEOUT: Duration = Duration::from_secs(5);

    type Captured = Result<Vec<u8>, String>;

    pub fn perform(action: HostAction) -> Result<(), String> {
        match action {
            HostAction::Open(path) => shell_execute(PCWSTR::null(), &path, None),
            HostAction::Reveal(path) => start(Command::new("explorer.exe").arg(format!("/select,{path}"))),
            HostAction::Start { program, args } => {
                if !Path::new(&program).exists() {
                    return Err(format!("Tickets Desktop not found at {program} (run MindAttic.Tickets/run.ps1)."));
                }
                start(Command::new(&program).args(args))
            }
        }
    }

    pub fn start_elevated(exe: &str, arguments: &str) -> Result<(), String> {
        shell_execute(w!("runas"), exe, Some(arguments))
    }

    pub fn handle_of(window: &tauri::Window) -> usize {
        window.hwnd().map_or(0, |hwnd| hwnd.0 as usize)
    }

    fn start(command: &mut Command) -> Result<(), String> {
        command
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .map(drop)
            .map_err(|error| error.to_string())
    }

    fn shell_execute(verb: PCWSTR, file: &str, parameters: Option<&str>) -> Result<(), String> {
        let file_text = HSTRING::from(file);
        let parameters = parameters.map(HSTRING::from);
        let parameters = parameters.as_ref().map_or(PCWSTR::null(), |text| PCWSTR(text.as_ptr()));
        // SAFETY: every string outlives the call and is null-terminated.
        let result = unsafe { ShellExecuteW(None, verb, &file_text, parameters, PCWSTR::null(), SW_SHOWNORMAL) };
        let code = result.0 as usize;
        if code > 32 {
            Ok(())
        } else {
            Err(format!("Windows couldn't start {file} (code {code})."))
        }
    }

    pub fn capture(webview: &tauri::Webview) -> Captured {
        let (sender, receiver) = mpsc::channel::<Captured>();
        let refused = sender.clone();
        webview
            .with_webview(move |platform| {
                if let Err(error) = start_capture(&platform, sender) {
                    let _ = refused.send(Err(error.message()));
                }
            })
            .map_err(|error| error.to_string())?;
        receiver
            .recv_timeout(CAPTURE_TIMEOUT)
            .unwrap_or_else(|_| Err("The webview didn't capture the window.".to_owned()))
    }

    fn start_capture(platform: &tauri::webview::PlatformWebview, sender: mpsc::Sender<Captured>) -> windows::core::Result<()> {
        // SAFETY: called on the webview's own thread, which with_webview runs this on.
        let page = unsafe { platform.controller().CoreWebView2()? };
        // SAFETY: no initial bytes are given.
        let stream = unsafe { SHCreateMemStream(None) }.ok_or_else(|| windows::core::Error::from(E_OUTOFMEMORY))?;
        let written = stream.clone();
        let handler = CapturePreviewCompletedHandler::create(Box::new(move |result| {
            let _ = sender.send(result.and_then(|()| read_all(&written)).map_err(|error| error.message()));
            Ok(())
        }));
        // SAFETY: the stream and the handler are live COM objects the webview holds until it completes.
        unsafe { page.CapturePreview(COREWEBVIEW2_CAPTURE_PREVIEW_IMAGE_FORMAT_PNG, &stream, &handler) }
    }

    fn read_all(stream: &IStream) -> windows::core::Result<Vec<u8>> {
        let mut size = 0u64;
        // SAFETY: `size` outlives both calls.
        unsafe {
            stream.Seek(0, STREAM_SEEK_END, Some(&mut size))?;
            stream.Seek(0, STREAM_SEEK_SET, None)?;
        }
        let mut bytes = vec![0u8; size as usize];
        let mut done = 0usize;
        while done < bytes.len() {
            let rest = &mut bytes[done..];
            let mut read = 0u32;
            // SAFETY: `rest` is writable for the length given.
            unsafe { stream.Read(rest.as_mut_ptr().cast(), rest.len() as u32, Some(&mut read)).ok()? };
            if read == 0 {
                break;
            }
            done += read as usize;
        }
        bytes.truncate(done);
        Ok(bytes)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const TICKETS: &str = r"R:\Apps\MindAttic.Tickets\MindAttic.Tickets.Desktop.exe";

    fn refusal(raw: Value) -> String {
        host_action(&raw).expect_err("the instruction is refused")
    }

    #[test]
    fn whole_paths_are_drive_or_unc() {
        assert!(is_whole_path(r"C:\repo\file.txt"));
        assert!(is_whole_path("d:/repo"));
        assert!(is_whole_path(r"\\server\share\file.txt"));
        for path in ["", "file.txt", r"..\file.txt", r"C:file.txt", r"\repo", r"\\server", r"\\server\", r"\\\share\x", "https://example.com"] {
            assert!(!is_whole_path(path), "{path}");
        }
    }

    #[test]
    fn whole_paths_refuse_control_characters_and_overlong() {
        assert!(!is_whole_path("C:\\repo\nfile"));
        assert!(!is_whole_path("C:\\repo\0"));
        assert!(is_whole_path(&format!(r"C:\{}", "a".repeat(1021))));
        assert!(!is_whole_path(&format!(r"C:\{}", "a".repeat(1022))));
    }

    #[test]
    fn what_is_not_an_instruction_is_refused() {
        for raw in [json!(null), json!("openFile"), json!([]), json!({}), json!({ "kind": "openFile" }), json!({ "kind": 1, "target": r"C:\a" }), json!({ "kind": "openFile", "target": 1 })] {
            assert_eq!(refusal(raw), NOT_AN_INSTRUCTION);
        }
    }

    #[test]
    fn a_file_that_is_not_a_whole_path_is_refused() {
        for kind in ["openFile", "revealFile"] {
            for target in ["notes.txt", r"..\..\Windows\System32\cmd.exe", "calc.exe", "https://example.com/x"] {
                assert_eq!(refusal(json!({ "kind": kind, "target": target })), format!("Not a whole path: {target}"));
            }
        }
    }

    #[test]
    fn an_unknown_kind_is_refused() {
        assert_eq!(refusal(json!({ "kind": "runScript", "target": r"C:\a.ps1" })), "The Tauri app can't carry out runScript yet.");
    }

    #[test]
    fn a_ticket_instruction_without_tickets_desktop_is_refused() {
        let launches = [
            json!(null),
            json!("launch"),
            json!({ "arguments": [] }),
            json!({ "program": TICKETS }),
            json!({ "program": "MindAttic.Tickets.Desktop.exe", "arguments": [] }),
            json!({ "program": r"C:\Windows\System32\cmd.exe", "arguments": [] }),
            json!({ "program": r"C:\Apps\MindAttic.Tickets.Desktop.exe\cmd.exe", "arguments": [] }),
            json!({ "program": TICKETS, "arguments": "M.ORCH-T1" }),
            json!({ "program": TICKETS, "arguments": ["M.ORCH-T1", 2] }),
        ];
        for kind in ["openTicket", "openTicketsApp", "openRoadmap"] {
            assert_eq!(refusal(json!({ "kind": kind, "target": "" })), NO_TICKETS_LAUNCH);
            for launch in &launches {
                assert_eq!(refusal(json!({ "kind": kind, "target": "", "launch": launch })), NO_TICKETS_LAUNCH, "{launch}");
            }
        }
    }

    #[test]
    fn valid_instructions_give_their_action() {
        let file = r"C:\repo\notes.txt";
        assert_eq!(host_action(&json!({ "kind": "openFile", "target": file })), Ok(HostAction::Open(file.to_owned())));
        assert_eq!(host_action(&json!({ "kind": "revealFile", "target": file })), Ok(HostAction::Reveal(file.to_owned())));
        let program = r"R:\Apps\MindAttic.Tickets\mindattic.tickets.desktop.EXE";
        assert_eq!(
            host_action(&json!({ "kind": "openTicket", "target": "M.ORCH-T1", "launch": { "program": program, "arguments": ["--ticket", "M.ORCH-T1"] } })),
            Ok(HostAction::Start { program: program.to_owned(), args: vec!["--ticket".to_owned(), "M.ORCH-T1".to_owned()] })
        );
    }

    #[test]
    fn carry_out_answers_the_refusal() {
        assert_eq!(carry_out(json!({ "kind": "openFile", "target": "notes.txt" })), Some("Not a whole path: notes.txt".to_owned()));
        assert_eq!(carry_out(json!(7)), Some(NOT_AN_INSTRUCTION.to_owned()));
    }

    #[test]
    fn only_the_two_shells_in_a_whole_folder_are_started() {
        assert_eq!(admin_shell_arguments("cmd.exe", r"D:\Projects"), Some(r#"/k cd /d "D:\Projects""#.to_owned()));
        assert_eq!(
            admin_shell_arguments("powershell.exe", r"D:\Ryan's Projects"),
            Some(r#"-NoExit -Command "Set-Location -LiteralPath 'D:\Ryan''s Projects'""#.to_owned())
        );
        for exe in ["", "CMD.EXE", "pwsh.exe", "wt.exe", r"C:\Windows\System32\cmd.exe", "cmd.exe /c calc"] {
            assert_eq!(admin_shell_arguments(exe, r"D:\Projects"), None, "{exe}");
        }
        for root in ["", "Projects", r"..\Projects", "D:\\Projects\n", r#"D:\Projects" & calc & ""#] {
            assert_eq!(admin_shell_arguments("cmd.exe", root), None, "{root}");
            assert_eq!(admin_shell_arguments("powershell.exe", root), None, "{root}");
        }
    }

    #[test]
    fn open_admin_shell_answers_the_refusal() {
        let refused = Some(NOT_AN_ADMIN_SHELL.to_owned());
        assert_eq!(open_admin_shell(json!("wt.exe"), json!(r"D:\Projects")), refused);
        assert_eq!(open_admin_shell(json!("cmd.exe"), json!("Projects")), refused);
        assert_eq!(open_admin_shell(json!(null), json!(r"D:\Projects")), refused);
        assert_eq!(open_admin_shell(json!("cmd.exe"), json!(4)), refused);
    }

    #[test]
    fn a_zero_handle_is_no_window() {
        assert_eq!(window_handle_text(0), None);
        assert_eq!(window_handle_text(0x0001_0A2C), Some("68140".to_owned()));
    }

    #[test]
    fn capabilities_follow_the_platform() {
        let on = cfg!(windows);
        assert_eq!(native_capabilities(), json!({ "hostInstructions": on, "desktopPin": on, "timelapse": on, "adminShell": on }));
    }
}
