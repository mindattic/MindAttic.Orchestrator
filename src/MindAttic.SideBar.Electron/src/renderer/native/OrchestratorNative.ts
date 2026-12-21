import type { ResultOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { AppBuild } from "../../shared/appBuild";
import type { GridSize, PickerInput, PickerOpen, PickerSession } from "../../shared/arrangePicker";
import type { SlideSettings } from "../../shared/slide";
import type { TerminalScheme } from "../../shared/terminalScheme";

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
  /** M.ORCH-T5130: how many CLIs wait on you, for the tray's tooltip. */
  readonly trayWaiting?: (count: number) => Promise<void>;
  /** The shell's own vN and build for About (M.ORCH-T4566). */
  readonly appBuild?: () => Promise<AppBuild>;
  /** Quits SideBar entirely, as the tray's Exit (M.ORCH-T5300). */
  readonly exitApp?: () => Promise<void>;
  /** Windows Terminal's colour schemes, for a CLIProxy to draw in its repo's (M.ORCH-T5028). */
  readonly terminalSchemes?: () => Promise<readonly TerminalScheme[]>;
  /** Docks the window to its screen's left edge, full height, so the CLIs' own windows take the rest (M.ORCH-T5113). */
  readonly dockLeft?: () => Promise<void>;
  /** M.ORCH-T5128: the slide-in sidebar's settings, and a change to them; what they are after it. */
  readonly slideSettings?: () => Promise<SlideSettings>;
  readonly setSlideSettings?: (change: Partial<SlideSettings>) => Promise<SlideSettings>;
  /**
   * M.ORCH-T5216: the Arrange picker's own window, over everything and outside the sidebar. The sidebar opens it at its Arrange
   * square, lets go of a drag that started there, closes it (Escape), and hears what was picked (null: cancelled); the
   * listener's return stops listening.
   */
  readonly openArrangePicker?: (open: PickerOpen) => Promise<void>;
  /** Creates the picker window hidden, ahead of a press, so the press only positions and shows it (M.ORCH-T5378). */
  readonly warmArrangePicker?: () => Promise<void>;
  readonly releaseArrangePicker?: () => Promise<void>;
  readonly closeArrangePicker?: () => Promise<void>;
  readonly onArrangePicked?: (listener: (size: GridSize | null) => void) => () => void;
  /** The picker page asks for its size, says what it picked (null: cancelled) and hears a sidebar drag's input. */
  readonly resizeArrangePicker?: (session: number, size: { width: number; height: number }) => Promise<void>;
  readonly arrangePickerDone?: (session: number, size: GridSize | null) => Promise<void>;
  readonly onArrangePickerInput?: (listener: (input: PickerInput) => void) => () => void;
  /** The kept-warm picker page says it is listening and hears each session Main opens or closes in it (M.ORCH-T5378). */
  readonly arrangePickerReady?: () => Promise<void>;
  readonly onArrangePickerSession?: (listener: (session: PickerSession) => void) => () => void;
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
