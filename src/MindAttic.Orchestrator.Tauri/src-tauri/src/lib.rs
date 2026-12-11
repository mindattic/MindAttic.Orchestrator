use std::sync::Arc;

use mindattic_tauri_main::{builder, Backend, Options};
use tauri::Manager;

mod default_ui;
mod dropped;
mod frame;
mod native;
mod relay;
mod term;
mod tray;

/// UiHost, found from its discovery files in `%LOCALAPPDATA%\MindAttic\Orchestrator` or started detached, as the
/// Electron app's backend options name it.
fn uihost() -> Backend {
    Backend::new("uihost", "Orchestrator", "MindAttic.Orchestrator.UiHost")
        .exe_env("MINDATTIC_UIHOST_EXE")
        .install_folder("UiHost")
        .dev_path("../MindAttic.Orchestrator.UiHost/bin/{configuration}/net10.0-windows")
}

pub fn run() {
    // M.ORCH-T4177: the orchestrator:// handler and start at login, only while this app is the default UI.
    default_ui::register();
    builder(Options::default().backend(uihost()))
        .manage(relay::Relays::default())
        .manage(Arc::new(term::Terms::default()))
        .manage(tray::Tray::default())
        .manage(dropped::Dropped::default())
        .on_window_event(|window, event| {
            if matches!(event, tauri::WindowEvent::Destroyed) {
                window.state::<relay::Relays>().drop_for(window.label());
                window.state::<Arc<term::Terms>>().drop_for(window.label());
            }
            // M.ORCH-T4173: closing or minimizing the main window hides it in the tray; only the tray's Exit quits.
            if window.label() == "main" {
                match event {
                    // M.ORCH-T4805: the page reads a dropped image only through dropped_image, which takes this drop's files alone.
                    tauri::WindowEvent::DragDrop(tauri::DragDropEvent::Drop { paths, .. }) => {
                        window.state::<dropped::Dropped>().record(paths);
                    }
                    tauri::WindowEvent::CloseRequested { api, .. } => {
                        api.prevent_close();
                        let _ = window.hide();
                    }
                    tauri::WindowEvent::Resized(_) if window.is_minimized().unwrap_or(false) => {
                        let _ = window.hide();
                    }
                    _ => {}
                }
            }
        })
        .on_page_load(|webview, payload| {
            if payload.event() == tauri::webview::PageLoadEvent::Started {
                webview.state::<relay::Relays>().drop_for(webview.label());
                webview.state::<Arc<term::Terms>>().drop_for(webview.label());
            }
            if payload.event() == tauri::webview::PageLoadEvent::Finished && webview.label() == "main" {
                tray::install(webview.app_handle());
                frame::install(&webview.window());
            }
        })
        .invoke_handler(tauri::generate_handler![
            native::native_capabilities,
            native::launch_link,
            native::app_build,
            tray::tray_daemon,
            native::carry_out,
            native::open_admin_shell,
            native::window_handle,
            native::capture_window,
            dropped::dropped_image,
            relay::bridge_open,
            relay::bridge_send,
            relay::bridge_close,
            relay::bridge_ack,
            term::term_open,
            term::term_send,
            term::term_input,
            term::term_close,
            term::term_ack
        ])
        .run(tauri::generate_context!())
        .expect("the Tauri application failed to start");
}
