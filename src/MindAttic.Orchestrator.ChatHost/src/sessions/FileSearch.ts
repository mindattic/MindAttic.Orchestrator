import { execFile } from "node:child_process";

export interface FileMatch {
  readonly path: string;
  readonly score: number;
}

export interface FileSearchOptions {
  /** How long a folder's file list is kept before git is asked again, in milliseconds. */
  readonly ttlMs?: number;
  /** A folder's files, relative with forward slashes; the default asks git. */
  readonly list?: (cwd: string) => Promise<string[]>;
}

const defaultTtlMs = 30_000;

/** The files git tracks under `cwd` and the untracked ones it doesn't ignore, relative to `cwd`; none outside a repo. */
export function gitFiles(cwd: string): Promise<string[]> {
  return new Promise((resolve) => {
    execFile(
      "git",
      ["ls-files", "-z", "--cached", "--others", "--exclude-standard"],
      { cwd, maxBuffer: 256 * 1024 * 1024, windowsHide: true },
      (err, stdout) => {
        resolve(err === null ? [...new Set(stdout.split("\0").filter((file) => file !== ""))] : []);
      },
    );
  });
}

/** Whether `file`'s character at `i` starts a path part or a word; the extension doesn't count as one. */
function startsWord(file: string, i: number, extension: number): boolean {
  if (i === 0) return true;
  if (i === extension) return false;
  const ch = file.charAt(i);
  return "/\\._- ".includes(file.charAt(i - 1)) || (ch !== ch.toLowerCase() && ch === ch.toUpperCase());
}

function matchFrom(query: string, file: string, start: number, name: number): number | null {
  const lower = file.toLowerCase();
  const extension = file.lastIndexOf(".") + 1;
  let score = 0;
  let run = 0;
  let last = -2;
  let at = start;
  for (const ch of query) {
    const i = lower.indexOf(ch, at);
    if (i < 0) return null;
    run = i === last + 1 ? run + 1 : 0;
    score += 1 + run * 2;
    if (startsWord(file, i, extension)) score += 3;
    if (i >= name) score += 1;
    last = i;
    at = i + 1;
  }
  return score - file.length / 100;
}

/**
 * How well `query` matches `file` as a subsequence, case ignored; null when its characters aren't there in order.
 * Runs of adjacent characters, starts of a path part or word, and the file's name score higher; a longer path lower.
 */
export function fuzzyScore(query: string, file: string): number | null {
  const q = query.toLowerCase().replaceAll("\\", "/").replace(/\s+/g, "");
  if (q === "") return 0;
  const name = file.lastIndexOf("/") + 1;
  const inName = matchFrom(q, file, name, name);
  const anywhere = matchFrom(q, file, 0, name);
  if (inName === null) return anywhere;
  return anywhere === null ? inName : Math.max(inName, anywhere);
}

/** `files` matching `query`, best first; ties go to the shorter path, then by name. */
export function rank(files: readonly string[], query: string, limit: number): FileMatch[] {
  const matches: FileMatch[] = [];
  for (const file of files) {
    const score = fuzzyScore(query, file);
    if (score !== null) matches.push({ path: file, score: Math.round(score * 100) / 100 });
  }
  matches.sort((a, b) => b.score - a.score || a.path.length - b.path.length || a.path.localeCompare(b.path));
  return matches.slice(0, limit);
}

/** `chat.searchFiles`: a folder's files for @-mentions, each folder's list kept for the TTL. */
export class FileSearch {
  readonly #ttlMs: number;
  readonly #list: (cwd: string) => Promise<string[]>;
  readonly #cache = new Map<string, { readonly at: number; readonly files: Promise<string[]> }>();

  constructor(options: FileSearchOptions = {}) {
    this.#ttlMs = options.ttlMs ?? defaultTtlMs;
    this.#list = options.list ?? gitFiles;
  }

  async search(cwd: string, query: string, limit: number): Promise<FileMatch[]> {
    let cached = this.#cache.get(cwd);
    if (cached === undefined || Date.now() - cached.at >= this.#ttlMs) {
      cached = { at: Date.now(), files: this.#list(cwd) };
      this.#cache.set(cwd, cached);
    }
    return rank(await cached.files, query, limit);
  }
}
