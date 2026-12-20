import type { StateOf } from "@mindattic/electron-bridge/contract";
import type { TreeNode } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";
import { chatsOn, isApiKey, type ChatRow } from "../dialogs/newCli";
import type { TabsSlice } from "../tabs/tabStrip";
import { orderClis } from "./cliPrefs";
import type { QuicksaveHandoff } from "./QuicksavesPanel";

/** UiHost's `sidebar` state: machines > logins > CLIs, this node first (Core's SidebarModel). */
export type SidebarSlice = StateOf<typeof contract, "sidebar">;
export type SidebarMachine = SidebarSlice["machines"][number];
export type SidebarLogin = SidebarMachine["logins"][number];
export type SidebarCli = SidebarLogin["clis"][number];
export type AgentsSlice = StateOf<typeof contract, "agents">;
export type AgentEntry = AgentsSlice["logins"][number]["agents"][number];
export type ChatsSlice = StateOf<typeof contract, "chats">;
export type HostStatsSlice = StateOf<typeof contract, "hostStats">;

/** One Resources bar (M.ORCH-T4907, the old dashboard's HostStatsBars): a drive or RAM, its used share and its free-space words. */
export interface ResourceBar {
  readonly label: string;
  /** Used, 0 to 100; null when it can't be read (the bar sits empty). */
  readonly usedPercent: number | null;
  readonly text: string;
}

/** A machine panel's tint (M.ORCH-T4907), as the old dashboard's MeshSidebar.Tint: the machines' lower-cased names in order, the
 * hue 200 + index x 137.508 degrees, at 65% saturation and 60% lightness, alpha 0x18; so every node tints a machine alike. */
export function machineTint(name: string, names: readonly string[]): string {
  const keys = [...new Set([...names, name].map((n) => n.trim().toLowerCase()).filter(Boolean))].sort();
  const hue = (200 + keys.indexOf(name.trim().toLowerCase()) * 137.508) % 360;
  return `hsl(${hue.toFixed(1)} 65% 60% / ${(0x18 / 255).toFixed(3)})`;
}

const percentText = (value: number): string => String(Math.round(Math.min(100, Math.max(0, value))));

/** A drive's words, as the old dashboard's DriveStatusViewModel.FreeText: "122.57 GB (13%) free". */
export function driveText(freeGb: number, usedPercent: number | null): string {
  return `${freeGb.toFixed(2)} GB${usedPercent === null ? "" : ` (${percentText(100 - usedPercent)}%)`} free`;
}

/** RAM's words, as Core's RamFreeLine: "10.5 GB (33%) Free". */
export function ramText(freeGb: number, usedPercent: number | null): string {
  return `${freeGb.toFixed(1)} GB${usedPercent === null ? "" : ` (${percentText(100 - usedPercent)}%)`} Free`;
}

/** `machine`'s Resources bars: this machine's drives then RAM, another machine's RAM from the mesh's node readings. */
export function resourceBars(machine: SidebarMachine, stats: HostStatsSlice | undefined): ResourceBar[] {
  if (!stats) return [];
  if (machine.isThis) {
    const drives = stats.drives.map((drive) => ({
      label: drive.root.replace(/[\\/]+$/, ""),
      usedPercent: drive.usedPercent,
      text: driveText(drive.freeGb, drive.usedPercent),
    }));
    const ram =
      stats.ramFreeGb === null
        ? []
        : [{ label: "RAM", usedPercent: stats.ramUsedPercent, text: ramText(stats.ramFreeGb, stats.ramUsedPercent) }];
    return [...drives, ...ram];
  }
  const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();
  const node = stats.nodes.find((n) => same(n.machine, machine.name) || same(n.machine, machine.nodeId));
  return node
    ? [{ label: "RAM", usedPercent: node.ramUsedPercent, text: ramText(node.ramFreeGb, node.ramUsedPercent) }]
    : [];
}

/** An account's kind from the plan its sign-in names (M.ORCH-T4992): "Team · Max" is a Team seat, then Ultra, Max or Pro; the
 * API key is "API key"; null when no plan is named. */
export function accountKind(email: string, plan: string | null | undefined): string | null {
  if (isApiKey(email)) return "API key";
  if (!plan) return null;
  if (/team/i.test(plan)) return "Team seat";
  if (/ultra/i.test(plan)) return "Ultra";
  if (/max/i.test(plan)) return "Max";
  return plan;
}

/** A machine's capacity at a glance (M.ORCH-T4992): its RAM total and free, the CLIs running there against what its admission
 * still fits (its mesh_resources row's fits; left out outside a mesh), and each account signed in there with its kind: by the plan
 * its sidebar row carries (another node's published mesh_logins plan, M.ORCH-T5329), else `planOf`'s. */
export function capacityLines(
  machine: SidebarMachine,
  stats: HostStatsSlice | undefined,
  planOf: (email: string) => string | null | undefined = () => undefined,
): string[] {
  const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();
  const node = stats?.nodes.find((n) => same(n.machine, machine.name) || same(n.machine, machine.nodeId));
  const lines: string[] = [];
  const free = machine.isThis ? (stats?.ramFreeGb ?? null) : (node?.ramFreeGb ?? null);
  const used = machine.isThis ? (stats?.ramUsedPercent ?? null) : (node?.ramUsedPercent ?? null);
  const total =
    node && node.ramTotalGb > 0 ? node.ramTotalGb : free !== null && used !== null && used < 100 ? (free * 100) / (100 - used) : null;
  if (free !== null) lines.push(`RAM ${total === null ? "" : `${total.toFixed(1)} GB total · `}${free.toFixed(1)} GB free`);
  const running = machine.logins.reduce((n, login) => n + login.clis.filter((cli) => cli.kind === "terminal").length, 0);
  const fits = node?.admissionFits ?? null;
  lines.push(`${String(running)} CLI${running === 1 ? "" : "s"} running${fits === null ? "" : ` · room for ${String(Math.max(0, fits))} more`}`);
  for (const login of machine.logins.filter((l) => l.signedInThere)) {
    const kind = accountKind(login.email, login.plan ?? planOf(login.email));
    lines.push(kind ? `${login.name} · ${kind}` : login.name);
  }
  return lines;
}

/** A bar's band, as Core's LoginCardsModel.BandOf: high from 67% used, mid from 34%. */
export const usedBand = (usedPercent: number | null): "high" | "mid" | "low" =>
  usedPercent !== null && usedPercent >= 67 ? "high" : usedPercent !== null && usedPercent >= 34 ? "mid" : "low";

/**
 * A row's connector on its login's spine, as WPF's LoginTreeChildRow draws it: "tee" for every child but the last, "last"
 * (the "L" elbow, never a tee) for the last, which is always the "+ Add" leaf. The Agents node sits off the spine: "none".
 */
export type Elbow = "tee" | "last" | "none";

/** What a sidebar row shows; the tree's node `data`. */
export type SidebarRow =
  | { readonly kind: "machine"; readonly machine: SidebarMachine }
  | { readonly kind: "login"; readonly machine: SidebarMachine; readonly login: SidebarLogin }
  | {
      readonly kind: "cli";
      readonly machine: SidebarMachine;
      readonly login: SidebarLogin;
      readonly cli: SidebarCli;
      readonly elbow: Elbow;
      /** Listed under its repo rather than its person (M.ORCH-T5129): the row names its person. */
      readonly byRepo?: boolean;
    }
  | {
      readonly kind: "chat";
      readonly machine: SidebarMachine;
      readonly login: SidebarLogin;
      readonly chat: ChatRow;
      readonly elbow: Elbow;
    }
  | {
      readonly kind: "generalPrompt";
      readonly machine: SidebarMachine;
      readonly login: SidebarLogin;
      readonly elbow: Elbow;
    }
  | { readonly kind: "add"; readonly machine: SidebarMachine; readonly login: SidebarLogin; readonly elbow: Elbow }
  // M.ORCH-T5344, M.ORCH-T5490: a login's Open CliLite, a lean chat on ChatHost (Claude Code on the login's plan, or the API key's Messages loop).
  | { readonly kind: "addLite"; readonly machine: SidebarMachine; readonly login: SidebarLogin; readonly elbow: Elbow }
  | { readonly kind: "agents"; readonly login: SidebarLogin; readonly count: number; readonly elbow: Elbow }
  // M.ORCH-T5396: the login's cutoff chart, drawn by the first row over the empty rows after it that keep its room.
  | { readonly kind: "chart"; readonly login: SidebarLogin; readonly first: boolean }
  | { readonly kind: "agent"; readonly agent: AgentEntry }
  // M.ORCH-T5414: one of a machine's three collapsible panes, Pacing, Users and Resources.
  | { readonly kind: "pane"; readonly machine: SidebarMachine; readonly pane: SidebarPane; readonly title: string }
  // M.ORCH-T5414: a person's header in the Pacing pane: their name and usage bars, their cutoff chart under it.
  // M.ORCH-T5419: a pending /quicksave handoff in the Quicksaves pane.
  | { readonly kind: "quicksave"; readonly handoff: QuicksaveHandoff }
  | { readonly kind: "pacingUser"; readonly machine: SidebarMachine; readonly login: SidebarLogin }
  // M.ORCH-T5129: grouped by repo, this machine's CLIs list under a heading per repo.
  | { readonly kind: "repoGroup"; readonly machine: SidebarMachine; readonly repo: string; readonly count: number }
  | { readonly kind: "resource"; readonly machine: SidebarMachine; readonly bars: readonly ResourceBar[] }
  // M.ORCH-T4992: one capacity line under the bars: RAM total and free, CLIs against admission fits, or a signed-in account's kind.
  | { readonly kind: "capacity"; readonly machine: SidebarMachine; readonly text: string };

export type SidebarNode = TreeNode<SidebarRow>;

/** A machine's panes (M.ORCH-T5414), in the order they show (M.ORCH-T5415): the people and their CLIs, the machine's drives
 * and RAM, then every person's cutoff chart together. */
export type SidebarPane = "pacing" | "users" | "resources" | "quicksaves";

export const PANES: readonly { readonly pane: SidebarPane; readonly title: string }[] = [
  { pane: "users", title: "Users" },
  { pane: "resources", title: "Resources" },
  { pane: "pacing", title: "Pacing" },
  { pane: "quicksaves", title: "Quicksaves" },
];

/** The node keys: one per machine, login, CLI, chat and leaf; a CLI's key carries its tab id, a chat's its chat id. */
export const sidebarKeys = {
  machine: (machine: SidebarMachine) => `m|${machine.nodeId}`,
  login: (machine: SidebarMachine, login: SidebarLogin) => `l|${machine.nodeId}|${login.email}`,
  cli: (machine: SidebarMachine, cli: SidebarCli) => `c|${machine.nodeId}|${cli.tabId}`,
  chat: (machine: SidebarMachine, chat: ChatRow) => `h|${machine.nodeId}|${chat.chatId}`,
  generalPrompt: (machine: SidebarMachine, login: SidebarLogin) => `p|${machine.nodeId}|${login.email}`,
  add: (machine: SidebarMachine, login: SidebarLogin) => `a|${machine.nodeId}|${login.email}`,
  addLite: (machine: SidebarMachine, login: SidebarLogin) => `al|${machine.nodeId}|${login.email}`,
  agents: (machine: SidebarMachine, login: SidebarLogin) => `g|${machine.nodeId}|${login.email}`,
  chart: (machine: SidebarMachine, login: SidebarLogin, row: number) => `ch|${machine.nodeId}|${login.email}|${String(row)}`,
  agent: (machine: SidebarMachine, agent: AgentEntry) => `x|${machine.nodeId}|${agent.id}`,
  quicksave: (machine: SidebarMachine, code: string) => `qs|${machine.nodeId}|${code}`,
  pane: (machine: SidebarMachine, pane: SidebarPane) => `pn|${machine.nodeId}|${pane}`,
  pacingUser: (machine: SidebarMachine, login: SidebarLogin) => `pu|${machine.nodeId}|${login.email}`,
  repoGroup: (machine: SidebarMachine, repo: string) => `rg|${machine.nodeId}|${repo.toLowerCase()}`,
  resource: (machine: SidebarMachine, bars: readonly ResourceBar[]) => `rb|${machine.nodeId}|${bars.map((bar) => bar.label).join("+")}`,
};

/** How many Resources bars' worth of space one tree row gives (M.ORCH-T5238): the bars take half the rows they did, closer than
 * WCAG's target spacing by the owner's choice (they're read, never clicked). */
export const BARS_PER_RESOURCE_ROW = 2;

/** How many tree rows a login's cutoff chart takes (M.ORCH-T5396). */
export const CHART_ROWS = 2;

/** A tree row's height in pixels, dense or not. */
export const treeRowHeight = (dense: boolean): number => (dense ? 26 : 34);

/** A login's cutoff chart rows (M.ORCH-T5396), its lead rows (M.ORCH-T5406) shown open or closed: the first draws the chart (its
 * 5-hour window, or its week for an Ultra login) over the empty rows after it, from the login's left edge (M.ORCH-T5412); the
 * API key has no window, so none. */
function chartNodes(machine: SidebarMachine, login: SidebarLogin): SidebarNode[] {
  if (isApiKey(login.email)) return [];
  return Array.from({ length: CHART_ROWS }, (_, i) => ({
    key: sidebarKeys.chart(machine, login, i),
    label: i === 0 ? `${login.name} usage` : "",
    disabled: true,
    data: { kind: "chart" as const, login, first: i === 0 },
  }));
}

/** A machine's Resources rows (M.ORCH-T5117), the Resources pane's body (M.ORCH-T5414): one block of every bar stacked with
 * no gap between them (M.ORCH-T5242), drawn by the first row and running down over the empty rows after it that hold its room
 * (one row for every BARS_PER_RESOURCE_ROW bars); the capacity lines that followed are gone (owner, M.ORCH-T5388). Another machine's (M.ORCH-T5329) show only while peers
 * are turned on (options.peers), from its mesh_resources row's RAM and fits and its logins' published plans; none while the mesh
 * has no reading of it. */
function resourceNodes(
  machine: SidebarMachine,
  stats: HostStatsSlice | undefined,
): SidebarNode[] {
  const bars = resourceBars(machine, stats);
  if (bars.length === 0) return [];
  return Array.from({ length: Math.ceil(bars.length / BARS_PER_RESOURCE_ROW) }, (_, i) => {
    const group = i === 0 ? bars : [];
    return {
      key: i === 0 ? sidebarKeys.resource(machine, bars) : `${sidebarKeys.resource(machine, bars)}|${String(i)}`,
      label: i === 0 ? bars.map((bar) => `${bar.label} ${bar.text}`).join(", ") : "",
      disabled: true,
      data: { kind: "resource" as const, machine, bars: group },
    };
  });
}

/** The Pacing pane's body (M.ORCH-T5414): every person's cutoff chart in one place, each under a header with their name and
 * colour (their weekly and 5-hour bars are on their row in Users, M.ORCH-T5415). The API key has no usage window, so no header. */
function pacingNodes(
  machine: SidebarMachine,
  logins: readonly SidebarLogin[],
  colourOf: (email: string) => string | undefined,
): SidebarNode[] {
  return logins
    .filter((login) => !isApiKey(login.email))
    .map((login) => ({
      key: sidebarKeys.pacingUser(machine, login),
      label: `${login.name} pacing`,
      disabled: true,
      chevron: false,
      band: colourOf(login.email),
      data: { kind: "pacingUser" as const, machine, login },
      // A group with no children, so its chart rows (lead) show under it, open or not.
      children: [],
      lead: chartNodes(machine, login),
    }));
}

/** A pane's node (M.ORCH-T5414), or none when it has nothing to show. */
function paneNode(machine: SidebarMachine, pane: SidebarPane, children: SidebarNode[]): SidebarNode[] {
  if (children.length === 0) return [];
  const title = PANES.find((entry) => entry.pane === pane)?.title ?? pane;
  return [{ key: sidebarKeys.pane(machine, pane), label: title, data: { kind: "pane", machine, pane, title }, children }];
}

/** The connector of spine child `index` of `count`: only the last one is the "L". */
export function elbowOf(index: number, count: number): Elbow {
  return index === count - 1 ? "last" : "tee";
}

/**
 * The General Prompt's stand-in row (WPF's MainViewModel.EnsureGeneralPrompts) no longer shows (owner, 2026-12-15,
 * M.ORCH-T5135): it was always disabled and read as an orphan under each person. Kept as a rule so the row kind stays.
 */
export const showsGeneralPrompt = (_login: SidebarLogin): boolean => false;

/** The chats of `login` that no CLI of it already lists as a tab, so a chat shows once. */
export const chatsOfLogin = (login: SidebarLogin, chats: readonly ChatRow[]): ChatRow[] =>
  chatsOn(chats, login.email).filter((chat) => !login.clis.some((cli) => cli.tabId === chat.chatId));

function loginNode(
  machine: SidebarMachine,
  login: SidebarLogin,
  agents: readonly AgentEntry[],
  chats: readonly ChatRow[],
  band: string | undefined,
  options: SidebarOptions = {},
): SidebarNode {
  const clis = orderClis(login.clis, options.pinned ?? new Set<string>(), options.waitingFirst === true);
  const spine: { key: string; label: string; disabled?: boolean; row: (elbow: Elbow) => SidebarRow }[] = [
    ...clis.map((cli) => ({
      key: sidebarKeys.cli(machine, cli),
      label: cli.title,
      disabled: cli.status === "disabled",
      row: (elbow: Elbow): SidebarRow => ({ kind: "cli", machine, login, cli, elbow }),
    })),
    ...chatsOfLogin(login, chats).map((chat) => ({
      key: sidebarKeys.chat(machine, chat),
      label: chat.title,
      row: (elbow: Elbow): SidebarRow => ({ kind: "chat", machine, login, chat, elbow }),
    })),
    ...(showsGeneralPrompt(login)
      ? [
          {
            key: sidebarKeys.generalPrompt(machine, login),
            label: "General Prompt",
            disabled: true,
            row: (elbow: Elbow): SidebarRow => ({ kind: "generalPrompt", machine, login, elbow }),
          },
        ]
      : []),
    // Open CliLite on every login of this machine (M.ORCH-T5490): a member's runs Claude Code on that login's plan, made lean;
    // the API key's runs the in-process Messages loop on the Vault key (M.ORCH-T5344).
    ...(machine.isThis
      ? [
          {
            key: sidebarKeys.addLite(machine, login),
            label: "Open CliLite",
            disabled: !login.canAdd,
            row: (elbow: Elbow): SidebarRow => ({ kind: "addLite", machine, login, elbow }),
          },
        ]
      : []),
    {
      key: sidebarKeys.add(machine, login),
      label: "Open Claude",
      // Another machine's Open Claude is off: a CLI starts from that machine's own UI (2026-12-12).
      disabled: !login.canAdd || !machine.isThis,
      row: (elbow: Elbow): SidebarRow => ({ kind: "add", machine, login, elbow }),
    },
  ];
  const children: SidebarNode[] = spine.map((child, index) => ({
    key: child.key,
    label: child.label,
    disabled: child.disabled ?? false,
    data: child.row(elbowOf(index, spine.length)),
  }));
  if (agents.length > 0) {
    children.push({
      key: sidebarKeys.agents(machine, login),
      label: "Agents",
      data: { kind: "agents", login, count: agents.length, elbow: "none" },
      children: agents.map((agent) => ({
        key: sidebarKeys.agent(machine, agent),
        label: agent.role,
        data: { kind: "agent", agent },
      })),
    });
  }
  return {
    key: sidebarKeys.login(machine, login),
    label: login.name,
    // The login's colour runs the whole height of the login and its CLIs (M.ORCH-T4907): the kit TreeView's band.
    band,
    data: { kind: "login", machine, login },
    children,
  };
}

/**
 * The tree's nodes: each machine, its logins and under each its CLIs, its chats, the General Prompt's place, "+ Add" and its
 * Agents. The chats slice is this machine's ChatHost's, so chats list under this machine's logins only.
 */
/** How the tree is drawn. */
export interface SidebarOptions {
  /** Other machines' sections too (shuttered by default, M.ORCH-T5117; localStorage orch.peers = "on" brings them back). */
  readonly peers?: boolean;
  /** CLIs pinned to the top of their person (M.ORCH-T5129). */
  readonly pinned?: ReadonlySet<string>;
  /** CLIs waiting on you listed next, after the pinned ones (M.ORCH-T5129). */
  readonly waitingFirst?: boolean;
  /** This machine's CLIs grouped by repo instead of by person (M.ORCH-T5129). */
  readonly byRepo?: boolean;
  /** Only this person's CLIs on this machine (lower-case email); everyone when null or when they aren't listed. */
  readonly onlyLogin?: string | null;
  /** This machine's pending quicksave handoffs, the Quicksaves pane's rows (M.ORCH-T5419); no pane while none. */
  readonly quicksaves?: readonly QuicksaveHandoff[];
  /** A login's plan as its sign-in names it (the logins slice's billing), for the Resources' account kinds (M.ORCH-T4992). */
  readonly planOf?: (email: string) => string | null | undefined;
}

/**
 * The people this machine's tree shows: just <paramref name="only"/> when asked and listed, else everyone, so a person who
 * has gone never leaves the tree empty.
 */
export function loginsShown(machine: SidebarMachine, only: string | null | undefined): readonly SidebarLogin[] {
  if (!machine.isThis || !only) return machine.logins;
  const theirs = machine.logins.filter((login) => login.email.toLowerCase() === only);
  return theirs.length > 0 ? theirs : machine.logins;
}

/** The repo a CLI's row groups under (M.ORCH-T5129): its title, which is its repo unless it was renamed. */
export const repoOfCli = (cli: SidebarCli): string => cli.title.trim() || "(untitled)";

/**
 * This machine's terminal and chat CLIs grouped by repo (M.ORCH-T5129): a heading per repo, A to Z, and under it every person's
 * CLI in that repo, pinned and (when asked) waiting first. People with no CLI, + Add and the General Prompt don't show here;
 * the person view has them.
 */
export function repoGroupNodes(machine: SidebarMachine, options: SidebarOptions = {}): SidebarNode[] {
  const groups = new Map<string, { repo: string; clis: { login: SidebarLogin; cli: SidebarCli }[] }>();
  for (const login of loginsShown(machine, options.onlyLogin))
    for (const cli of login.clis) {
      const repo = repoOfCli(cli);
      const key = repo.toLowerCase();
      const group = groups.get(key) ?? { repo, clis: [] };
      group.clis.push({ login, cli });
      groups.set(key, group);
    }
  return [...groups.values()]
    .sort((a, b) => a.repo.localeCompare(b.repo, undefined, { sensitivity: "base" }))
    .map((group) => {
      const ordered = orderClis(
        group.clis.map((entry) => ({ ...entry, tabId: entry.cli.tabId, status: entry.cli.status })),
        options.pinned ?? new Set<string>(),
        options.waitingFirst === true,
      );
      return {
        key: sidebarKeys.repoGroup(machine, group.repo),
        label: group.repo,
        data: { kind: "repoGroup" as const, machine, repo: group.repo, count: ordered.length },
        children: ordered.map(({ login, cli }, index) => ({
          key: sidebarKeys.cli(machine, cli),
          label: login.name.trim() || login.email,
          disabled: cli.status === "disabled",
          data: { kind: "cli" as const, machine, login, cli, elbow: elbowOf(index, ordered.length), byRepo: true },
        })),
      };
    });
}

export function sidebarNodes(
  slice: SidebarSlice | undefined,
  agents?: AgentsSlice,
  chats?: ChatsSlice,
  colourOf: (email: string) => string | undefined = () => undefined,
  stats?: HostStatsSlice,
  options: SidebarOptions = {},
): SidebarNode[] {
  if (!slice) return [];
  const names = slice.machines.map((machine) => machine.name);
  const agentsOf = (email: string) =>
    agents?.logins.find((entry) => entry.login.toLowerCase() === email.toLowerCase())?.agents ?? [];
  // This machine only unless peers are asked for (owner, 2026-12-14, M.ORCH-T5117): a peer like Omni can't be reached reliably yet.
  return slice.machines
    .filter((machine) => machine.isThis || options.peers === true)
    .map((machine) => ({
      key: sidebarKeys.machine(machine),
      label: machine.name,
      // Each machine reads as its own panel (M.ORCH-T4907): the kit TreeView's tint over the machine and its subtree.
      tint: machineTint(machine.name, names),
      data: { kind: "machine", machine },
      // Three collapsible panes (M.ORCH-T5414), Users, Resources, Pacing (M.ORCH-T5415), Quicksaves (M.ORCH-T5419). Agents are this node's; another
      // machine's logins list only what its node published.
      children: [
        ...paneNode(machine, "users", [
          ...(machine.isThis && options.byRepo === true ? repoGroupNodes(machine, options) : []),
          ...(machine.isThis && options.byRepo === true ? [] : loginsShown(machine, options.onlyLogin)).map((login) =>
            machine.isThis
              ? loginNode(machine, login, agentsOf(login.email), chats?.chats ?? [], colourOf(login.email), options)
              : loginNode(machine, login, [], [], colourOf(login.email), options),
          ),
        ]),
        ...paneNode(machine, "resources", resourceNodes(machine, stats)),
        ...paneNode(machine, "pacing", pacingNodes(machine, loginsShown(machine, options.onlyLogin), colourOf)),
        ...paneNode(
          machine,
          "quicksaves",
          machine.isThis
            ? (options.quicksaves ?? []).map((handoff) => ({
                key: sidebarKeys.quicksave(machine, handoff.code),
                label: handoff.code,
                data: { kind: "quicksave" as const, handoff },
              }))
            : [],
        ),
      ],
    }));
}

/** The machine and login keys the slice has expanded, plus `local` (the Agents nodes, which only this window opens). */
export function expandedKeysOf(
  slice: SidebarSlice | undefined,
  local: ReadonlySet<string> = new Set(),
  thisClosed = false,
): Set<string> {
  const keys = new Set(local);
  for (const machine of slice?.machines ?? []) {
    // This machine starts open (M.ORCH-T5117): its users and their CLIs are what the slide-in sidebar is for. Its chevron
    // still folds it to its one line (M.ORCH-T5251), and it stays folded here (`thisClosed`) until opened again.
    if (machine.isThis ? !thisClosed : machine.expanded) keys.add(sidebarKeys.machine(machine));
    for (const login of machine.logins) if (login.expanded) keys.add(sidebarKeys.login(machine, login));
  }
  return keys;
}

/** A cmd.sidebar.setExpanded call: the machine's node id, the login's email (none for the machine itself) and the new state. */
export interface SetExpanded {
  readonly machine: string;
  readonly login?: string;
  readonly expanded: boolean;
}

/** The cmd.sidebar.setExpanded calls that turn the slice's expansion into `next`; machine and login nodes only. */
export function expansionChanges(slice: SidebarSlice | undefined, next: ReadonlySet<string>): SetExpanded[] {
  const changes: SetExpanded[] = [];
  for (const machine of slice?.machines ?? []) {
    const open = next.has(sidebarKeys.machine(machine));
    if (open !== machine.expanded) changes.push({ machine: machine.nodeId, expanded: open });
    for (const login of machine.logins) {
      const loginOpen = next.has(sidebarKeys.login(machine, login));
      if (loginOpen !== login.expanded)
        changes.push({ machine: machine.nodeId, login: login.email, expanded: loginOpen });
    }
  }
  return changes;
}

/** The Agents node keys in `keys`: their expansion is this window's own. */
export const localExpandedKeys = (keys: ReadonlySet<string>): Set<string> =>
  new Set([...keys].filter((key) => key.startsWith("g|")));

/** The keys of every node of row kind `kind` in <paramref name="nodes"/>, depth-first. */
const keysOfKind = (nodes: readonly SidebarNode[], kind: SidebarRow["kind"]): string[] =>
  nodes.flatMap((node) => [...(node.data?.kind === kind ? [node.key] : []), ...keysOfKind(node.children ?? [], kind)]);

/** The repo-group keys in <paramref name="nodes"/> (M.ORCH-T5129), inside each machine's Users pane; they start open, and
 * closing one is this window's own. */
export const repoGroupKeys = (nodes: readonly SidebarNode[]): string[] => keysOfKind(nodes, "repoGroup");

/** The pane keys in <paramref name="nodes"/> (M.ORCH-T5414); they start open, and closing one is this window's own. */
export const paneKeys = (nodes: readonly SidebarNode[]): string[] => keysOfKind(nodes, "pane");

/** The tab id of a CLI key, or undefined for any other node. */
export function tabIdOfKey(key: string): string | undefined {
  if (!key.startsWith("c|")) return undefined;
  const rest = key.slice(2);
  return rest.slice(rest.indexOf("|") + 1);
}

/** The row behind node `key` in `nodes`, depth-first; undefined when no node has it. */
export function rowOfKey(nodes: readonly SidebarNode[], key: string): SidebarRow | undefined {
  for (const node of nodes) {
    if (node.key === key) return node.data;
    const found = node.children ? rowOfKey(node.children, key) : undefined;
    if (found) return found;
  }
  return undefined;
}

/** cmd.mesh.stopOnPeer's and cmd.mesh.openPeerTab's params for another machine's CLI: its gateway is the machine's node id, its tab id "gateway/session". */
export function peerCliParams(machine: SidebarMachine, cli: SidebarCli): { gateway: string; sessionId: string } {
  const prefix = `${machine.nodeId}/`;
  return {
    gateway: machine.nodeId,
    sessionId: cli.tabId.startsWith(prefix) ? cli.tabId.slice(prefix.length) : cli.tabId,
  };
}

/** The id of the tab another machine's CLI opens as here: "gateway/session". */
export function peerTabId(machine: SidebarMachine, cli: SidebarCli): string {
  const { gateway, sessionId } = peerCliParams(machine, cli);
  return `${gateway}/${sessionId}`;
}

/** Whether this machine's terminal CLI `tabId` has its own window open (the tabs slice's windowShown, M.ORCH-T4983); false when
 * the tab or its window state isn't known. */
export function windowShownOf(tabs: TabsSlice | undefined, tabId: string): boolean {
  for (const entry of tabs?.logins ?? []) {
    const tab = entry.tabs.find((t) => t.id === tabId);
    if (tab) return tab.windowShown === true;
  }
  return false;
}

/** A sidebar CLI row with its own window's menu and mark (M.ORCH-T4984): this machine's terminal CLI, not a chat. */
export const focusesWindow = (row: Extract<SidebarRow, { kind: "cli" }>): boolean =>
  row.machine.isThis && row.cli.kind === "terminal";
