import { toast } from "@mindattic/electron-react";
import { orchestratorNative, type HostInstruction, type OrchestratorNative } from "../native";

export type { HostInstruction } from "../native";

/**
 * Carries out what a cmd.* handed back (M.ORCH-T4031): the shell opens or reveals the file or starts Tickets Desktop. Takes the
 * call's result as is, so a failed call (undefined) does nothing; anything the shell couldn't do shows a warning toast.
 */
export async function carryOut(
  instruction: HostInstruction | undefined,
  native: OrchestratorNative | undefined = orchestratorNative(),
): Promise<boolean> {
  if (!instruction) return false;
  let error: string | null;
  try {
    error = native?.carryOut ? await native.carryOut(instruction) : "This window can't open files or Tickets Desktop.";
  } catch (thrown) {
    error = thrown instanceof Error ? thrown.message : String(thrown);
  }
  if (error) toast({ kind: "warning", title: "Couldn't open it", message: error });
  return !error;
}
