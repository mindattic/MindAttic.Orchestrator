/**
 * The main window's native handle for cmd.desktop.pin (M.ORCH-T4066): Main reads BrowserWindow.getNativeWindowHandle() and the
 * renderer asks for it over this channel, since only the renderer holds the UiHost connection.
 */
export const WINDOW_HANDLE_CHANNEL = "orchestrator:window-handle";

/** `buffer` (a little-endian HWND, 8 bytes on 64-bit Windows, 4 on 32-bit) in decimal, or undefined when it's empty or zero. */
export function windowHandleText(buffer: Uint8Array | undefined): string | undefined {
  if (!buffer || (buffer.length !== 4 && buffer.length !== 8)) return undefined;
  let value = 0n;
  for (let i = buffer.length - 1; i >= 0; i--) value = (value << 8n) | BigInt(buffer[i] ?? 0);
  return value === 0n ? undefined : value.toString();
}
