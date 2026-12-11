const NATIVE_COMMANDS: &[&str] = &["native_capabilities", "launch_link", "app_build", "tray_daemon", "carry_out", "open_admin_shell", "window_handle", "capture_window", "dropped_image", "bridge_open", "bridge_send", "bridge_close", "bridge_ack", "chat_open", "chat_send", "chat_close", "chat_ack", "term_open", "term_send", "term_input", "term_close", "term_ack"];

fn main() {
    let manifest = tauri_build::AppManifest::new().commands(NATIVE_COMMANDS);
    tauri_build::try_build(tauri_build::Attributes::new().app_manifest(manifest)).expect("the Tauri build script failed");
}
