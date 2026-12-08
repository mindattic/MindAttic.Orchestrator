import { Tabs } from "@mindattic/electron-react";
import { AgentsPanel } from "../work/AgentsPanel";
import { AssignedPanel } from "../work/AssignedPanel";
import { RepoTiles } from "../work/RepoTiles";
import { host } from "../host";
import { AuditPanel } from "./AuditPanel";
import { dashboardHeadline, dashboardTabs } from "./dashboardTabs";
import "./dashboard.css";

const contents = {
  repos: <RepoTiles />,
  assigned: <AssignedPanel />,
  agents: <AgentsPanel />,
  audit: <AuditPanel />,
};

/**
 * The Dashboard window (WPF's separate Dashboard window, M.ORCH-T3749): the repo tiles with the queue, assigned work and
 * agents from their slices as tabs, and the Audit tab over the audit slice (M.ORCH-T4118). Shown at
 * code/panel/dashboard, which the Dashboard window command opens in a window of its own (one: opening it again focuses it).
 */
export function DashboardWindow() {
  const repos = host.useHostState("repos");
  const assigned = host.useHostState("assigned");
  const audit = host.useHostState("audit");
  return (
    <div className="orch-dashboard-window" data-testid="dashboard-window">
      <header className="orch-dashboard-window__head">
        <h2 className="orch-dashboard-window__title">Dashboard</h2>
        <span className="orch-dashboard-window__note">{dashboardHeadline(repos)}</span>
      </header>
      <Tabs
        className="orch-dashboard-window__tabs"
        label="Dashboard"
        items={dashboardTabs(repos, assigned, audit).map((tab) => ({
          key: tab.key,
          label: tab.label,
          content: contents[tab.key],
        }))}
      />
    </div>
  );
}
