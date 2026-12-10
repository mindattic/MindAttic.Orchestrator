//! The main window's frame (M.ORCH-T4658), as Electron's frameless window has it: the client area is the whole window,
//! so the first row of the page is the window's first row and the window is as tall as the page. tao keeps a top inset of
//! one pixel per 96 dpi on Windows 11 for an undecorated window with a shadow, which leaves DWM's 1 px top border showing
//! above the title bar and makes the window 1 px taller than Electron's at the same size. Answering WM_NCCALCSIZE with
//! the proposed rectangle untouched removes the border and keeps the shadow; at install the window is 1 px (per 96 dpi)
//! shorter so its outer size matches Electron's too. A maximized window stays with tao, which fits it to the work area.

#[cfg(windows)]
pub fn install(window: &tauri::Window) {
    win::install(window);
}

#[cfg(not(windows))]
pub fn install(_window: &tauri::Window) {}

#[cfg(windows)]
mod win {
    use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, RECT, WPARAM};
    use windows::Win32::UI::HiDpi::GetDpiForWindow;
    use windows::Win32::UI::Shell::{DefSubclassProc, GetWindowSubclass, SetWindowSubclass};
    use windows::Win32::UI::WindowsAndMessaging::{
        GetWindowRect, IsZoomed, SetWindowPos, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOZORDER, WM_NCCALCSIZE,
    };

    const SUBCLASS_ID: usize = 0x4658;

    unsafe extern "system" fn frame_proc(hwnd: HWND, message: u32, wparam: WPARAM, lparam: LPARAM, _id: usize, _data: usize) -> LRESULT {
        if message == WM_NCCALCSIZE && !IsZoomed(hwnd).as_bool() {
            return LRESULT(0);
        }
        DefSubclassProc(hwnd, message, wparam, lparam)
    }

    pub fn install(window: &tauri::Window) {
        let Ok(handle) = window.hwnd() else { return };
        let hwnd = HWND(handle.0);
        unsafe {
            if GetWindowSubclass(hwnd, Some(frame_proc), SUBCLASS_ID, None).as_bool() {
                return;
            }
            if !SetWindowSubclass(hwnd, Some(frame_proc), SUBCLASS_ID, 0).as_bool() {
                return;
            }
            let mut rect = RECT::default();
            if IsZoomed(hwnd).as_bool() || GetWindowRect(hwnd, &mut rect).is_err() {
                return;
            }
            let top_inset = (GetDpiForWindow(hwnd) as f32 / 96.0).round() as i32;
            let _ = SetWindowPos(
                hwnd,
                None,
                0,
                0,
                rect.right - rect.left,
                rect.bottom - rect.top - top_inset,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE,
            );
        }
    }
}
