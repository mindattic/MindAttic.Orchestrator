import type { ResultOf } from "@mindattic/electron-bridge/contract";
import { toast } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";

export type HostInstruction = ResultOf<typeof contract, "cmd.plans.open">;

/** Main's side of a host instruction (the preload's window.orchestrator): resolves why it couldn't, or null. */
export interface HostInstructionBridge {
  carryOut(instruction: HostInstruction): Promise<string | null>;
  /** Main's window handle in decimal for cmd.desktop.pin, or null (M.ORCH-T4066). */
  readonly windowHandle?: () => Promise<string | null>;
  /** Main's capture of the window as a PNG in base64 for cmd.timelapse.frame, or null (M.ORCH-T4068). */
  readonly captureWindow?: () => Promise<string | null>;
  /** Main starts cmd.exe or powershell.exe elevated in `root` (M.ORCH-T3747); resolves why it couldn't, or null. */
  readonly openAdminShell?: (exe: string, root: string) => Promise<string | null>;
}

declare global {
  interface Window {
    readonly orchestrator?: HostInstructionBridge;
  }
}

/**
 * Carries out what a cmd.* handed back (M.ORCH-T4031): Main opens or reveals the file or starts Tickets Desktop. Takes the
 * call's result as is, so a failed call (undefined) does nothing; anything Main couldn't do shows a warning toast.
 */
export async function carryOut(
  instruction: HostInstruction | undefined,
  bridge: HostInstructionBridge | undefined = typeof window === "undefined" ? undefined : window.orchestrator,
): Promise<boolean> {
  if (!instruction) return false;
  let error: string | null;
  try {
    error = bridge ? await bridge.carryOut(instruction) : "This window can't open files or Tickets Desktop.";
  } catch (thrown) {
    error = thrown instanceof Error ? thrown.message : String(thrown);
  }
  if (error) toast({ kind: "warning", title: "Couldn't open it", message: error });
  return !error;
}
