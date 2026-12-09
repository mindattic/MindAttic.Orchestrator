//! The tray (M.ORCH-T4173), as Electron's tray.ts and WPF's Tray: the Daemon line once the page has read it, Show,
//! New CLI, Restart Daemon (enabled only while the daemon is down) and Exit, the only way to quit. A click on the icon
//! brings the window back; closing or minimizing the main window hides it here. New CLI and Restart Daemon show the
//! window and run the renderer's command, handed over as an orchestrator://command/<id> link on TRAY_COMMAND_EVENT,
//! which tauriDeepLinks.ts routes as any other link. The page reports hostStats.daemonRunning with tray_daemon.

use std::sync::Mutex;

use tauri::menu::{Menu, MenuItem, PredefinedMenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIcon, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Emitter, Manager, Runtime, State, Wry};

/// The event the page takes a tray command on, with the link as its payload.
pub const TRAY_COMMAND_EVENT: &str = "orchestrator:tray-command";

const SHOW: &str = "orchestrator.tray.show";
const NEW_CLI: &str = "orchestrator.newCli";
const RESTART_DAEMON: &str = "orchestrator.daemon.restart";
const EXIT: &str = "orchestrator.tray.exit";
const DAEMON_LINE: &str = "orchestrator.tray.daemon";
const TOOLTIP: &str = "MindAttic Orchestrator";

/// The tray once made, and the daemon state it shows: None until the page has read hostStats.
#[derive(Default)]
pub struct Tray {
    icon: Mutex<Option<TrayIcon>>,
    daemon: Mutex<Option<bool>>,
}

fn tooltip(daemon: Option<bool>) -> String {
    match daemon {
        None => TOOLTIP.to_owned(),
        Some(running) => format!("{TOOLTIP} - daemon {}", if running { "running" } else { "down" }),
    }
}

fn menu<R: Runtime>(app: &AppHandle<R>, daemon: Option<bool>) -> tauri::Result<Menu<R>> {
    let menu = Menu::new(app)?;
    if let Some(running) = daemon {
        menu.append(&MenuItem::with_id(app, DAEMON_LINE, if running { "Daemon: running" } else { "Daemon: down" }, false, None::<&str>)?)?;
        menu.append(&PredefinedMenuItem::separator(app)?)?;
    }
    menu.append(&MenuItem::with_id(app, SHOW, "Show", true, None::<&str>)?)?;
    menu.append(&MenuItem::with_id(app, NEW_CLI, "New CLI\u{2026}", true, None::<&str>)?)?;
    menu.append(&MenuItem::with_id(app, RESTART_DAEMON, "Restart Daemon", daemon == Some(false), None::<&str>)?)?;
    menu.append(&PredefinedMenuItem::separator(app)?)?;
    menu.append(&MenuItem::with_id(app, EXIT, "Exit", true, None::<&str>)?)?;
    Ok(menu)
}

/// Shows, restores and focuses the main window.
pub fn show<R: Runtime>(app: &AppHandle<R>) {
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.unminimize();
        let _ = window.show();
        let _ = window.set_focus();
    }
}

fn clicked<R: Runtime>(app: &AppHandle<R>, id: &str) {
    match id {
        SHOW => show(app),
        NEW_CLI | RESTART_DAEMON => {
            show(app);
            let _ = app.emit(TRAY_COMMAND_EVENT, format!("orchestrator://command/{id}"));
        }
        EXIT => app.exit(0),
        _ => {}
    }
}

/// Makes the tray once; later calls do nothing. A failure is written to stderr and the app runs without it.
pub fn install(app: &AppHandle<Wry>) {
    let state = app.state::<Tray>();
    let mut held = state.icon.lock().unwrap_or_else(|e| e.into_inner());
    if held.is_some() {
        return;
    }
    let daemon = *state.daemon.lock().unwrap_or_else(|e| e.into_inner());
    let made = menu(app, daemon).and_then(|menu| {
        let mut builder = TrayIconBuilder::with_id("orchestrator")
            .tooltip(tooltip(daemon))
            .menu(&menu)
            .show_menu_on_left_click(false)
            .on_menu_event(|app, event| clicked(app, event.id().as_ref()))
            .on_tray_icon_event(|tray, event| {
                if let TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, .. } = event {
                    show(tray.app_handle());
                }
            });
        if let Some(icon) = app.default_window_icon() {
            builder = builder.icon(icon.clone());
        }
        builder.build(app)
    });
    match made {
        Ok(icon) => *held = Some(icon),
        Err(error) => eprintln!("The tray could not be made: {error}"),
    }
}

/// The page's hostStats.daemonRunning (null while unread): the tooltip and the menu follow it.
#[tauri::command]
pub fn tray_daemon(app: AppHandle<Wry>, tray: State<'_, Tray>, daemon_running: Option<bool>) {
    *tray.daemon.lock().unwrap_or_else(|e| e.into_inner()) = daemon_running;
    if let Some(icon) = tray.icon.lock().unwrap_or_else(|e| e.into_inner()).as_ref() {
        let _ = icon.set_tooltip(Some(tooltip(daemon_running)));
        if let Ok(menu) = menu(&app, daemon_running) {
            let _ = icon.set_menu(Some(menu));
        }
    }
}
