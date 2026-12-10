import { currentLocation, formatLocation, navigateTo, type NavigateOptions } from "@mindattic/electron-shell";
import { areaOf, parseRoute, routePath, type OrchestratorRoute } from "../../shared/deeplink";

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
  guard: "Memory guard",
  unattended: "Unattended",
  wall: "Team Wall",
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

/** The panels that open as a modal over the page that was shown. */
const modalPanels: ReadonlySet<string> = new Set<PanelName>([
  "inbox",
  "notifications",
  "plans",
  "users",
  "people",
  "orgs",
]);

/** The last location shown that isn't a modal panel's, and the last such one in the Code area: where closing one goes back to (M.ORCH-T4322). */
let behindModal: string | undefined;
let codeBehindModal: string | undefined;

function rememberBehindModal(): void {
  const location = currentLocation();
  const route = parseRoute(location.path);
  if (route?.kind === "panel" && modalPanels.has(route.name)) return;
  behindModal = formatLocation(location);
  if (!route || areaOf(route) === "code") codeBehindModal = behindModal;
}

rememberBehindModal();
// Node, where the unit tests load this module, has no window events.
if (typeof globalThis.addEventListener === "function") globalThis.addEventListener("hashchange", rememberBehindModal);

/** Closes a modal panel: back to the page it was opened over, or Home when the app started on the panel. */
export function closePanel(): void {
  const back = behindModal ?? "/";
  const code = codeBehindModal ?? "/";
  navigateTo(code, { replace: back !== code });
  // Opened over another area: the Code area, which stays as it was last shown, has left the panel before the other area comes back.
  if (back !== code)
    setTimeout(() => {
      navigateTo(back);
    }, 0);
}
