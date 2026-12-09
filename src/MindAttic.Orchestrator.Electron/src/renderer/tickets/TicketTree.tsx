import { TreeView, type TreeNode } from "@mindattic/electron-react";
import { useMemo } from "react";
import { host } from "../host";
import { TicketRow } from "./TicketRow";
import { expandedKeysOf, expansionChanges, idOfKey, ticketNodes, type TicketFilter, type TicketRowData, type TicketTreeSlice } from "./ticketNodes";

function renderRow(node: TreeNode<TicketRowData>) {
  return node.data ? <TicketRow data={node.data} /> : node.label;
}

/**
 * The nested tree (M.ORCH-T3903): repos > epics > features > stories > tasks from the ticketTree slice. Expansion is the
 * global login's in Core (cmd.tickets.expand and cmd.tickets.collapse, drawn from the slice), so a ticket's children load
 * when its chevron opens; arrows move, Enter or a click on a ticket opens it.
 */
export function TicketTree({
  slice,
  filter,
  selectedKey,
  onOpen,
}: {
  readonly slice: TicketTreeSlice | undefined;
  readonly filter: TicketFilter;
  readonly selectedKey: string | undefined;
  readonly onOpen: (id: string) => void;
}) {
  const expand = host.useHostCall("cmd.tickets.expand");
  const collapse = host.useHostCall("cmd.tickets.collapse");
  const nodes = useMemo(() => ticketNodes(slice, filter), [slice, filter]);
  const expandedKeys = useMemo(() => expandedKeysOf(slice), [slice]);
  const selectedKeys = useMemo(() => new Set(selectedKey ? [selectedKey] : []), [selectedKey]);

  const onExpandedChange = (keys: ReadonlySet<string>) => {
    const changes = expansionChanges(slice, keys);
    for (const id of changes.expand) void expand.call({ id });
    for (const id of changes.collapse) void collapse.call({ id });
  };

  const open = (key: string | undefined) => {
    if (key?.startsWith("t|")) onOpen(idOfKey(key));
  };

  return (
    <TreeView
      className="orch-ticket-tree"
      label="Ticket hierarchy"
      nodes={nodes}
      leavesOnly={false}
      expandedKeys={expandedKeys}
      onExpandedChange={onExpandedChange}
      selectedKeys={selectedKeys}
      revealKey={selectedKey}
      onSelectionChange={(keys) => { open([...keys][0]); }}
      onActivate={(node) => { open(node.key); }}
      renderNode={renderRow}
      rowHeight={28}
      indent={16}
      emptyText={slice ? "No tickets" : "Connecting to the backend..."}
    />
  );
}
