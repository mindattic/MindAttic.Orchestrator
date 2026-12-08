use tauri::Manager;

mod backend;
mod native;
mod relay;

pub fn run() {
    tauri::Builder::default()
        .manage(relay::Relays::default())
        .on_window_event(|window, event| {
            if matches!(event, tauri::WindowEvent::Destroyed) {
                window.state::<relay::Relays>().drop_for(window.label());
            }
        })
        .on_page_load(|webview, payload| {
            if payload.event() == tauri::webview::PageLoadEvent::Started {
                webview.state::<relay::Relays>().drop_for(webview.label());
            }
        })
        .setup(|app| {
            backend::start(app.handle());
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            native::native_capabilities,
            native::carry_out,
            native::open_admin_shell,
            native::window_handle,
            native::capture_window,
            relay::bridge_open,
            relay::bridge_send,
            relay::bridge_close,
            relay::bridge_ack
        ])
        .run(tauri::generate_context!())
        .expect("the Tauri application failed to start");
}
