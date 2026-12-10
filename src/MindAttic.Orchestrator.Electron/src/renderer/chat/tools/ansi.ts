/** How a run of terminal output is drawn: colours as CSS values, null for the default. */
export interface AnsiStyle {
  readonly fg: string | null;
  readonly bg: string | null;
  readonly bold: boolean;
  readonly dim: boolean;
  readonly italic: boolean;
  readonly underline: boolean;
  readonly inverse: boolean;
}

export interface AnsiSpan {
  readonly text: string;
  readonly style: AnsiStyle;
}

export const plainStyle: AnsiStyle = { fg: null, bg: null, bold: false, dim: false, italic: false, underline: false, inverse: false };

const ESC = "\u001b";
const BEL = "\u0007";
/** CSI sequences (SGR is the one kept), OSC sequences ended by BEL or ST, and the two-byte escapes. */
const escapes = new RegExp(`${ESC}\\[([0-9;:?<=>]*)[ -/]*([@-~])|${ESC}\\][^${BEL}${ESC}]*(?:${BEL}|${ESC}\\\\)?|${ESC}[@-_]?`, "g");

/**
 * Terminal output split into runs of one style (M.ORCH-T3670). SGR colours and attributes are kept; every other escape
 * (cursor moves, titles, hyperlinks) is dropped. The text is never HTML: React escapes it where it is drawn.
 */
export function parseAnsi(input: string): AnsiSpan[] {
  const spans: AnsiSpan[] = [];
  let style = plainStyle;
  let from = 0;
  const emit = (text: string) => {
    if (!text) return;
    const last = spans.at(-1);
    if (last?.style === style) spans[spans.length - 1] = { text: last.text + text, style };
    else spans.push({ text, style });
  };
  for (const match of input.matchAll(escapes)) {
    emit(input.slice(from, match.index));
    from = match.index + match[0].length;
    if (match[2] === "m") style = applySgr(style, match[1] ?? "");
  }
  emit(input.slice(from));
  return spans;
}

/** The colour of palette entry `index`: 0-15 from the --orch-ansi-* variables chat.css sets from the theme, 16-255 the xterm cube and greys. */
export function paletteColor(index: number): string {
  if (index < 16) return `var(--orch-ansi-${String(index)})`;
  if (index < 232) {
    const levels = [0, 95, 135, 175, 215, 255];
    const n = index - 16;
    return rgb(levels[Math.floor(n / 36)] ?? 0, levels[Math.floor(n / 6) % 6] ?? 0, levels[n % 6] ?? 0);
  }
  const grey = 8 + (index - 232) * 10;
  return rgb(grey, grey, grey);
}

function rgb(r: number, g: number, b: number): string {
  return `rgb(${String(r)}, ${String(g)}, ${String(b)})`;
}

function applySgr(start: AnsiStyle, params: string): AnsiStyle {
  const codes = params === "" ? [0] : params.split(/[;:]/).map((p) => (p === "" ? 0 : Number(p)));
  let s: AnsiStyle = start;
  for (let i = 0; i < codes.length; i++) {
    const code = codes[i] ?? 0;
    if (code === 0) s = plainStyle;
    else if (code === 1) s = { ...s, bold: true };
    else if (code === 2) s = { ...s, dim: true };
    else if (code === 3) s = { ...s, italic: true };
    else if (code === 4) s = { ...s, underline: true };
    else if (code === 7) s = { ...s, inverse: true };
    else if (code === 22) s = { ...s, bold: false, dim: false };
    else if (code === 23) s = { ...s, italic: false };
    else if (code === 24) s = { ...s, underline: false };
    else if (code === 27) s = { ...s, inverse: false };
    else if (code >= 30 && code <= 37) s = { ...s, fg: paletteColor(code - 30) };
    else if (code >= 90 && code <= 97) s = { ...s, fg: paletteColor(code - 90 + 8) };
    else if (code === 39) s = { ...s, fg: null };
    else if (code >= 40 && code <= 47) s = { ...s, bg: paletteColor(code - 40) };
    else if (code >= 100 && code <= 107) s = { ...s, bg: paletteColor(code - 100 + 8) };
    else if (code === 49) s = { ...s, bg: null };
    else if (code === 38 || code === 48) {
      const mode = codes[i + 1];
      let color: string | null = null;
      if (mode === 5) {
        const index = codes[i + 2];
        if (index !== undefined && index >= 0 && index <= 255) color = paletteColor(index);
        i += 2;
      } else if (mode === 2) {
        const [r, g, b] = [codes[i + 2], codes[i + 3], codes[i + 4]];
        if (r !== undefined && g !== undefined && b !== undefined) color = rgb(r, g, b);
        i += 4;
      } else i += 1;
      if (color !== null) s = code === 38 ? { ...s, fg: color } : { ...s, bg: color };
    }
  }
  return s;
}
