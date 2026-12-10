import { text } from "./summaries";

/** Lines of unchanged text kept around each change in a hunk. */
export const DIFF_CONTEXT_LINES = 3;

/** Above this many old x new lines (after the common ends are trimmed) the middle shows as removed then added. */
const LCS_CELL_LIMIT = 4_000_000;

export interface DiffLine {
  readonly kind: " " | "-" | "+";
  readonly text: string;
}

export interface DiffHunk {
  readonly oldStart: number;
  readonly oldLines: number;
  readonly newStart: number;
  readonly newLines: number;
  readonly lines: readonly DiffLine[];
}

/** What an Edit, MultiEdit, Write or NotebookEdit card shows (M.ORCH-T3669): a diff of its edits, or the new text whole. */
export type FileChange =
  | {
      readonly kind: "diff";
      readonly path: string;
      readonly diff: string;
      readonly added: number;
      readonly removed: number;
      readonly replaceAll: boolean;
    }
  | { readonly kind: "file"; readonly path: string; readonly text: string; readonly lang: string; readonly note: string }
  | null;

export function splitLines(value: string): string[] {
  if (value === "") return [];
  const lines = value.split(/\r?\n/);
  if (lines[lines.length - 1] === "") lines.pop();
  return lines;
}

/** Old and new lines as a line diff: kept lines, then each change's removed lines before its added ones. */
export function lineDiff(oldLines: readonly string[], newLines: readonly string[]): DiffLine[] {
  let head = 0;
  while (head < oldLines.length && head < newLines.length && oldLines[head] === newLines[head]) head++;
  let tail = 0;
  while (
    tail < oldLines.length - head &&
    tail < newLines.length - head &&
    oldLines[oldLines.length - 1 - tail] === newLines[newLines.length - 1 - tail]
  )
    tail++;
  const a = oldLines.slice(head, oldLines.length - tail);
  const b = newLines.slice(head, newLines.length - tail);
  const keep = (lines: readonly string[]): DiffLine[] => lines.map((line) => ({ kind: " ", text: line }));
  return [...keep(oldLines.slice(0, head)), ...middle(a, b), ...keep(oldLines.slice(oldLines.length - tail))];
}

function middle(a: readonly string[], b: readonly string[]): DiffLine[] {
  const removed = (lines: readonly string[]): DiffLine[] => lines.map((line) => ({ kind: "-", text: line }));
  const added = (lines: readonly string[]): DiffLine[] => lines.map((line) => ({ kind: "+", text: line }));
  if (a.length === 0 || b.length === 0 || a.length * b.length > LCS_CELL_LIMIT) return [...removed(a), ...added(b)];
  const width = b.length + 1;
  const lcs = new Uint32Array((a.length + 1) * width);
  for (let i = a.length - 1; i >= 0; i--)
    for (let j = b.length - 1; j >= 0; j--)
      lcs[i * width + j] =
        a[i] === b[j] ? (lcs[(i + 1) * width + j + 1] ?? 0) + 1 : Math.max(lcs[(i + 1) * width + j] ?? 0, lcs[i * width + j + 1] ?? 0);
  const out: DiffLine[] = [];
  const minus: DiffLine[] = [];
  const plus: DiffLine[] = [];
  const flush = () => {
    out.push(...minus, ...plus);
    minus.length = 0;
    plus.length = 0;
  };
  let i = 0;
  let j = 0;
  while (i < a.length || j < b.length) {
    if (i < a.length && j < b.length && a[i] === b[j]) {
      flush();
      out.push({ kind: " ", text: a[i] ?? "" });
      i++;
      j++;
    } else if (j >= b.length || (i < a.length && (lcs[(i + 1) * width + j] ?? 0) >= (lcs[i * width + j + 1] ?? 0))) {
      minus.push({ kind: "-", text: a[i] ?? "" });
      i++;
    } else {
      plus.push({ kind: "+", text: b[j] ?? "" });
      j++;
    }
  }
  flush();
  return out;
}

/** A line diff cut into hunks: each change with up to `context` kept lines either side, close changes joined. */
export function diffHunks(lines: readonly DiffLine[], context = DIFF_CONTEXT_LINES): DiffHunk[] {
  const changed = lines.flatMap((line, index) => (line.kind === " " ? [] : [index]));
  const hunks: DiffHunk[] = [];
  let k = 0;
  while (k < changed.length) {
    const start = Math.max(0, (changed[k] ?? 0) - context);
    let last = changed[k] ?? 0;
    while (k + 1 < changed.length && (changed[k + 1] ?? 0) - last <= 2 * context + 1) last = changed[++k] ?? last;
    const end = Math.min(lines.length, last + context + 1);
    k++;
    let oldLine = 1;
    let newLine = 1;
    for (const line of lines.slice(0, start)) {
      if (line.kind !== "+") oldLine++;
      if (line.kind !== "-") newLine++;
    }
    const body = lines.slice(start, end);
    const oldLines = body.filter((line) => line.kind !== "+").length;
    const newLines = body.filter((line) => line.kind !== "-").length;
    hunks.push({
      oldStart: oldLines === 0 ? oldLine - 1 : oldLine,
      oldLines,
      newStart: newLines === 0 ? newLine - 1 : newLine,
      newLines,
      lines: body,
    });
  }
  return hunks;
}

/** The hunks as unified diff text: an @@ header each, then its lines behind their space, - or + gutter. */
export function formatHunks(hunks: readonly DiffHunk[]): string {
  return hunks
    .flatMap((hunk) => [
      `@@ -${String(hunk.oldStart)},${String(hunk.oldLines)} +${String(hunk.newStart)},${String(hunk.newLines)} @@`,
      ...hunk.lines.map((line) => `${line.kind}${line.text}`),
    ])
    .join("\n");
}

/** Old text against new as a unified diff with DIFF_CONTEXT_LINES of context; empty when they are the same. */
export function unifiedDiff(oldText: string, newText: string): string {
  return formatHunks(diffHunks(lineDiff(splitLines(oldText), splitLines(newText))));
}

/** The language a file's extension names, for the highlighter (which takes aliases and shows unknown ones plain). */
export function languageOf(path: string): string {
  const name = path.split(/[\\/]/).pop() ?? "";
  const dot = name.lastIndexOf(".");
  return dot > 0 ? name.slice(dot + 1).toLowerCase() : "";
}

/** What a file tool's input changes, or null for any other tool or an input without its path. */
export function fileChange(name: string, input: unknown): FileChange {
  const path = text(input, name === "NotebookEdit" ? "notebook_path" : "file_path");
  if (!path) return null;
  switch (name) {
    case "Edit":
      return editsChange(path, [input], field(input, "replace_all") === true);
    case "MultiEdit": {
      const edits = field(input, "edits");
      const list: unknown[] = Array.isArray(edits) ? edits : [];
      return editsChange(path, list, list.some((edit) => field(edit, "replace_all") === true));
    }
    case "Write":
      return { kind: "file", path, text: text(input, "content"), lang: languageOf(path), note: "" };
    case "NotebookEdit": {
      const mode = text(input, "edit_mode") || "replace";
      const cell = text(input, "cell_id");
      const note = `${mode === "insert" ? "Insert" : mode === "delete" ? "Delete" : "Replace"} ${cell ? `cell ${cell}` : "cell"}`;
      const lang = text(input, "cell_type") === "markdown" ? "markdown" : "python";
      return { kind: "file", path, text: mode === "delete" ? "" : text(input, "new_source"), lang, note };
    }
    default:
      return null;
  }
}

function editsChange(path: string, edits: readonly unknown[], replaceAll: boolean): FileChange {
  const diffs: string[] = [];
  let added = 0;
  let removed = 0;
  for (const edit of edits) {
    const lines = lineDiff(splitLines(text(edit, "old_string")), splitLines(text(edit, "new_string")));
    added += lines.filter((line) => line.kind === "+").length;
    removed += lines.filter((line) => line.kind === "-").length;
    const diff = formatHunks(diffHunks(lines));
    if (diff) diffs.push(diff);
  }
  return { kind: "diff", path, diff: diffs.join("\n"), added, removed, replaceAll };
}

function field(input: unknown, key: string): unknown {
  return typeof input === "object" && input !== null ? (input as Record<string, unknown>)[key] : undefined;
}
