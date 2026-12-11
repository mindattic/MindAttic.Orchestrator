use std::sync::Arc;
use std::time::Duration;

use mindattic_tauri_main::{builder, Backend, Endpoint, Options};
use tauri::Manager;

mod default_ui;
mod dropped;
mod frame;
mod native;
mod relay;
mod term;
mod tray;

/// UiHost, found from its discovery files in `%LOCALAPPDATA%\MindAttic\Orchestrator` or started detached, as the
/// Electron app's backend options name it, with their 90 s for a first start after an install (M.COMP-T661).
fn uihost() -> Backend {
    Backend::new("uihost", "Orchestrator", "MindAttic.Orchestrator.UiHost")
        .exe_env("MINDATTIC_UIHOST_EXE")
        .install_folder("UiHost")
        .dev_path("../MindAttic.Orchestrator.UiHost/bin/{configuration}/net10.0-windows")
        .start_timeout(Duration::from_secs(90))
}

/// ChatHost, found from chathost.json and chathost.token in the same folder or started detached, as Electron Main's
/// `backends.chat` endpoint finds it (M.ORCH-T4721).
fn chathost() -> Endpoint {
    Endpoint::new(
        Backend::new("chathost", "Orchestrator", "MindAttic.Orchestrator.ChatHost")
            .exe_env("MINDATTIC_CHATHOST_EXE")
            .install_folder("ChatHost")
            .discovery_file("chathost.json")
            .token_file("chathost.token")
            .dev_path("../MindAttic.Orchestrator.ChatHost/dist"),
    )
    .dev_script("node", "../MindAttic.Orchestrator.ChatHost/dist/chathost.cjs")
}

pub fn run() {
    // M.ORCH-T4177: the orchestrator:// handler and start at login, only while this app is the default UI.
    default_ui::register();
    // M.ORCH-T4807: the page opens a route in a window of its own; its relays and streams are its webview's.
    builder(Options::default().backend(uihost()).secondary_windows(true))
        .manage(relay::Relays::default())
        .manage(relay::ChatRelays::default())
        .manage(relay::ChatHost(chathost()))
        .manage(Arc::new(term::Terms::default()))
        .manage(tray::Tray::default())
        .manage(dropped::Dropped::default())
        .on_window_event(|window, event| {
            if matches!(event, tauri::WindowEvent::Destroyed) {
                window.state::<relay::Relays>().drop_for(window.label());
                window.state::<relay::ChatRelays>().drop_for(window.label());
                window.state::<Arc<term::Terms>>().drop_for(window.label());
                window.state::<dropped::Dropped>().drop_for(window.label());
            }
            // M.ORCH-T4805: the page reads a dropped image only through dropped_image, which takes its window's last drop alone.
            if let tauri::WindowEvent::DragDrop(tauri::DragDropEvent::Drop { paths, .. }) = event {
                window.state::<dropped::Dropped>().record(window.label(), paths);
            }
            // M.ORCH-T4173: closing or minimizing the main window hides it in the tray; only the tray's Exit quits.
            if window.label() == "main" {
                match event {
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
                webview.state::<relay::ChatRelays>().drop_for(webview.label());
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
            relay::chat_open,
            relay::chat_send,
            relay::chat_close,
            relay::chat_ack,
            term::term_open,
            term::term_send,
            term::term_input,
            term::term_close,
            term::term_ack
        ])
        .run(tauri::generate_context!())
        .expect("the Tauri application failed to start");
}
