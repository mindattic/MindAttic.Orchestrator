import { EmptyState } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import type { ComponentType } from "react";
import { panelTitle, type PanelName } from "../app/routes";
import { PhasesView } from "../plans/PhasesView";
import { PlansModal } from "../plans/PlansModal";
import { PromptQueuePanel } from "../prompts/PromptQueuePanel";
import "../plans/plans.css";
import "../prompts/prompts.css";

/** Each built panel's component; a panel not here shows its title until its page lands. */
const panelComponents: Partial<Record<PanelName, ComponentType>> = {
  prompts: PromptQueuePanel,
  plans: PlansModal,
  phases: PhasesView,
};

/** panel/{name}: one of the dashboard's panels. */
export function PanelPage({ params }: PageProps) {
  const name = params.name ?? "";
  const title = panelTitle(name);
  const Panel = title ? panelComponents[name as PanelName] : undefined;
  if (Panel) return <Panel />;
  return title ? <EmptyState title={title} /> : <EmptyState title="No such panel" description={`No panel is named ${name}.`} />;
}
