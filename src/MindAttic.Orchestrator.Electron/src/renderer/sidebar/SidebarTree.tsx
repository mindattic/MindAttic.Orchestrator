import { TreeView, type TreeNode, type TreeRowState } from "@mindattic/electron-react";
import { useRoute } from "@mindattic/electron-shell";
import { useMemo, useState, type DragEvent, type ReactNode } from "react";
import { openRoute } from "../app/routes";
import { openPeerChat } from "../chat/peerChat";
import { openOpenProjectDialog } from "../dialogs/OpenProjectDialog";
import { host } from "../host";
import { tabDropPlan, treeDropPlan } from "../tabs/drops";
import { loginOfTab } from "../tabs/tabStrip";
import { carriesTab, draggedTab, useRunDrop } from "../tabs/useDrops";
import { LoginCard } from "./LoginCard";
import { openPeerAddDialog } from "./PeerAddDialog";
import { LeafRow } from "./rows/LeafRow";
import { MachineRow } from "./rows/MachineRow";
import {
  chatsOfLogin,
  expandedKeysOf,
  expansionChanges,
  localExpandedKeys,
  peerCliParams,
  peerTabId,
  rowOfKey,
  sidebarKeys,
  sidebarNodes,
  type SidebarCli,
  type SidebarLogin,
  type SidebarMachine,
  type SidebarRow,
} from "./sidebarNodes";

/** A login row as a drop target for a CLI tab dragged from the tab strip: the drop moves the CLI to this login. */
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

function renderRow(node: TreeNode<SidebarRow>, _state: TreeRowState) {
  const row = node.data;
  if (!row) return node.label;
  switch (row.kind) {
    case "machine":
      return <MachineRow machine={row.machine} />;
    case "login":
      return (
        <TabDropZone machine={row.machine} login={row.login}>
          <LoginCard login={row.login} />
        </TabDropZone>
      );
    default:
      return <LeafRow row={row} />;
  }
}

/**
 * The left tree: machines > logins > CLIs from the sidebar slice. Machine and login expansion is the mesh's (sent with
 * cmd.sidebar.setExpanded, drawn from the slice); the selection follows the routed CLI and is this machine's own. "+ Add"
 * opens Open Project for this machine's login, or the remote Add (cmd.mesh.startOnPeer) for another machine's. Another
 * machine's CLI row opens that CLI as a tab here (cmd.mesh.openPeerTab) and routes to it. A chat row (this machine's chats
 * slice) routes to cli/{chatId}. A CLI row drags onto another login to move it, a login row within its machine to reorder,
 * and a tab from the strip drops on a login row.
 */
export function SidebarTree() {
  const slice = host.useHostState("sidebar");
  const agents = host.useHostState("agents");
  const chats = host.useHostState("chats");
  const setExpanded = host.useHostCall("cmd.sidebar.setExpanded");
  const openPeerTab = host.useHostCall("cmd.mesh.openPeerTab");
  const [localOpen, setLocalOpen] = useState<ReadonlySet<string>>(new Set());
  const route = useRoute();
  const runDrop = useRunDrop();

  const nodes = useMemo(() => sidebarNodes(slice, agents, chats), [slice, agents, chats]);
  const expandedKeys = useMemo(() => expandedKeysOf(slice, localOpen), [slice, localOpen]);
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
    for (const change of expansionChanges(slice, keys)) void setExpanded.call(change);
  };

  const openPeerChatRoute = (machine: SidebarMachine, cli: SidebarCli) => {
    const tabId = peerTabId(machine, cli);
    openPeerChat(tabId, { machine: machine.nodeId, chatId: peerCliParams(machine, cli).sessionId, title: cli.title });
    openRoute({ kind: "cli", tabId });
  };

  const openPeer = async (machine: SidebarMachine, cli: SidebarCli) => {
    if (await openPeerTab.call(peerCliParams(machine, cli))) openRoute({ kind: "cli", tabId: peerTabId(machine, cli) });
  };

  const onSelectionChange = (keys: ReadonlySet<string>) => {
    const [key] = keys;
    const row = key === undefined ? undefined : rowOfKey(nodes, key);
    if (row?.kind === "cli") {
      if (row.machine.isThis) openRoute({ kind: "cli", tabId: row.cli.tabId });
      // Another machine's chat opens through UiHost's peer-chat relay (M.ORCH-T4785), a terminal as a peer tab.
      else if (row.cli.kind === "chat") openPeerChatRoute(row.machine, row.cli);
      else void openPeer(row.machine, row.cli);
    }
    if (row?.kind === "chat") openRoute({ kind: "cli", tabId: row.chat.chatId });
    if (row?.kind === "add" && row.login.canAdd) {
      if (row.machine.isThis) openOpenProjectDialog(row.login.email);
      else openPeerAddDialog(row.machine, row.login);
    }
  };

  return (
    <TreeView
      className="orch-sidebar-tree"
      label="Machines, logins and CLIs"
      nodes={nodes}
      expandedKeys={expandedKeys}
      onExpandedChange={onExpandedChange}
      selectedKeys={selectedKeys}
      onSelectionChange={onSelectionChange}
      renderNode={renderRow}
      rowHeight={26}
      indent={14}
      emptyText={slice ? "No machines" : "Connecting to the backend..."}
      draggableNodes
      onNodesDrop={(drop) => {
        runDrop(treeDropPlan(nodes, drop));
      }}
    />
  );
}
