import { DataGrid, type DataGridColumn } from "@mindattic/electron-react/rich";
import { useMemo } from "react";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { cliRowRoute, cliRows, formatRate, type CliRow } from "./cliRows";
import type { FlowMetricsSlice, FlowTopologySlice } from "./flowLayout";

const NONE = "—";

const text = (value: unknown): string => (typeof value === "string" && value.length > 0 ? value : NONE);

const open = (row: CliRow) => {
  openRoute(cliRowRoute(row));
};

const columns: readonly DataGridColumn<CliRow>[] = [
  {
    key: "tab",
    header: "Tab",
    width: 180,
    format: text,
    render: (row) => (
      <button type="button" className="orch-flow__cli-link" title="Open it in the Code tab" onClick={() => { open(row); }}>
        {row.tab}
      </button>
    ),
  },
  { key: "login", header: "Login", width: 200, format: text },
  { key: "node", header: "Node", width: 120, format: text },
  { key: "state", header: "Agent state", width: 100, format: text },
  {
    key: "contextPercent",
    header: "Context",
    type: "number",
    width: 80,
    format: (value) => (typeof value === "number" ? `${String(Math.round(value))}%` : NONE),
  },
  { key: "ticket", header: "Ticket", width: 130, format: text },
  { key: "pipe", header: "TermHost pipe", width: 220, format: text },
  { key: "viewers", header: "Viewers", type: "number", width: 80, format: (value) => (typeof value === "number" ? String(value) : NONE) },
  {
    key: "bytesPerSecond",
    header: "Rate",
    type: "number",
    width: 100,
    format: (value) => (typeof value === "number" ? formatRate(value) : NONE),
  },
  {
    key: "lastOutput",
    header: "Last output",
    type: "date",
    width: 110,
    value: (row) => (row.lastOutput ? new Date(row.lastOutput) : null),
    format: (value) => (value instanceof Date && !Number.isNaN(value.getTime()) ? value.toLocaleTimeString() : NONE),
  },
];

/**
 * The Flow tab's open CLIs and their pipes (M.ORCH-T3981): every open CLI on every node, sortable and filterable. A click
 * on a tab's name (or Enter, or a double click on its row) opens it in the Code tab.
 */
export function CliTable({ topology, metrics }: { readonly topology: FlowTopologySlice | undefined; readonly metrics: FlowMetricsSlice | undefined }) {
  const tabs = host.useHostState("tabs");
  const assigned = host.useHostState("assigned");
  const rows = useMemo(() => cliRows(tabs, topology, metrics, assigned), [tabs, topology, metrics, assigned]);

  return (
    <DataGrid
      className="orch-flow__clis"
      data-testid="flow-clis"
      label="Open CLIs"
      rows={rows}
      columns={columns}
      rowKey={(row) => row.tabId}
      selectionMode="single"
      onActivate={open}
      persistKey="flow.clis"
      emptyText="No CLI is open."
    />
  );
}
