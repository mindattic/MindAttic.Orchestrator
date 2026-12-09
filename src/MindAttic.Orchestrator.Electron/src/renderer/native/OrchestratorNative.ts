import type { ResultOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { AppBuild } from "../../shared/appBuild";

export type HostInstruction = ResultOf<typeof contract, "cmd.plans.open">;

/**
 * What the pages ask of the desktop shell they run in (M.ORCH-T4161): Electron answers over its preload, another shell
 * supplies its own. A call a shell lacks is left out, and the pages hide what needs it.
 */
export interface OrchestratorNative {
  /** Carries out what a cmd.* handed back (M.ORCH-T4031); resolves why it couldn't, or null. */
  readonly carryOut?: (instruction: HostInstruction) => Promise<string | null>;
  /** The window's handle in decimal for cmd.desktop.pin, or null (M.ORCH-T4066). */
  readonly windowHandle?: () => Promise<string | null>;
  /** The window captured as a PNG in base64 for cmd.timelapse.frame, or null (M.ORCH-T4068). */
  readonly captureWindow?: () => Promise<string | null>;
  /** Starts cmd.exe or powershell.exe elevated in `root` (M.ORCH-T3747); resolves why it couldn't, or null. */
  readonly openAdminShell?: (exe: string, root: string) => Promise<string | null>;
  /** Shows hostStats.daemonRunning on the tray (M.ORCH-T4288): true running, false down, null not read yet. */
  readonly trayDaemon?: (daemonRunning: boolean | null) => Promise<void>;
  /** The shell's own vN and build for About (M.ORCH-T4566). */
  readonly appBuild?: () => Promise<AppBuild>;
  /**
   * The local paths of dropped files where the shell gives them only through a round trip (M.ORCH-T4607: WebView2 hands a
   * dropped File's path to its host alone); undefined for a file without one. Electron answers through ShellApi.pathForFile.
   */
  readonly droppedPaths?: (files: readonly File[]) => Promise<readonly (string | undefined)[]>;
}

export interface NativeCapabilities {
  readonly hostInstructions: boolean;
  readonly desktopPin: boolean;
  readonly timelapse: boolean;
  readonly adminShell: boolean;
}

/** Which calls a shell answers; all off with no shell. */
export const capabilitiesOf = (native: OrchestratorNative | undefined): NativeCapabilities => ({
  hostInstructions: !!native?.carryOut,
  desktopPin: !!native?.windowHandle,
  timelapse: !!native?.captureWindow,
  adminShell: !!native?.openAdminShell,
});
