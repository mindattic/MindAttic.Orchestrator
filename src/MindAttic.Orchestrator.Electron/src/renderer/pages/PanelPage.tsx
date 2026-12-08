import { EmptyState } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import { panelTitle } from "../app/routes";

/** panel/{name}: one of the dashboard's panels. */
export function PanelPage({ params }: PageProps) {
  const name = params.name ?? "";
  const title = panelTitle(name);
  return title ? <EmptyState title={title} /> : <EmptyState title="No such panel" description={`No panel is named ${name}.`} />;
}
