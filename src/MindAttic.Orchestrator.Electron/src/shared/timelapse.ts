/**
 * The dashboard timelapse for Electron's window (M.ORCH-T4068): the renderer asks Core whether a frame is due (cmd.timelapse.due),
 * then Main captures the window's page over this channel (webContents.capturePage, a minimised or covered window included) and
 * the renderer hands the PNG to cmd.timelapse.frame. Core keeps the schedule, the frames folder and the GIFs.
 */
export const CAPTURE_WINDOW_CHANNEL = "orchestrator:capture-window";

/** How often the window asks whether a frame is due, as WPF's TimelapseCapture checks every minute. */
export const TIMELAPSE_CHECK_MS = 60_000;

/** The PNG bytes `png` in base64 for cmd.timelapse.frame, or undefined when there's nothing (a window with no size yet). */
export function framePng(png: Uint8Array | undefined): string | undefined {
  return png && png.length > 0 ? Buffer.from(png).toString("base64") : undefined;
}
