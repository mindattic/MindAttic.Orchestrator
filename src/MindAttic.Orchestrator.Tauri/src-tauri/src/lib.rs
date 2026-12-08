mod native;

pub fn run() {
    tauri::Builder::default()
        .invoke_handler(tauri::generate_handler![
            native::native_capabilities,
            native::carry_out,
            native::open_admin_shell,
            native::window_handle,
            native::capture_window
        ])
        .run(tauri::generate_context!())
        .expect("the Tauri application failed to start");
}
