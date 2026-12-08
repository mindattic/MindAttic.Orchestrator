/**
 * The Orchestrator's terminal rules, ported from WPF's TerminalPaste, TerminalCopy and TerminalKeyboard (with
 * TermProtocol.PastePayload and RelayInput.IsKeptChord). The kit Terminal already copies with Ctrl+C over a selection
 * and Ctrl+Shift+C, and leaves Ctrl+V to the browser's paste.
 */

const PASTE_START = "\u001b[200~";
const PASTE_END = "\u001b[201~";

/**
 * What to send the CLI for pasted `text`: CRLF and LF as CR, bracketed when the CLI turned bracketed paste on. Paste
 * markers inside the text are dropped, so a pasted end marker can't end the bracket early and run the rest as keys.
 */
export function pastePayload(text: string, bracketed: boolean): string {
  if (text.length === 0) return "";
  const body = text.split(PASTE_START).join("").split(PASTE_END).join("").replace(/\r\n/g, "\r").replace(/\n/g, "\r");
  return bracketed ? PASTE_START + body + PASTE_END : body;
}

/** The lines `text` would be sent as. */
export function pastedLineCount(text: string): number {
  return text.replace(/\r\n/g, "\n").replace(/\r/g, "\n").replace(/\n+$/, "").split("\n").length;
}

/**
 * Whether a paste asks first: several lines while the CLI hasn't turned bracketed paste on, where every line break is
 * an Enter that runs what came before it.
 */
export function pasteNeedsConfirm(text: string, bracketed: boolean): boolean {
  return !bracketed && pastedLineCount(text) > 1;
}

/**
 * What dropping files types into the CLI: each full path, in double quotes when it holds a space or a character a shell
 * would read (as Windows Terminal drops them), separated by spaces. Paths the shell has no local file for are skipped.
 */
export function droppedPathsText(paths: readonly (string | undefined)[]): string {
  return paths
    .filter((path): path is string => !!path)
    .map((path) => (/[\s"&|<>^();,'`$%!]/.test(path) ? `"${path.replace(/"/g, "")}"` : path))
    .join(" ");
}

export interface KeyChord {
  readonly key: string;
  readonly ctrlKey: boolean;
  readonly shiftKey: boolean;
  readonly altKey: boolean;
  readonly metaKey: boolean;
}

const ctrlOnly = (e: KeyChord) => e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey;
const none = (e: KeyChord) => !e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey;

/** Plain Ctrl+C copies and Ctrl+X cuts a selection; with none both go to the CLI (Ctrl+C is its interrupt). */
export function copyChord(e: KeyChord): "copy" | "cut" | undefined {
  if (!ctrlOnly(e)) return undefined;
  const key = e.key.toLowerCase();
  return key === "c" ? "copy" : key === "x" ? "cut" : undefined;
}

/** Shift+Insert pastes, as Ctrl+V does. */
export function isShiftInsert(e: KeyChord): boolean {
  return e.key === "Insert" && e.shiftKey && !e.ctrlKey && !e.altKey && !e.metaKey;
}

/**
 * The dashboard's chords even while a terminal has the keyboard: Ctrl+Tab and Ctrl+Shift+Tab (logins), Ctrl+Left and
 * Ctrl+Right (CLI tabs), Ctrl+J (the next CLI waiting on you), F5 (refresh), F2 (rename the CLI's tab) and Ctrl+Shift+B
 * (pause or resume its broadcast), and Ctrl+=, Ctrl+- and Ctrl+0 (the window's zoom). Every other key belongs to the CLI.
 */
export function isKeptChord(e: KeyChord): boolean {
  if (e.key === "F5" || e.key === "F2") return none(e);
  if (e.key.toLowerCase() === "b") return e.ctrlKey && e.shiftKey && !e.altKey && !e.metaKey;
  if (e.key === "Tab") return e.ctrlKey && !e.altKey && !e.metaKey;
  if (e.key === "ArrowLeft" || e.key === "ArrowRight" || e.key === "=" || e.key === "-" || e.key === "0") return ctrlOnly(e);
  return ctrlOnly(e) && e.key.toLowerCase() === "j";
}

/** WPF's terminal font: Cascadia Code at 12 points. */
export const TERMINAL_FONT_PX = 16;

/** The smallest font a followed session is drawn in. */
export const TERMINAL_MIN_FONT_PX = 6;

/**
 * The font at which a session `host` cells big fits a pane that fits `fitted` cells at `fontPx` (WPF's FitFontToPane,
 * M.ORCH-T4320): whole pixels, never over the terminal's own font.
 */
export function followedFontPx(
  fontPx: number,
  fitted: { readonly cols: number; readonly rows: number },
  host: { readonly cols: number; readonly rows: number },
): number {
  const scale = Math.min(fitted.cols / host.cols, fitted.rows / host.rows);
  return Math.max(TERMINAL_MIN_FONT_PX, Math.min(TERMINAL_FONT_PX, Math.floor(fontPx * scale)));
}

/** Lines kept above the screen. */
export const TERMINAL_SCROLLBACK = 10_000;
