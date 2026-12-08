import { TreeView, type TreeNode, type TreeRowState } from "@mindattic/electron-react";
import { useRoute } from "@mindattic/electron-shell";
import { useMemo, useState } from "react";
import { openRoute } from "../app/routes";
import { openOpenProjectDialog } from "../dialogs/OpenProjectDialog";
import { host } from "../host";
import { LoginCard } from "./LoginCard";
import { openPeerAddDialog } from "./PeerAddDialog";
import { LeafRow } from "./rows/LeafRow";
import { MachineRow } from "./rows/MachineRow";
import {
  expandedKeysOf,
  expansionChanges,
  localExpandedKeys,
  rowOfKey,
  sidebarKeys,
  sidebarNodes,
  type SidebarRow,
} from "./sidebarNodes";

function renderRow(node: TreeNode<SidebarRow>, _state: TreeRowState) {
  const row = node.data;
  if (!row) return node.label;
  switch (row.kind) {
    case "machine":
      return <MachineRow machine={row.machine} />;
    case "login":
      return <LoginCard login={row.login} />;
    default:
      return <LeafRow row={row} />;
  }
}

/**
 * The left tree: machines > logins > CLIs from the sidebar slice. Machine and login expansion is the mesh's (sent with
 * cmd.sidebar.setExpanded, drawn from the slice); the selection follows the routed CLI and is this machine's own. "+ Add"
 * opens Open Project for this machine's login, or the remote Add (cmd.mesh.startOnPeer) for another machine's.
 */
export function SidebarTree() {
  const slice = host.useHostState("sidebar");
  const agents = host.useHostState("agents");
  const setExpanded = host.useHostCall("cmd.sidebar.setExpanded");
  const [localOpen, setLocalOpen] = useState<ReadonlySet<string>>(new Set());
  const route = useRoute();

  const nodes = useMemo(() => sidebarNodes(slice, agents), [slice, agents]);
  const expandedKeys = useMemo(() => expandedKeysOf(slice, localOpen), [slice, localOpen]);
  const selectedKeys = useMemo(() => {
    const tabId = route.params.tabId;
    if (!tabId || !slice) return new Set<string>();
    const keys = slice.machines.flatMap((machine) =>
      machine.logins.flatMap((login) =>
        login.clis.filter((cli) => cli.tabId === tabId).map((cli) => sidebarKeys.cli(machine, cli)),
      ),
    );
    return new Set(keys.slice(0, 1));
  }, [route.params.tabId, slice]);

  const onExpandedChange = (keys: ReadonlySet<string>) => {
    setLocalOpen(localExpandedKeys(keys));
    for (const change of expansionChanges(slice, keys)) void setExpanded.call(change);
  };

  const onSelectionChange = (keys: ReadonlySet<string>) => {
    const [key] = keys;
    const row = key === undefined ? undefined : rowOfKey(nodes, key);
    if (row?.kind === "cli" && row.machine.isThis) openRoute({ kind: "cli", tabId: row.cli.tabId });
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
    />
  );
}
