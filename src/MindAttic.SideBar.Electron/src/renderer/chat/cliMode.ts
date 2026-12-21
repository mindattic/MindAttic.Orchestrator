/**
 * The CliLite window's Claude-CLI mode (M.ORCH-T5510): the window looks and is driven like Claude Code in a terminal. A
 * draggable title bar names the repo; the transcript is monospace on near-black with `>` prompts and `●` bullets; the input
 * sits between two rules under a working line; one status line under it names the model, the repo and the mode. Nothing is
 * picked from a list: the model changes with /model and the mode with /plan (and /goal, which Claude Code itself runs).
 */

/** A slash command the window handles itself instead of sending it to Claude Code. */
export type CliCommand =
  /** `/model` alone: say the model in use and how to change it. `/model <id>`: switch to it. */
  | { readonly kind: "model"; readonly model: string | null }
  /** `/plan`: plan mode on. `/plan off`: back to the default mode. */
  | { readonly kind: "plan"; readonly on: boolean };

/** The command `text` is, when the window handles it; undefined for anything Claude Code gets (/goal included). */
export function parseCliCommand(text: string): CliCommand | undefined {
  const match = /^\/(model|plan)(?:\s+(\S+))?\s*$/i.exec(text.trim());
  if (!match) return undefined;
  const arg = match[2] ?? null;
  if (match[1]?.toLowerCase() === "model") return { kind: "model", model: arg };
  const word = arg?.toLowerCase() ?? "on";
  if (word !== "on" && word !== "off") return undefined;
  return { kind: "plan", on: word === "on" };
}

/** The title bar's title: the repo's folder name, from the chat's working folder. */
export function repoTitle(cwd: string | null | undefined, fallback = "CliLite"): string {
  const name = (cwd ?? "").replace(/[\\/]+$/, "").split(/[\\/]/).pop() ?? "";
  return name || fallback;
}

/** A model id as the Claude CLI's status line shows it: claude-opus-5-5 is "Opus 5.5". */
export function modelLabel(model: string | null | undefined): string {
  if (!model) return "";
  const match = /^claude-([a-z]+)-(\d+)-(\d+)(?:-\d{8})?$/i.exec(model);
  if (!match?.[1]) return model;
  return `${match[1].charAt(0).toUpperCase()}${match[1].slice(1)} ${String(match[2])}.${String(match[3])}`;
}

/** The status line's mode part, as Claude Code shows it under its box; "" in the default mode. */
export function modeLabel(mode: string | null | undefined): string {
  switch (mode) {
    case "plan":
      return "⏸ plan mode on";
    case "acceptEdits":
      return "⏵⏵ accept edits on";
    case "bypassPermissions":
      return "⏵⏵ bypass permissions on";
    case "auto":
      return "⏵⏵ auto mode on";
    default:
      return "";
  }
}

/** The working line while a turn runs, as Claude Code's spinner line: "Working… (12s · esc to interrupt)". */
export function workingLine(elapsedMs: number): string {
  const seconds = Math.max(0, Math.floor(elapsedMs / 1000));
  const time = seconds < 60 ? `${String(seconds)}s` : `${String(Math.floor(seconds / 60))}m ${String(seconds % 60)}s`;
  return `Working… (${time} · esc to interrupt)`;
}
