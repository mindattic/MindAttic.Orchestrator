import type { SidebarMachine } from "./sidebarNodes";

// The slide-in sidebar's Find (M.ORCH-T5121), the Legion panel's top picks (docs/research/SIDEBAR_IMPROVEMENTS_VOTE.md): with
// nothing typed it lists the CLIs waiting on you, across every person; typing narrows every CLI on this machine by its title
// (its repo) or its person. Kept apart from its React so it can be tested alone.

/** One CLI the finder offers. */
export interface FoundCli {
  readonly tabId: string;
  readonly title: string;
  /** Its person's name, or the part of their email before the @. */
  readonly person: string;
  readonly status: string | null;
  /** What it asks, while it's waiting on you. */
  readonly asking: string | null;
  /** Which question that is, for an answer to name (M.ORCH-T5571). */
  readonly askingId?: string | null;
}

/** The most the finder lists: one per number key. */
export const FIND_LIMIT = 9;

/** Whether a CLI is waiting on you. */
export const waitingOnYou = (status: string | null): boolean => status === "asking";

/** How many of <paramref name="clis"/> wait on you (M.ORCH-T5130), as the person and machine rows and the tray say it. One count everywhere (review fix): chat CLIs and the snoozed ones in <paramref name="skip"/> aren't counted. */
export const waitingCountOf = (
  clis: readonly { readonly status: string | null; readonly kind?: string; readonly tabId?: string }[],
  skip: ReadonlySet<string> = new Set(),
): number =>
  clis.filter(
    (cli) => cli.kind !== "chat" && waitingOnYou(cli.status) && (cli.tabId === undefined || !skip.has(cli.tabId)),
  ).length;

/**
 * Whether <paramref name="machines"/> is a whole, settled list (review fix, M.ORCH-T5130): some machine listed and every one
 * online with no problem. Only then may a CLI missing from it count as gone; an offline machine's CLIs are only out of sight.
 */
export const machinesSettled = (
  machines: readonly { readonly online: boolean; readonly problem: string | null }[] | undefined,
): boolean =>
  (machines ?? []).length > 0 && (machines ?? []).every((machine) => machine.online && machine.problem === null);

/** This machine's terminal CLIs as the finder sees them, in tree order. */
export function findableClis(machines: readonly SidebarMachine[] | undefined): FoundCli[] {
  return (machines ?? [])
    .filter((machine) => machine.isThis)
    .flatMap((machine) =>
      machine.logins.flatMap((login) =>
        login.clis
          .filter((cli) => cli.kind !== "chat")
          .map((cli) => ({
            tabId: cli.tabId,
            title: cli.title,
            person: login.name.trim() || (login.email.split("@")[0] ?? login.email),
            status: cli.status,
            asking: cli.status === "asking" ? (cli.askingText ?? null) : null,
            ...(cli.status === "asking" && cli.askingId ? { askingId: cli.askingId } : {}),
          })),
      ),
    );
}

/** What else Find knows about each CLI (M.ORCH-T5130): its ticket and what it's doing, which typing also matches, and which
 * CLIs are pinned, which list right after the waiting ones. */
export interface FindExtras {
  readonly ticketOf?: (tabId: string) => string | undefined;
  readonly doingOf?: (tabId: string) => string | undefined;
  readonly pinned?: ReadonlySet<string>;
}

/**
 * What the finder lists for <paramref name="query"/>: nothing typed, the CLIs waiting on you; typed, every CLI whose title,
 * person, ticket or doing holds each word typed (any case). Those waiting on you first, then pinned ones, then the rest. At most
 * FIND_LIMIT.
 */
/** Find's filters (M.ORCH-T5130): "is:" and a state, by what each keeps. */
export const FIND_STATES: Readonly<Record<string, (cli: FoundCli, pinned: ReadonlySet<string>) => boolean>> = {
  waiting: (cli) => waitingOnYou(cli.status),
  asking: (cli) => waitingOnYou(cli.status),
  busy: (cli) => cli.status === "busy",
  idle: (cli) => cli.status === "idle",
  pinned: (cli, pinned) => pinned.has(cli.tabId),
};

/**
 * Whether <paramref name="cli"/> answers one word of a Find query (M.ORCH-T5130): "is:idle" (and busy, waiting, pinned) its
 * state, "@amy" the start of its person's name, anything else a piece of its repo, person, ticket or what it's doing. An
 * unknown "is:" matches nothing, so a typo shows it rather than everything.
 */
export function findWordMatches(word: string, cli: FoundCli, text: string, pinned: ReadonlySet<string>): boolean {
  if (word.startsWith("is:")) return FIND_STATES[word.slice(3)]?.(cli, pinned) ?? false;
  if (word.startsWith("@") && word.length > 1) return cli.person.toLowerCase().startsWith(word.slice(1));
  return text.includes(word);
}

export function findClis(clis: readonly FoundCli[], query: string, extras: FindExtras = {}): FoundCli[] {
  const words = query
    .toLowerCase()
    .split(/\s+/)
    .filter((word) => word !== "");
  const pinned = extras.pinned ?? new Set<string>();
  const matches =
    words.length === 0
      ? clis.filter((cli) => waitingOnYou(cli.status))
      : clis.filter((cli) => {
          const text =
            `${cli.title} ${cli.person} ${extras.ticketOf?.(cli.tabId) ?? ""} ${extras.doingOf?.(cli.tabId) ?? ""}`.toLowerCase();
          return words.every((word) => findWordMatches(word, cli, text, pinned));
        });
  return [
    ...matches.filter((cli) => waitingOnYou(cli.status)),
    ...matches.filter((cli) => !waitingOnYou(cli.status) && pinned.has(cli.tabId)),
    ...matches.filter((cli) => !waitingOnYou(cli.status) && !pinned.has(cli.tabId)),
  ].slice(0, FIND_LIMIT);
}

/** The heading over the list: how many wait on you, or how many match. */
export function findHeading(query: string, found: readonly FoundCli[], all: readonly FoundCli[]): string {
  if (query.trim() === "") {
    const waiting = all.filter((cli) => waitingOnYou(cli.status)).length;
    return waiting === 0 ? "Nothing is waiting on you" : `${String(waiting)} waiting on you`;
  }
  return found.length === 0 ? "No CLI matches" : `${String(found.length)} match${found.length === 1 ? "" : "es"}`;
}

/** Each CLI's status, by tab id: what the waiting notifications compare against (M.ORCH-T5123). */
export type StatusSnapshot = ReadonlyMap<string, string | null>;

/** A snapshot of <paramref name="clis"/>'s statuses. */
export const snapshotOf = (clis: readonly FoundCli[]): StatusSnapshot =>
  new Map(clis.map((cli) => [cli.tabId, cli.status]));

/**
 * The CLIs that started waiting on you since <paramref name="before"/>: waiting now, and either not waiting then or new since
 * (a CLI that starts out asking counts). With no snapshot yet (SideBar just started) none do, so a restart doesn't announce
 * everything already waiting.
 */
export function newlyWaiting(before: StatusSnapshot | undefined, now: readonly FoundCli[]): FoundCli[] {
  if (!before) return [];
  return now.filter((cli) => waitingOnYou(cli.status) && !waitingOnYou(before.get(cli.tabId) ?? null));
}

/** A waiting notification's words: its title names the CLI, its body the person and what it asks. */
export function waitingNotice(cli: FoundCli): { readonly title: string; readonly body: string } {
  const asks = cli.asking?.trim() ?? "";
  return {
    title: `${cli.title} is waiting on you`,
    body: `${cli.person}: ${asks === "" ? "it's asking something." : asks}`,
  };
}

/** The notifications for <paramref name="fresh"/> CLIs that just started waiting (M.ORCH-T5130): one each for a single CLI,
 * one together naming them for several at once; each says which CLI a click brings forward. */
export function waitingNotices(
  fresh: readonly FoundCli[],
): { readonly title: string; readonly body: string; readonly tabId: string; readonly tag: string }[] {
  const [first] = fresh;
  if (!first) return [];
  if (fresh.length === 1) return [{ ...waitingNotice(first), tabId: first.tabId, tag: `orch-waiting-${first.tabId}` }];
  const names = fresh.map((cli) => `${cli.title} (${cli.person})`);
  return [
    {
      // Tagged by who is in it, so a later batch is a new notification rather than quietly replacing this one.
      title: `${String(fresh.length)} CLIs are waiting on you`,
      body:
        names.length <= 4 ? names.join(", ") : `${names.slice(0, 3).join(", ")} and ${String(names.length - 3)} more`,
      tabId: first.tabId,
      tag: `orch-waiting-many-${fresh
        .map((cli) => cli.tabId)
        .sort()
        .join(",")}`,
    },
  ];
}

/** What a key in Find does (M.ORCH-T5121, T5125): move the highlight, bring a CLI forward, focus mode on one, or nothing. */
export type FinderKeyAction =
  | { readonly kind: "move"; readonly to: number }
  | { readonly kind: "bring"; readonly index: number }
  | { readonly kind: "solo"; readonly index: number }
  // M.ORCH-T5130: Ctrl+Y / Ctrl+N answer the highlighted CLI's question; Tab moves into the tree.
  | { readonly kind: "answer"; readonly index: number; readonly yes: boolean }
  | { readonly kind: "toTree" }
  | undefined;

/**
 * Find's keys: the arrows move the highlight round the <paramref name="count"/> CLIs listed; Enter brings the highlighted one
 * (<paramref name="at"/>) forward and Shift+Enter puts it in focus mode; with nothing typed, 1-9 bring the one at that
 * place. Anything else is typing. Nothing listed, no CLI is named.
 */
export function finderKeyAction(
  key: string,
  shift: boolean,
  query: string,
  at: number,
  count: number,
  mods: { readonly ctrl?: boolean } = {},
): FinderKeyAction {
  if (mods.ctrl === true && (key === "y" || key === "Y" || key === "n" || key === "N"))
    return count === 0 ? undefined : { kind: "answer", index: Math.min(at, count - 1), yes: key.toLowerCase() === "y" };
  if (key === "Tab" && !shift) return { kind: "toTree" };
  if (key === "ArrowDown" || key === "ArrowUp") {
    if (count === 0) return { kind: "move", to: 0 };
    return { kind: "move", to: (at + (key === "ArrowDown" ? 1 : -1) + count) % count };
  }
  if (key === "Enter")
    return count === 0 ? undefined : { kind: shift ? "solo" : "bring", index: Math.min(at, count - 1) };
  if (query === "" && /^[1-9]$/.test(key)) {
    const index = Number(key) - 1;
    return index < count ? { kind: "bring", index } : undefined;
  }
  return undefined;
}
