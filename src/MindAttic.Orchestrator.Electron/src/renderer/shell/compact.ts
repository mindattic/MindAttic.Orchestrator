import { pastePayload } from "../terminal/termRules";

/** The phone layout's breakpoints in CSS pixels (MainWindow.CompactBelow, CompactPortraitBelow). */
export const COMPACT_BELOW = 760;
export const COMPACT_PORTRAIT_BELOW = 1000;

/** How far past a breakpoint the window must widen to leave the phone layout, so a drag across it doesn't flicker. */
export const COMPACT_HYSTERESIS = 40;

/** Whether the window fits the phone layout at `width` x `height`, given whether it is in it `now` (MainWindow.WantsCompact). */
export function wantsCompact(width: number, height: number, now: boolean): boolean {
  if (width <= 0 || height <= 0) return now;
  const slack = now ? COMPACT_HYSTERESIS : 0;
  return width < COMPACT_BELOW + slack || (height > width && width < COMPACT_PORTRAIT_BELOW + slack);
}

/** The layout shown: the phone layout when the window is that small, or when compact is turned on by hand. */
export const phoneLayout = (small: boolean, compactOn: boolean): boolean => small || compactOn;

/** One touch key: its name, face, accessible name and tip (the TouchBar's buttons). */
export interface TouchKey {
  readonly name: string;
  readonly face: string;
  readonly label: string;
  readonly tip?: string;
}

/** The keys a phone keyboard over Remote Desktop lacks, in the touch bar's order. */
export const touchKeys: readonly TouchKey[] = [
  { name: "esc", face: "Esc", label: "Escape" },
  { name: "tab", face: "Tab", label: "Tab" },
  { name: "shift-tab", face: "⇧Tab", label: "Shift Tab", tip: "Shift+Tab: Claude Code's mode switch" },
  { name: "up", face: "↑", label: "Up" },
  { name: "down", face: "↓", label: "Down" },
  { name: "left", face: "←", label: "Left" },
  { name: "right", face: "→", label: "Right" },
  { name: "ctrl-c", face: "^C", label: "Control C", tip: "Ctrl+C: stop what the CLI is doing" },
  { name: "enter", face: "⏎", label: "Enter" },
  { name: "voice", face: "/voice", label: "Voice mode", tip: "Claude Code's /voice" },
];

const sequences: Readonly<Record<string, string>> = {
  esc: "\x1b",
  tab: "\t",
  "shift-tab": "\x1b[Z",
  up: "\x1b[A",
  down: "\x1b[B",
  right: "\x1b[C",
  left: "\x1b[D",
  "ctrl-c": "\x03",
  enter: "\r",
  voice: "/voice\r",
};

/** What touch key `name` sends a CLI: the bytes the key itself would (TouchKeys.Sequence); undefined for no such key. */
export const touchSequence = (name: string): string | undefined => sequences[name.toLowerCase()];

/** What Send writes for the say box's `text`: it pasted (bracketed when the CLI asks), then Enter; an empty box just Enter. */
export function sayInputs(text: string, bracketed: boolean): string[] {
  const said = text.trim();
  return said.length > 0 ? [pastePayload(said, bracketed), "\r"] : ["\r"];
}

/** What the phone layout's bottom bar holds in area `area`: the say row and touch keys only where a CLI can be on screen
 * (Code); the area tabs always, under them. */
export function phoneBarRows(area: string | undefined): { readonly cli: boolean; readonly areas: boolean } {
  return { cli: area === undefined || area === "code", areas: true };
}
