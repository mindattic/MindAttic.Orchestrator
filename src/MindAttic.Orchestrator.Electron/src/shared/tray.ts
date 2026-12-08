import type { MenuItemModel, TrayModel } from "@mindattic/electron-main";

/** The tray menu's command ids; New CLI is the renderer's own command, run there as a menu click. */
export const TRAY_IDS = {
  show: "orchestrator.tray.show",
  newCli: "orchestrator.newCli",
  restartDaemon: "orchestrator.daemon.restart",
  exit: "orchestrator.tray.exit",
} as const;

export const TRAY_TOOLTIP = "MindAttic Orchestrator";

/** The renderer tells Main the hostStats slice's daemonRunning over this channel, since only the renderer holds the UiHost connection. */
export const TRAY_DAEMON_CHANNEL = "orchestrator:tray-daemon";

/** hostStats.daemonRunning: whether this machine's daemon holds its mutex, or null while no host has read it. */
export type DaemonState = boolean | null;

/** What came over the channel as a DaemonState: anything but true or false is not read yet. */
export const daemonStateOf = (raw: unknown): DaemonState => (typeof raw === "boolean" ? raw : null);

/** The menu's status line's id; the line is disabled, so it is never clicked. */
export const TRAY_DAEMON_LINE = "orchestrator.tray.daemon";

/**
 * WPF's tray menu (Tray.BuildMenu): the Daemon: running or Daemon: down line, Show (its Open Dashboard), New CLI, Restart
 * Daemon, enabled only while the daemon is down, then Exit, the only way to quit. Not read yet, the line is left out.
 */
export function trayMenu(daemonRunning: DaemonState = null): MenuItemModel[] {
  return [
    ...(daemonRunning === null
      ? []
      : [
          { id: TRAY_DAEMON_LINE, label: daemonRunning ? "Daemon: running" : "Daemon: down", enabled: false },
          { type: "separator" as const },
        ]),
    { id: TRAY_IDS.show, label: "Show" },
    { id: TRAY_IDS.newCli, label: "New CLI…" },
    { id: TRAY_IDS.restartDaemon, label: "Restart Daemon", enabled: daemonRunning === false },
    { type: "separator" },
    { id: TRAY_IDS.exit, label: "Exit" },
  ];
}

/** WPF's tray tooltip (Tray.Refresh): the app's name, then daemon running or daemon down once it has been read. */
export const trayToolTip = (daemonRunning: DaemonState = null): string =>
  daemonRunning === null ? TRAY_TOOLTIP : `${TRAY_TOOLTIP} - daemon ${daemonRunning ? "running" : "down"}`;

/** The kit tray model for an icon at `icon`. */
export const trayModel = (icon: string, daemonRunning: DaemonState = null): TrayModel => ({
  icon,
  toolTip: trayToolTip(daemonRunning),
  menu: trayMenu(daemonRunning),
});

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
    case TRAY_IDS.restartDaemon:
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
/** WPF's down tray dot colour (#D93B3B). */
export const TRAY_DOT_DOWN: readonly [number, number, number] = [0xd9, 0x3b, 0x3b];
/** The dot before the daemon's state has been read: grey, neither running nor down. */
export const TRAY_DOT_UNKNOWN: readonly [number, number, number] = [0x8b, 0x94, 0x9e];

export const trayDot = (daemonRunning: DaemonState = null): readonly [number, number, number] =>
  daemonRunning === null ? TRAY_DOT_UNKNOWN : daemonRunning ? TRAY_DOT : TRAY_DOT_DOWN;

/** The icon file's name under the app's data folder, one per state so a swap never rewrites the file the tray shows. */
export const trayIconName = (daemonRunning: DaemonState = null): string =>
  daemonRunning === null ? "tray.png" : daemonRunning ? "tray-running.png" : "tray-down.png";
