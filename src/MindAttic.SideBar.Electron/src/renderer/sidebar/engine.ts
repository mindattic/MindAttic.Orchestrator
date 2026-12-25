import { SHELL_PROVIDER } from "../terminal/shellTab";

// The engine a CLI or chat runs, as its row and header name it (M.ORCH-T5620). Pure.

const CLAUDE = "Claude";

/** The engine of `provider`: Claude for null, as the slices and ChatHost leave Claude unsaid. */
export const engineOf = (provider: string | null | undefined): string => provider ?? CLAUDE;

/** The engine a sidebar row marks: any but Claude, which most rows run; undefined for Claude and for a shell, which runs none. */
export function markedEngine(provider: string | null | undefined): string | undefined {
  const engine = engineOf(provider);
  return engine === CLAUDE || engine === SHELL_PROVIDER ? undefined : engine;
}
