import { EmptyState } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import type { ComponentType } from "react";
import { panelTitle, type PanelName } from "../app/routes";
import { DashboardWindow } from "../dashboard/DashboardWindow";
import { HostStats } from "../live/HostStats";
import { LiveActivity } from "../live/LiveActivity";
import { OrganizationsDialog } from "../people/OrganizationsDialog";
import { UserManagementModal } from "../people/UserManagementModal";
import { UsersWindow } from "../people/UsersWindow";
import { InboxModal } from "../notices/InboxModal";
import { NotificationsModal } from "../notices/NotificationsModal";
import { PacingPanel } from "../pacing/PacingPanel";
import { PhasesView } from "../plans/PhasesView";
import { PlansModal } from "../plans/PlansModal";
import { PromptQueuePanel } from "../prompts/PromptQueuePanel";
import { GuardPanel } from "../selfmanage/GuardPanel";
import { UnattendedPage } from "../selfmanage/UnattendedPage";
import { AgentsPanel } from "../work/AgentsPanel";
import { AssignedPanel } from "../work/AssignedPanel";
import { RepoTiles } from "../work/RepoTiles";
import { TeamWall } from "../wall/TeamWall";
import "../live/live.css";
import "../plans/plans.css";
import "../prompts/prompts.css";

/** Each built panel's component; a panel not here shows its title until its page lands. */
const panelComponents: Partial<Record<PanelName, ComponentType>> = {
  inbox: InboxModal,
  notifications: NotificationsModal,
  prompts: PromptQueuePanel,
  plans: PlansModal,
  phases: PhasesView,
  activity: LiveActivity,
  assigned: AssignedPanel,
  agents: AgentsPanel,
  repos: RepoTiles,
  hostStats: HostStats,
  users: UserManagementModal,
  people: UsersWindow,
  orgs: OrganizationsDialog,
  dashboard: DashboardWindow,
  pacing: PacingPanel,
  guard: GuardPanel,
  unattended: UnattendedPage,
  wall: TeamWall,
};

/** panel/{name}: one of the dashboard's panels. */
export function PanelPage({ params }: PageProps) {
  const name = params.name ?? "";
  const title = panelTitle(name);
  const Panel = title ? panelComponents[name as PanelName] : undefined;
  if (Panel) return <Panel />;
  return title ? (
    <EmptyState title={title} />
  ) : (
    <EmptyState title="No such panel" description={`No panel is named ${name}.`} />
  );
}
