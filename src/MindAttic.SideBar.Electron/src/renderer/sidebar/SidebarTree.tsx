import { ProgressBar, toast, TreeView, type TreeNode, type TreeRowState } from "@mindattic/electron-react";
import { useRoute } from "@mindattic/electron-shell";
import { useMemo, useRef, useState, type DragEvent, type MouseEvent, type ReactNode } from "react";
import { openRoute } from "../app/routes";
import { openPeerChat } from "../chat/peerChat";
import { openOpenProjectDialog } from "../dialogs/OpenProjectDialog";
import { pointedCli, renameCli } from "../app/keymap";
import { host } from "../host";
import { tabDropPlan, treeDropPlan } from "../tabs/drops";
import { loginOfTab } from "../tabs/tabStrip";
import { carriesTab, draggedTab, useRunDrop } from "../tabs/useDrops";
import { bandTone, cardOf } from "./loginCards";
import { LoginCard, PacingHeader } from "./LoginCard";
import { ProviderPacing } from "./ProviderPacing";
import { showOnly, useCliPrefs, withPins } from "./cliPrefs";
import { LeafRow } from "./rows/LeafRow";
import { MachineRow } from "./rows/MachineRow";
import {
  chatsOfLogin,
  expandedKeysOf,
  expansionChanges,
  localExpandedKeys,
  paneKeys,
  repoGroupKeys,
  peerCliParams,
  peerLost,
  peerTabId,
  rowOfKey,
  sidebarKeys,
  sidebarNodes,
  treeRowHeight,
  type SidebarCli,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarRow,
  usedBand,
  type SidebarSlice,
} from "./sidebarNodes";

/** A login row as a drop target for a CLI tab dragged from the tab strip: the drop moves the CLI to this login. */
/** Where this machine's fold is kept (M.ORCH-T5251): "1" when its chevron folded it. */
const THIS_CLOSED_KEY = "orch.thisMachineClosed";

/** The panes folded here (M.ORCH-T5414), kept across restarts: their keys, as JSON. Every pane starts open. */
const CLOSED_PANES_KEY = "orch.closedPanes";

const closedPanesStored = (): ReadonlySet<string> => {
  try {
    const keys: unknown = JSON.parse(globalThis.localStorage.getItem(CLOSED_PANES_KEY) ?? "[]");
    return new Set(Array.isArray(keys) ? keys.filter((key): key is string => typeof key === "string") : []);
  } catch {
    return new Set();
  }
};

function TabDropZone({
  machine,
  login,
  children,
}: {
  readonly machine: SidebarMachine;
  readonly login: SidebarLogin;
  readonly children: ReactNode;
}) {
  const tabs = host.useHostState("tabs");
  const runDrop = useRunDrop();
  const [over, setOver] = useState(false);
  const onDragOver = (event: DragEvent<HTMLDivElement>) => {
    if (!carriesTab(event) || login.locked) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = "move";
    setOver(true);
  };
  const onDrop = (event: DragEvent<HTMLDivElement>) => {
    setOver(false);
    const tabId = draggedTab(event);
    const from = tabId ? loginOfTab(tabs, tabId) : undefined;
    if (!tabId || !from) return;
    event.preventDefault();
    runDrop(tabDropPlan(tabId, from.login, { machine, login }));
  };
  return (
    <div
      className={over ? "orch-tab-drop orch-tab-drop--over" : "orch-tab-drop"}
      onDragOver={onDragOver}
      onDragLeave={() => {
        setOver(false);
      }}
      onDrop={onDrop}
    >
      {children}
    </div>
  );
}

/** A row of the tree; every row under a lost machine's header is greyed with it (M.ORCH-T5478). */
function renderRow(node: TreeNode<SidebarRow>, _state: TreeRowState) {
  const row = node.data;
  if (!row) return node.label;
  const content = rowContent(row);
  return row.kind !== "machine" && "machine" in row && peerLost(row.machine) ? (
    <span className="orch-peer-lost">{content}</span>
  ) : (
    content
  );
}

function rowContent(row: SidebarRow) {
  switch (row.kind) {
    case "machine":
      return <MachineRow machine={row.machine} />;
    case "login":
      return (
        <TabDropZone machine={row.machine} login={row.login}>
          <LoginCard login={row.login} />
        </TabDropZone>
      );
    case "pane":
      return <span className="orch-sidebar-row orch-sidebar-pane">{row.title}</span>;
    case "pacingUser":
      return <PacingHeader login={row.login} />;
    case "pacingProvider":
      return <ProviderPacing usage={row.usage} capPercent={row.capPercent} />;
    case "repoGroup":
      return (
        <span className="orch-repo-group">
          <span className="orch-repo-group__name">{row.repo}</span>
          <span className="orch-repo-group__count">{row.count}</span>
        </span>
      );
    case "resource":
      // Every bar in one block (M.ORCH-T5238, M.ORCH-T5242), drawn by the first row over the empty rows that keep its room.
      if (row.bars.length === 0) return null;
      return (
        <span className="orch-resources__cluster">
          {row.bars.map((bar) => (
            <ProgressBar
              key={bar.label}
              className="orch-resources__bar orch-resources__bar--row"
              value={Math.min(100, Math.max(0, bar.usedPercent ?? 0))}
              tone={bandTone(usedBand(bar.usedPercent))}
              label={`${bar.label} ${bar.text}`}
              before={bar.label}
              after={bar.text}
            />
          ))}
        </span>
      );
    case "capacity":
      return <span className="orch-resources__capacity">{row.text}</span>;
    default:
      return <LeafRow row={row} />;
  }
}

/**
 * The left tree: machines > logins > CLIs from the sidebar slice. Machine and login expansion is the mesh's (sent with
 * cmd.sidebar.setExpanded, drawn from the slice); the selection follows the routed CLI and is this machine's own. "+ Add"
 * opens Open Project for this machine's login; another machine's is off (a CLI starts from its own UI). Another
 * machine's terminal CLI row does the same with that CLI's window here, attached over the mesh link (M.ORCH-T5480). A chat row (this machine's chats
 * slice) routes to cli/{chatId}. This machine's terminal CLI row brings that CLI's own window front and center
 * (cmd.cli.focus, M.ORCH-T5111), opening it when none is; SideBar draws no copy of it. A CLI row drags onto
 * another login to move it, a login row within its machine to reorder, and a tab from the strip drops on a login row.
 */
export function SidebarTree() {
  const slice = host.useHostState("sidebar");
  const logins = host.useHostState("logins");
  const agents = host.useHostState("agents");
  const chats = host.useHostState("chats");
  const stats = host.useHostState("hostStats");
  const providerUsage = host.useHostState("providerUsage");
  const setExpanded = host.useHostCall("cmd.sidebar.setExpanded");
  const focusWindow = host.useHostCall("cmd.cli.focus");
  const [localOpen, setLocalOpen] = useState<ReadonlySet<string>>(new Set());
  // This machine folded by its chevron (M.ORCH-T5251), kept across restarts.
  const [thisClosed, setThisClosed] = useState(() => localStorage.getItem(THIS_CLOSED_KEY) === "1");
  const route = useRoute();
  const runDrop = useRunDrop();
  const prefs = useCliPrefs();

  const nodes = useMemo(
    () =>
      sidebarNodes(slice, agents, chats, (email) => cardOf(logins, email)?.color ?? undefined, stats, {
        pinned: prefs.pinned,
        waitingFirst: prefs.waitingFirst,
        byRepo: prefs.byRepo,
        onlyLogin: prefs.onlyLogin,
        planOf: (email) => cardOf(logins, email)?.billing,
        providerUsage,
      }),
    [slice, agents, chats, logins, stats, providerUsage, prefs.pinned, prefs.waitingFirst, prefs.byRepo, prefs.onlyLogin],
  );
  // Repo groups (M.ORCH-T5129) start open; the ones closed here stay closed.
  const [closedGroups, setClosedGroups] = useState<ReadonlySet<string>>(new Set());
  const groupKeys = useMemo(() => repoGroupKeys(nodes), [nodes]);
  // Pacing, Users and Resources (M.ORCH-T5414) start open; the ones closed here stay closed across restarts.
  const [closedPanes, setClosedPanes] = useState(closedPanesStored);
  const panes = useMemo(() => paneKeys(nodes), [nodes]);
  const expandedKeys = useMemo(() => {
    const keys = expandedKeysOf(slice, localOpen, thisClosed);
    for (const key of groupKeys) if (!closedGroups.has(key)) keys.add(key);
    for (const key of panes) if (!closedPanes.has(key)) keys.add(key);
    return keys;
  }, [slice, localOpen, thisClosed, groupKeys, closedGroups, panes, closedPanes]);
  const selectedKeys = useMemo(() => {
    const tabId = route.params.tabId;
    if (!tabId || !slice) return new Set<string>();
    const keys = slice.machines.flatMap((machine) =>
      machine.logins.flatMap((login) => [
        ...login.clis.filter((cli) => cli.tabId === tabId).map((cli) => sidebarKeys.cli(machine, cli)),
        ...(machine.isThis
          ? chatsOfLogin(login, chats?.chats ?? [])
              .filter((chat) => chat.chatId === tabId)
              .map((chat) => sidebarKeys.chat(machine, chat))
          : []),
      ]),
    );
    return new Set(keys.slice(0, 1));
  }, [route.params.tabId, slice, chats]);

  const onExpandedChange = (keys: ReadonlySet<string>) => {
    setLocalOpen(localExpandedKeys(keys));
    const here = slice?.machines.find((machine) => machine.isThis);
    if (here) {
      const closed = !keys.has(sidebarKeys.machine(here));
      setThisClosed(closed);
      localStorage.setItem(THIS_CLOSED_KEY, closed ? "1" : "0");
    }
    setClosedGroups(new Set(groupKeys.filter((key) => !keys.has(key))));
    const nowClosed = new Set([...closedPanes].filter((key) => !panes.includes(key)));
    for (const key of panes) if (!keys.has(key)) nowClosed.add(key);
    setClosedPanes(nowClosed);
    localStorage.setItem(CLOSED_PANES_KEY, JSON.stringify([...nowClosed]));
    for (const change of expansionChanges(slice, keys)) void setExpanded.call(change);
  };

  const openPeerChatRoute = (machine: SidebarMachine, cli: SidebarCli) => {
    const tabId = peerTabId(machine, cli);
    openPeerChat(tabId, { machine: machine.nodeId, chatId: peerCliParams(machine, cli).sessionId, title: cli.title });
    openRoute({ kind: "cli", tabId });
  };

  // M.ORCH-T5480: a peer's terminal is a real window here as this machine's are, attached over the mesh link.
  const focusPeer = async (machine: SidebarMachine, cli: SidebarCli) => {
    if ((await focusWindow.call(withPins({ tabId: peerTabId(machine, cli) }))) !== true)
      toast({
        kind: "warning",
        title: "Window not shown",
        message: `${cli.title} on ${machine.name} couldn't open here; the log says why.`,
      });
  };

  // A parked CLI's row (M.ORCH-T5558): the same call resumes its conversation, which can be refused (short of memory).
  const resumeParked = async (cli: SidebarCli) => {
    if ((await focusWindow.call(withPins({ tabId: cli.tabId }))) !== true)
      toast({
        kind: "warning",
        title: "Not resumed",
        message: `${cli.title} didn't open; it stays parked if it couldn't start. The log says why.`,
      });
  };

  // A click on the row already selected changes no selection; it still brings that CLI forward (M.ORCH-T5142).
  const handledByChange = useRef(false);
  const onSelectionChange = (keys: ReadonlySet<string>) => {
    handledByChange.current = true;
    setTimeout(() => {
      handledByChange.current = false;
    }, 0);
    const [key] = keys;
    activateKey(key);
  };
  const onTreeClick = (event: MouseEvent<HTMLDivElement>) => {
    if (handledByChange.current || event.button !== 0) return;
    // Only a click on a row, not on its ×, Yes/No or other buttons.
    const target = event.target as HTMLElement;
    if (target.closest("button, a, input")) return;
    // And only on the selected row itself (M.ORCH-T5383): a click on a login, machine or other row must not bring the
    // previously selected CLI's window forward.
    if (target.closest('[role="treeitem"]')?.getAttribute("aria-selected") !== "true") return;
    const [key] = selectedKeys;
    activateKey(key);
  };

  const activateKey = (key: string | undefined) => {
    const row = key === undefined ? undefined : rowOfKey(nodes, key);
    if (row?.kind === "cli") {
      // This machine's terminal CLI is a real window of its own (owner's choice B, M.ORCH-T5111): a click brings it front and
      // center, opening it when none is; SideBar draws no copy of it. A chat has no window and still opens here.
      if (row.machine.isThis && row.cli.kind !== "chat" && row.cli.status === "disabled") void resumeParked(row.cli);
      else if (row.machine.isThis && row.cli.kind !== "chat") void focusWindow.call(withPins({ tabId: row.cli.tabId }));
      else if (row.machine.isThis) openRoute({ kind: "cli", tabId: row.cli.tabId });
      // Another machine's chat opens through UiHost's peer-chat relay (M.ORCH-T4785), a terminal in its own window.
      else if (row.cli.kind === "chat") openPeerChatRoute(row.machine, row.cli);
      else void focusPeer(row.machine, row.cli);
    }
    if (row?.kind === "chat") openRoute({ kind: "cli", tabId: row.chat.chatId });
    if (row?.kind === "add" && row.login.canAdd && row.machine.isThis) openOpenProjectDialog(row.login.email);
  };

  const onlyName = onlyNameOf(slice, prefs.onlyLogin);
  return (
    <>
      {onlyName !== undefined && (
        <div className="orch-only" role="status">
          <span>{`Showing only ${onlyName}`}</span>
          <button
            type="button"
            className="orch-only__all"
            onClick={() => {
              showOnly(null);
            }}
          >
            Show everyone
          </button>
        </div>
      )}
      <TreeView
        className="orch-sidebar-tree"
        label="Machines, logins and CLIs"
        nodes={nodes}
        expandedKeys={expandedKeys}
        onExpandedChange={onExpandedChange}
        selectedKeys={selectedKeys}
        onSelectionChange={onSelectionChange}
        onClick={onTreeClick}
        renderNode={renderRow}
        rowHeight={treeRowHeight(prefs.dense)}
        // M.ORCH-T5129: the kit moves with the arrows and brings a CLI forward with Enter; Delete asks to stop the highlighted
        // CLI, through its row's own ×, so the same confirm shows. Shift+F10 and the Menu key open the highlighted row's
        // right-click menu (WCAG 2.1.1).
        onKeyDown={(event) => {
          const active = event.currentTarget.getAttribute("aria-activedescendant");
          const row = active ? document.getElementById(active) : null;
          if (event.key === "ContextMenu" || (event.key === "F10" && event.shiftKey)) {
            const target = row?.querySelector<HTMLElement>(".orch-sidebar-row") ?? row;
            if (!target) return;
            event.preventDefault();
            const box = target.getBoundingClientRect();
            target.dispatchEvent(
              new MouseEvent("contextmenu", {
                bubbles: true,
                cancelable: true,
                clientX: box.left + 16,
                clientY: box.top + box.height / 2,
              }),
            );
            return;
          }
          // F2 renames the CLI under the pointer (M.ORCH-T5405), else the one under the keyboard (M.ORCH-T5247), as its
          // right-click Rename... does.
          if (event.key === "F2") {
            const tabId = pointedCli() ?? row?.querySelector<HTMLElement>("[data-cli-tab]")?.dataset.cliTab;
            if (!tabId) return;
            event.preventDefault();
            event.stopPropagation();
            void renameCli(tabId);
            return;
          }
          if (event.key !== "Delete") return;
          const stop = row?.querySelector<HTMLButtonElement>(".orch-sidebar-leaf__stop");
          if (!stop) return;
          event.preventDefault();
          stop.click();
        }}
        indent={8} /* half a chevron: a node's children sprout from its chevron (M.ORCH-T5241) */
        emptyText={slice ? "No machines" : "Connecting to the backend..."}
        draggableNodes
        dragThreshold={prefs.dragThreshold}
        onNodesDrop={(drop) => {
          runDrop(treeDropPlan(nodes, drop));
        }}
      />
    </>
  );
}

/** The name of the person the tree is showing alone, when that person is on this machine's list (else everyone shows). */
function onlyNameOf(slice: SidebarSlice | undefined, only: string | null): string | undefined {
  if (!only) return undefined;
  const login = slice?.machines
    .find((machine) => machine.isThis)
    ?.logins.find((each) => each.email.toLowerCase() === only);
  return login ? login.name.trim() || login.email : undefined;
}
