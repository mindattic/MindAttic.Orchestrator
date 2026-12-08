import { navigateTo, type NavigateOptions } from "@mindattic/electron-shell";
import { routePath, type OrchestratorRoute } from "../../shared/deeplink";

/** The dashboard's panels by route name (panel/{name}), as WPF's side panels and Dashboard menu name them. */
export const panels = {
  inbox: "Inbox",
  notifications: "Notifications",
  plans: "Plans",
  phases: "Phases",
  prompts: "Prompt queue",
  assigned: "Assigned work",
  agents: "Agents",
  repos: "Repos",
  activity: "Live activity",
  hostStats: "Host stats",
  users: "User Management",
  people: "Users",
  orgs: "Organizations and billing",
  dashboard: "Dashboard",
  pacing: "Pacing and allocation",
} as const satisfies Readonly<Record<string, string>>;

export type PanelName = keyof typeof panels;

/** The panel's title, or undefined for a name no panel has. */
export function panelTitle(name: string): string | undefined {
  return Object.hasOwn(panels, name) ? panels[name as PanelName] : undefined;
}

/** Shows the route's page. */
export function openRoute(route: OrchestratorRoute, options?: NavigateOptions): void {
  navigateTo(routePath(route), options);
}
