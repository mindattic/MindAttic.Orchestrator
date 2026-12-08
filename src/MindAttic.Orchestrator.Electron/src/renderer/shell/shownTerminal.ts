/** The CLI on screen as the touch bar and say row reach it: its input, and whether it asked for bracketed paste. */
export interface ShownTerminal {
  readonly input: (data: string) => void;
  readonly bracketed: () => boolean;
}

let shown: ShownTerminal | undefined;

/** A terminal page registers itself while it's mounted; the call returned unregisters it (only if it's still the one shown). */
export function registerShownTerminal(terminal: ShownTerminal): () => void {
  shown = terminal;
  return () => {
    if (shown === terminal) shown = undefined;
  };
}

/** The CLI on screen, or undefined when no terminal page is up. */
export const shownTerminal = (): ShownTerminal | undefined => shown;
