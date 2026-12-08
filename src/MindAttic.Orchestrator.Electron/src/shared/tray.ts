import type { MenuItemModel, TrayModel } from "@mindattic/electron-main";

/** The tray menu's command ids; New CLI is the renderer's own command, run there as a menu click. */
export const TRAY_IDS = {
  show: "orchestrator.tray.show",
  newCli: "orchestrator.newCli",
  restartDaemon: "orchestrator.daemon.restart",
  exit: "orchestrator.tray.exit",
} as const;

/** Why Restart Daemon is disabled: cmd.daemon.restart runs only in WPF's host so far. */
export const RESTART_DAEMON_TIP = "Restart Daemon still runs in WPF's tray only (M.ORCH-T4082).";

export const TRAY_TOOLTIP = "MindAttic Orchestrator";

/** WPF's tray menu (Tray.BuildMenu): Show (its Open Dashboard), New CLI, Restart Daemon, then Exit, the only way to quit. */
export function trayMenu(): MenuItemModel[] {
  return [
    { id: TRAY_IDS.show, label: "Show" },
    { id: TRAY_IDS.newCli, label: "New CLI…" },
    { id: TRAY_IDS.restartDaemon, label: "Restart Daemon", enabled: false, toolTip: RESTART_DAEMON_TIP },
    { type: "separator" },
    { id: TRAY_IDS.exit, label: "Exit" },
  ];
}

/** The kit tray model for an icon at `icon`. */
export const trayModel = (icon: string): TrayModel => ({ icon, toolTip: TRAY_TOOLTIP, menu: trayMenu() });

/** What a tray click does in Main: show the window, show it and run a renderer command, or quit. */
export type TrayAction =
  | { readonly kind: "show" }
  | { readonly kind: "run"; readonly command: string }
  | { readonly kind: "exit" }
  | undefined;

export function trayAction(id: string): TrayAction {
  switch (id) {
    case TRAY_IDS.show:
      return { kind: "show" };
    case TRAY_IDS.newCli:
      return { kind: "run", command: id };
    case TRAY_IDS.exit:
      return { kind: "exit" };
    default:
      return undefined;
  }
}

/**
 * Close to tray (WPF's Tray.CloseToTray): closing the main window hides it unless the app is quitting (the tray's Exit, or
 * Windows ending the session). Minimizing hides it too (Tray.MinimizeToTray).
 */
export const closeHides = (quitting: boolean): boolean => !quitting;

/**
 * The tray icon's pixels, as WPF's Tray.Dot: a filled circle in `rgb` on a transparent `size` square, premultiplied BGRA
 * rows (what Electron's nativeImage.createFromBitmap reads), so no asset file is needed.
 */
export function dotBitmap(size: number, rgb: readonly [number, number, number]): Uint8Array {
  const pixels = new Uint8Array(size * size * 4);
  const centre = (size - 1) / 2;
  const radius = size / 2 - 1;
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const distance = Math.hypot(x - centre, y - centre);
      const alpha = Math.max(0, Math.min(1, radius + 0.5 - distance));
      const at = (y * size + x) * 4;
      pixels[at] = Math.round(rgb[2] * alpha);
      pixels[at + 1] = Math.round(rgb[1] * alpha);
      pixels[at + 2] = Math.round(rgb[0] * alpha);
      pixels[at + 3] = Math.round(alpha * 255);
    }
  }
  return pixels;
}

/** WPF's healthy tray dot colour (#2EA043). */
export const TRAY_DOT: readonly [number, number, number] = [0x2e, 0xa0, 0x43];
