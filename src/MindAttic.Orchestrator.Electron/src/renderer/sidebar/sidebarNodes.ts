import type { StateOf } from "@mindattic/electron-bridge/contract";
import type { TreeNode } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";
import { chatsOn, type ChatRow } from "../dialogs/newCli";

/** UiHost's `sidebar` state: machines > logins > CLIs, this node first (Core's SidebarModel). */
export type SidebarSlice = StateOf<typeof contract, "sidebar">;
export type SidebarMachine = SidebarSlice["machines"][number];
export type SidebarLogin = SidebarMachine["logins"][number];
export type SidebarCli = SidebarLogin["clis"][number];
export type AgentsSlice = StateOf<typeof contract, "agents">;
export type AgentEntry = AgentsSlice["logins"][number]["agents"][number];
export type ChatsSlice = StateOf<typeof contract, "chats">;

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
  | { readonly kind: "agents"; readonly login: SidebarLogin; readonly count: number; readonly elbow: Elbow }
  | { readonly kind: "agent"; readonly agent: AgentEntry };

export type SidebarNode = TreeNode<SidebarRow>;

/** The node keys: one per machine, login, CLI, chat and leaf; a CLI's key carries its tab id, a chat's its chat id. */
export const sidebarKeys = {
  machine: (machine: SidebarMachine) => `m|${machine.nodeId}`,
  login: (machine: SidebarMachine, login: SidebarLogin) => `l|${machine.nodeId}|${login.email}`,
  cli: (machine: SidebarMachine, cli: SidebarCli) => `c|${machine.nodeId}|${cli.tabId}`,
  chat: (machine: SidebarMachine, chat: ChatRow) => `h|${machine.nodeId}|${chat.chatId}`,
  generalPrompt: (machine: SidebarMachine, login: SidebarLogin) => `p|${machine.nodeId}|${login.email}`,
  add: (machine: SidebarMachine, login: SidebarLogin) => `a|${machine.nodeId}|${login.email}`,
  agents: (machine: SidebarMachine, login: SidebarLogin) => `g|${machine.nodeId}|${login.email}`,
  agent: (machine: SidebarMachine, agent: AgentEntry) => `x|${machine.nodeId}|${agent.id}`,
};

/** The connector of spine child `index` of `count`: only the last one is the "L". */
export function elbowOf(index: number, count: number): Elbow {
  return index === count - 1 ? "last" : "tee";
}

/**
 * A login with no CLI that is signed in there, not off and not locked shows the General Prompt's place: WPF keeps one General
 * Prompt CLI per eligible login (MainViewModel.EnsureGeneralPrompts), and the row stands in until it opens.
 */
export const showsGeneralPrompt = (login: SidebarLogin): boolean =>
  login.clis.length === 0 && login.signedInThere && !login.off && !login.locked;

/** The chats of `login` that no CLI of it already lists as a tab, so a chat shows once. */
export const chatsOfLogin = (login: SidebarLogin, chats: readonly ChatRow[]): ChatRow[] =>
  chatsOn(chats, login.email).filter((chat) => !login.clis.some((cli) => cli.tabId === chat.chatId));

function loginNode(
  machine: SidebarMachine,
  login: SidebarLogin,
  agents: readonly AgentEntry[],
  chats: readonly ChatRow[],
): SidebarNode {
  const spine: { key: string; label: string; disabled?: boolean; row: (elbow: Elbow) => SidebarRow }[] = [
    ...login.clis.map((cli) => ({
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
    {
      key: sidebarKeys.add(machine, login),
      label: "Add",
      disabled: !login.canAdd,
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
    data: { kind: "login", machine, login },
    children,
  };
}

/**
 * The tree's nodes: each machine, its logins and under each its CLIs, its chats, the General Prompt's place, "+ Add" and its
 * Agents. The chats slice is this machine's ChatHost's, so chats list under this machine's logins only.
 */
export function sidebarNodes(slice: SidebarSlice | undefined, agents?: AgentsSlice, chats?: ChatsSlice): SidebarNode[] {
  if (!slice) return [];
  const agentsOf = (email: string) =>
    agents?.logins.find((entry) => entry.login.toLowerCase() === email.toLowerCase())?.agents ?? [];
  return slice.machines.map((machine) => ({
    key: sidebarKeys.machine(machine),
    label: machine.name,
    data: { kind: "machine", machine },
    // Agents are this node's; another machine's logins list only what its node published.
    children: machine.logins.map((login) =>
      machine.isThis
        ? loginNode(machine, login, agentsOf(login.email), chats?.chats ?? [])
        : loginNode(machine, login, [], []),
    ),
  }));
}

/** The machine and login keys the slice has expanded, plus `local` (the Agents nodes, which only this window opens). */
export function expandedKeysOf(slice: SidebarSlice | undefined, local: ReadonlySet<string> = new Set()): Set<string> {
  const keys = new Set(local);
  for (const machine of slice?.machines ?? []) {
    if (machine.expanded) keys.add(sidebarKeys.machine(machine));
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

/** cmd.mesh.startOnPeer's params for another machine's "+ Add" of `repo` on `login`. */
export const startOnPeerParams = (
  machine: SidebarMachine,
  login: SidebarLogin,
  repo: string,
): { machine: string; login: string; repo: string } => ({
  machine: machine.nodeId,
  login: login.email,
  repo,
});

/** Another machine's "+ Add" hint, as WPF's remote Add window says it. */
export const peerAddHint = (machine: SidebarMachine, login: SidebarLogin): string =>
  `Tick the repos to start a CLI in on ${login.email} on ${machine.name}, then Add. ${machine.name} clones any it doesn't have.`;
