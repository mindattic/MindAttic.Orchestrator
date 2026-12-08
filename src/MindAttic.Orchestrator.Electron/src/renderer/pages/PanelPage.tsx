import { EmptyState } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import type { ComponentType } from "react";
import { panelTitle, type PanelName } from "../app/routes";
import { PromptQueuePanel } from "../prompts/PromptQueuePanel";
import "../prompts/prompts.css";

/** Each built panel's component; a panel not here shows its title until its page lands. */
const panelComponents: Partial<Record<PanelName, ComponentType>> = {
  prompts: PromptQueuePanel,
};

/** panel/{name}: one of the dashboard's panels. */
export function PanelPage({ params }: PageProps) {
  const name = params.name ?? "";
  const title = panelTitle(name);
  const Panel = title ? panelComponents[name as PanelName] : undefined;
  if (Panel) return <Panel />;
  return title ? <EmptyState title={title} /> : <EmptyState title="No such panel" description={`No panel is named ${name}.`} />;
}
