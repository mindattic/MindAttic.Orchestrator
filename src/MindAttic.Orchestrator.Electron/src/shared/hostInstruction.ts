import { isWholePath } from "./deeplink";

/**
 * Carrying out the HostInstruction a cmd.* returns (M.ORCH-T4031), as WPF's MainViewModel.CarryOut does: the renderer
 * hands it to Main over this channel, and Main opens or reveals the file or starts Tickets Desktop with what Core gave.
 */
export const HOST_INSTRUCTION_CHANNEL = "orchestrator:host-instruction";

/** The program a ticket instruction may start; Main starts nothing else. */
export const TICKETS_DESKTOP_EXE = "MindAttic.Tickets.Desktop.exe";

/** What Main does with an instruction: Electron's shell and a detached process start. */
export interface HostActions {
  /** Opens the file in its program; resolves an error message, or "" once opened (Electron's shell.openPath). */
  openPath(path: string): Promise<string>;
  showItemInFolder(path: string): void;
  start(program: string, args: readonly string[]): void;
}

function launchOf(value: unknown): { program: string; args: string[] } | undefined {
  if (!value || typeof value !== "object") return undefined;
  const { program, arguments: args } = value as { program?: unknown; arguments?: unknown };
  if (typeof program !== "string" || !isWholePath(program)) return undefined;
  if (program.replace(/^.*[\\/]/, "").toLowerCase() !== TICKETS_DESKTOP_EXE.toLowerCase()) return undefined;
  if (!Array.isArray(args) || !args.every((a): a is string => typeof a === "string")) return undefined;
  return { program, args };
}

/** Carries out `raw` with `actions`; resolves why it couldn't, or undefined once done. Never throws. */
export async function carryOutInstruction(raw: unknown, actions: HostActions): Promise<string | undefined> {
  if (!raw || typeof raw !== "object") return "Not a host instruction.";
  const { kind, target, launch } = raw as { kind?: unknown; target?: unknown; launch?: unknown };
  if (typeof kind !== "string" || typeof target !== "string") return "Not a host instruction.";
  try {
    switch (kind) {
      case "openFile":
      case "revealFile":
        if (!isWholePath(target)) return `Not a whole path: ${target}`;
        if (kind === "revealFile") {
          actions.showItemInFolder(target);
          return undefined;
        }
        return (await actions.openPath(target)) || undefined;
      case "openTicket":
      case "openTicketsApp":
      case "openRoadmap": {
        const start = launchOf(launch);
        if (!start) return "Tickets Desktop's location didn't come with the instruction.";
        actions.start(start.program, start.args);
        return undefined;
      }
      default:
        return `The Electron app can't carry out ${kind} yet.`;
    }
  } catch (error) {
    return error instanceof Error ? error.message : String(error);
  }
}
