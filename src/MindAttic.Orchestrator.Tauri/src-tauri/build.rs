const NATIVE_COMMANDS: &[&str] = &["native_capabilities", "carry_out", "open_admin_shell", "window_handle", "capture_window", "bridge_open", "bridge_send", "bridge_close", "bridge_ack"];

fn main() {
    let manifest = tauri_build::AppManifest::new().commands(NATIVE_COMMANDS);
    tauri_build::try_build(tauri_build::Attributes::new().app_manifest(manifest)).expect("the Tauri build script failed");
}
