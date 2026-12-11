//! Files dropped on an app window (M.ORCH-T4805): Tauri's own drag-drop takes the drop from the page, which gets the
//! paths from the drop event instead; the composer reads a dropped image's bytes here, and only a file of the last drop on
//! its own window is ever read (M.ORCH-T4807).

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::{Mutex, MutexGuard};

/// The paths of the last drop on each window, by label.
#[derive(Default)]
pub struct Dropped(Mutex<HashMap<String, Vec<PathBuf>>>);

impl Dropped {
    fn drops(&self) -> MutexGuard<'_, HashMap<String, Vec<PathBuf>>> {
        self.0.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    pub fn record(&self, label: &str, paths: &[PathBuf]) {
        self.drops().insert(label.to_owned(), paths.to_vec());
    }

    /// Forgets a window's last drop, when the window is gone.
    pub fn drop_for(&self, label: &str) {
        self.drops().remove(label);
    }

    fn holds(&self, label: &str, path: &str) -> bool {
        self.drops().get(label).is_some_and(|paths| paths.iter().any(|dropped| dropped.as_os_str() == path))
    }
}

/// The bytes of `path`, a file of the last drop on the calling window of at most `max_bytes`; an error for any other
/// file or a larger one.
#[tauri::command(async)]
pub fn dropped_image(webview: tauri::Webview, dropped: tauri::State<'_, Dropped>, path: String, max_bytes: u64) -> Result<tauri::ipc::Response, String> {
    if !dropped.holds(webview.window().label(), &path) {
        return Err("Only a dropped file is read.".to_owned());
    }
    let size = std::fs::metadata(&path).map_err(|error| error.to_string())?.len();
    if size > max_bytes {
        // The page reads the size from this to refuse it as the composer does in every app (M.ORCH-T4806).
        return Err(format!("too large: {size} bytes"));
    }
    std::fs::read(&path).map(tauri::ipc::Response::new).map_err(|error| error.to_string())
}
