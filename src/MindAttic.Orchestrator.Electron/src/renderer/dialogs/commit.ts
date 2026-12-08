import type { EventOf, ResultOf } from "@mindattic/electron-bridge/contract";
import type { TreeNode } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";

/** One project's result as it lands (the commitResult event, Core's ProjectCommitResult with the project by name). */
export type CommitResult = EventOf<typeof contract, "commitResult">;

/** A line Commit + push all printed (the commitLine event). */
export type CommitLine = EventOf<typeof contract, "commitLine">;

/** A roster project on this machine with its changed-file count (cmd.commit.changes). */
export type ProjectChanges = ResultOf<typeof contract, "cmd.commit.changes">[number];

/** A Commit and push projects run's totals (cmd.commit.run). */
export type CommitRunResult = ResultOf<typeof contract, "cmd.commit.run">;

/** A result's outcome, as Core names it (ProjectCommitOutcome). */
export const PUSHED = "Pushed";
export const NOTHING_TO_DO = "NothingToDo";
export const FAILED = "Failed";

/** Each project's changed-file count by name: null isn't a git checkout git can read, absent isn't read yet. */
export type ChangedCounts = Readonly<Record<string, number | null | undefined>>;

/** The counts cmd.commit.changes read, by project name. */
export const changedCounts = (changes: readonly ProjectChanges[]): ChangedCounts =>
  Object.fromEntries(changes.map((c) => [c.name, c.changed ?? null]));

/** The ticket a result names, as the commit windows show it (ProjectCommitResult.TicketNote). */
export const ticketNote = (result: CommitResult): string =>
  !result.ticketId ? "" : result.ticketCreated ? `new ticket ${result.ticketId}` : `ticket ${result.ticketId}`;

/** A result's detail, with its ticket added when the detail doesn't name it already (ProjectCommitResult.DetailWithTicket). */
export const detailWithTicket = (result: CommitResult): string =>
  !result.ticketId || result.detail.includes(result.ticketId) ? result.detail : `${result.detail} (${ticketNote(result)})`;

// ---- Commit and push projects (CommitProjectsWindow) ----

export const COMMIT_PROJECTS_TITLE = "Commit and push projects";
export const COMMIT_PROJECTS_HEADER = "Pick the projects to commit and push, one message for all of them.";
export const COMMIT_PROJECTS_TIP = "Commit each picked project's whole working tree under this message, pull --rebase and push it";
export const PICK_CHANGED_TIP = "Pick every project whose working tree has changes";

/** What closing the window mid-run says. */
export const STILL_PUSHING = "Still pushing; it closes once the run is done.";

/** The projects with a folder here (ProjectRoster.OnThisMachine): one that isn't cloned yet has nothing to commit. */
export const onThisMachine = <T extends { readonly notCloned: boolean }>(projects: readonly T[]): T[] =>
  projects.filter((p) => !p.notCloned);

/** Every leaf key under `node` (itself when it is a leaf). */
export function leavesUnder<T>(node: TreeNode<T>): string[] {
  if (node.divider) return [];
  return node.children ? node.children.flatMap(leavesUnder) : [node.key];
}

/** What a node's box shows: a leaf its own tick; a branch all (true), none (false) or some ("mixed") of its leaves, and so on up. */
export function checkState<T>(node: TreeNode<T>, checked: ReadonlySet<string>): boolean | "mixed" {
  const leaves = leavesUnder(node);
  const picked = leaves.filter((k) => checked.has(k)).length;
  return picked === 0 ? false : picked === leaves.length ? true : "mixed";
}

/**
 * A click on a node's box. A leaf flips; a branch never lands on indeterminate: it clears everything under it when all of it
 * is picked, and picks everything under it otherwise.
 */
export function toggleNode<T>(node: TreeNode<T>, checked: ReadonlySet<string>): Set<string> {
  const next = new Set(checked);
  const pick = checkState(node, checked) !== true;
  for (const key of leavesUnder(node)) {
    if (pick) next.add(key);
    else next.delete(key);
  }
  return next;
}

/** Pick changed: every project with more than 0 changed files, whatever was picked before. */
export const pickChanged = (projects: readonly { readonly name: string }[], counts: ChangedCounts): Set<string> =>
  new Set(projects.filter((p) => (counts[p.name] ?? 0) > 0).map((p) => p.name));

/** Pick changed is on once any project has changes. */
export const canPickChanged = (counts: ChangedCounts): boolean => Object.values(counts).some((n) => (n ?? 0) > 0);

/** Clear: nothing picked. */
export const clearPicks = (): Set<string> => new Set();

/** A leaf's label: its name, then its changed-file count once git status has been read. */
export const leafLabel = (label: string, count: number | null | undefined): string =>
  count === undefined ? label : count === null ? `${label}  (not a git checkout)` : count > 0 ? `${label}  (${String(count)} changed)` : label;

/** The commit button's text: "Commit and push", or "Commit and push N project(s)". */
export const commitLabel = (picked: number): string =>
  picked === 0 ? "Commit and push" : `Commit and push ${String(picked)} project${picked === 1 ? "" : "s"}`;

/** The commit button runs when no run is going, something is picked and the message isn't blank. */
export const canCommit = (busy: boolean, picked: number, message: string): boolean => !busy && picked > 0 && message.trim().length > 0;

/** What a Commit and push projects run tells the window. */
export type CommitRunEvent =
  | { readonly kind: "started"; readonly count: number }
  | { readonly kind: "result"; readonly result: CommitResult }
  /** The run itself threw: counted as a failure. */
  | { readonly kind: "error"; readonly message: string }
  /** The run is over: `totals` is what cmd.commit.run answered, none when the call itself failed. */
  | { readonly kind: "done"; readonly totals?: CommitRunResult };

/** A Commit and push projects run as the window shows it. */
export interface CommitRun {
  readonly lines: readonly string[];
  readonly busy: boolean;
  readonly pushed: number;
  readonly nothing: number;
  readonly failed: number;
  /** Tickets the run created, then the ones its message named, each once in the order heard. */
  readonly created: readonly string[];
  readonly used: readonly string[];
}

/** Before a run: the output keeps `lines` from earlier runs. */
export const commitRunStart = (lines: readonly string[] = []): CommitRun => ({
  lines,
  busy: false,
  pushed: 0,
  nothing: 0,
  failed: 0,
  created: [],
  used: [],
});

/** The run after `event` (CommitProjectsWindow.CommitAsync). */
export function commitRunReduce(run: CommitRun, event: CommitRunEvent): CommitRun {
  switch (event.kind) {
    case "started":
      return { ...commitRunStart([...run.lines, `Committing and pushing ${String(event.count)} project(s)…`]), busy: true };
    case "result": {
      const { result } = event;
      const id = result.ticketId;
      const fresh = !!id && !run.created.includes(id) && !run.used.includes(id);
      return {
        ...run,
        lines: [...run.lines, `  ${result.project}: ${detailWithTicket(result)}`],
        pushed: run.pushed + (result.outcome === PUSHED ? 1 : 0),
        nothing: run.nothing + (result.outcome === NOTHING_TO_DO ? 1 : 0),
        failed: run.failed + (result.outcome === FAILED ? 1 : 0),
        created: fresh && result.ticketCreated ? [...run.created, id] : run.created,
        used: fresh && !result.ticketCreated ? [...run.used, id] : run.used,
      };
    }
    case "error":
      return { ...run, lines: [...run.lines, `  ${event.message}`], failed: run.failed + 1 };
    case "done": {
      const { pushed, nothingToDo, failed, error } = event.totals ?? { pushed: run.pushed, nothingToDo: run.nothing, failed: run.failed };
      return {
        ...run,
        busy: false,
        pushed,
        nothing: nothingToDo,
        failed,
        lines: [
          ...run.lines,
          ...(error ? [`  ${error}`] : []),
          `Done: ${String(pushed)} pushed, ${String(nothingToDo)} with nothing to do, ${String(failed)} failed.`,
          ...(run.created.length > 0 ? [`New tickets: ${run.created.join(", ")}`] : []),
          ...(run.used.length > 0 ? [`Tickets named: ${run.used.join(", ")}`] : []),
        ],
      };
    }
  }
}

// ---- Commit one project (CommitProjectWindow) ----

export const commitProjectTitle = (name: string): string => `Commit ${name}`;
export const commitProjectPrompt = (name: string): string =>
  `Commit message for ${name}. Save commits its whole working tree, pulls --rebase and pushes it.`;
export const COMMIT_PROJECT_TIP = "Commit this project's working tree under the message, pull --rebase and push it";
export const READING_STATUS = "Reading its git status…";
export const COMMITTING_STATUS = "Committing and pushing…";

/** The status once the project's git status is read. */
export const changedStatus = (count: number | null): string =>
  count === null
    ? "Not a git checkout git can read."
    : count === 0
      ? "No changed files (unpushed commits, if any, are still pushed)."
      : count === 1
        ? "1 changed file."
        : `${String(count)} changed files.`;

/** Commit project's window: `status` is what it says under the message. */
export interface CommitProject {
  readonly status: string;
  readonly running: boolean;
  /** The commit landed (or had nothing to do): Save is Close. A failure leaves it false so the message can be fixed. */
  readonly finished: boolean;
}

export type CommitProjectEvent =
  | { readonly kind: "changes"; readonly count: number | null }
  | { readonly kind: "started" }
  | { readonly kind: "result"; readonly result: CommitResult };

export const commitProjectStart = (): CommitProject => ({ status: READING_STATUS, running: false, finished: false });

/** The window after `event`; a changed-file count that arrives once a run has started or ended is dropped. */
export function commitProjectReduce(state: CommitProject, event: CommitProjectEvent): CommitProject {
  switch (event.kind) {
    case "changes":
      return state.running || state.finished ? state : { ...state, status: changedStatus(event.count) };
    case "started":
      return state.running || state.finished ? state : { status: COMMITTING_STATUS, running: true, finished: false };
    case "result":
      return { status: detailWithTicket(event.result), running: false, finished: event.result.outcome !== FAILED };
  }
}

/** Save, turning into Close once the commit is done. */
export const saveLabel = (state: CommitProject): string => (state.finished ? "Close" : "Save");

/** Save runs when it is Close, or when no run is going and the message isn't blank. */
export const canSave = (state: CommitProject, message: string): boolean =>
  state.finished || (!state.running && message.trim().length > 0);

/** The message and Cancel are locked during a run and after one that landed. */
export const messageLocked = (state: CommitProject): boolean => state.running || state.finished;

// ---- Commit + push all dirty projects (CommitAllWindow) ----

export const COMMIT_ALL_TITLE = "Commit + push every dirty project";
export const COMMIT_ALL_PROMPT = "One commit message for every project with changes (blank: a default one). Clean projects are skipped.";
export const COMMIT_ALL_LABEL = "Commit + push all";

/** The message Commit + push all runs under: trimmed, or null (the default one) when blank. */
export const commitAllMessage = (text: string): string | null => text.trim() || null;

/** The tickets a result line says its commit created ("new ticket ID", CommitAllWindow.CreatedTickets). */
export const createdTickets = (line: string): string[] =>
  [...line.matchAll(/\bnew ticket ((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)\b/g)].map((m) => m[1] ?? "");

export type CommitAllEvent =
  | { readonly kind: "started"; readonly message: string | null }
  | ({ readonly kind: "line" } & CommitLine)
  /** The run itself threw: it ends with failures. */
  | { readonly kind: "error"; readonly message: string }
  | { readonly kind: "done"; readonly exitCode: number };

/** A Commit + push all run as the window shows it. */
export interface CommitAll {
  readonly lines: readonly string[];
  readonly running: boolean;
  /** The run is over, however it went: the button is Close. */
  readonly finished: boolean;
  readonly errored: boolean;
  readonly created: readonly string[];
}

export const commitAllStart = (): CommitAll => ({ lines: [], running: false, finished: false, errored: false, created: [] });

/** The run after `event` (CommitAllWindow.CommitAsync). */
export function commitAllReduce(run: CommitAll, event: CommitAllEvent): CommitAll {
  switch (event.kind) {
    case "started":
      return {
        ...commitAllStart(),
        running: true,
        lines: [
          event.message === null
            ? "Committing every dirty project under the default message…"
            : `Committing every dirty project as "${event.message}"…`,
        ],
      };
    case "line":
      return {
        ...run,
        lines: [...run.lines, event.line],
        created: [...run.created, ...createdTickets(event.line).filter((id, i, all) => !run.created.includes(id) && all.indexOf(id) === i)],
      };
    case "error":
      return { ...run, lines: [...run.lines, event.message], errored: true };
    case "done":
      return {
        ...run,
        running: false,
        finished: true,
        lines: [
          ...run.lines,
          "",
          event.exitCode === 0 && !run.errored
            ? "Done: every project committed and pushed, or had nothing to commit."
            : "Done, with failures: see the lines above.",
          ...(run.created.length > 0 ? [`New tickets: ${run.created.join(", ")}`] : []),
        ],
      };
  }
}

/** Commit + push all, turning into Close once the run is over. */
export const commitAllLabel = (run: CommitAll): string => (run.finished ? "Close" : COMMIT_ALL_LABEL);

/** The button runs before a run (a blank message is the default one) and closes after it; not during. */
export const canCommitAll = (run: CommitAll): boolean => !run.running;
