//! Files dropped on the main window (M.ORCH-T4805): Tauri's own drag-drop takes the drop from the page, which gets the
//! paths from the drop event instead; the composer reads a dropped image's bytes here, and only a file of the last drop is
//! ever read.

use std::path::PathBuf;
use std::sync::Mutex;

/// The paths of the last drop on the main window.
#[derive(Default)]
pub struct Dropped(Mutex<Vec<PathBuf>>);

impl Dropped {
    pub fn record(&self, paths: &[PathBuf]) {
        *self.0.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = paths.to_vec();
    }

    fn holds(&self, path: &str) -> bool {
        self.0.lock().unwrap_or_else(|poisoned| poisoned.into_inner()).iter().any(|dropped| dropped.as_os_str() == path)
    }
}

/// The bytes of `path`, a file of the last drop of at most `max_bytes`; an error for any other file or a larger one.
#[tauri::command(async)]
pub fn dropped_image(dropped: tauri::State<'_, Dropped>, path: String, max_bytes: u64) -> Result<tauri::ipc::Response, String> {
    if !dropped.holds(&path) {
        return Err("Only a dropped file is read.".to_owned());
    }
    let size = std::fs::metadata(&path).map_err(|error| error.to_string())?.len();
    if size > max_bytes {
        // The page reads the size from this to refuse it as the composer does in every app (M.ORCH-T4806).
        return Err(format!("too large: {size} bytes"));
    }
    std::fs::read(&path).map(tauri::ipc::Response::new).map_err(|error| error.to_string())
}
