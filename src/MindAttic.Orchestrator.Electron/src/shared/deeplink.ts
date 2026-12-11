/**
 * The Orchestrator's routes, one parser for the renderer's hash routes and Main's orchestrator:// deep links. The Code
 * area's login/{email}, cli/{tabId} and panel/{name} sit under code/ (M.ORCH-T3869); the Tickets area is tickets or
 * tickets/{id} and the Flow area flow. `orchestrator://code/cli/abc`, `#/code/cli/abc`, `/code/cli/abc` and
 * `code/cli/abc` are the same route, and so is a link from before the areas, `orchestrator://cli/abc`.
 */

export const DEEP_LINK_SCHEME = "orchestrator";

/** The setting that makes this app the OS handler for orchestrator:// links: set only while Electron is the default UI. */
export const DEFAULT_UI_ENV = "MINDATTIC_ORCHESTRATOR_ELECTRON_DEFAULT_UI";

/** Whether `value` (DEFAULT_UI_ENV's) turns OS registration on: 1, true, yes or on, any case; off when unset or else. */
export function isElectronDefaultUi(value: string | undefined): boolean {
  return ["1", "true", "yes", "on"].includes((value ?? "").trim().toLowerCase());
}

/** The top-level areas (the Code, Tickets and Flow tabs), each the first segment of its routes. */
export const areaIds = ["code", "tickets", "flow"] as const;

export type AreaId = (typeof areaIds)[number];

export type OrchestratorRoute =
  | { readonly kind: "login"; readonly email: string }
  | { readonly kind: "cli"; readonly tabId: string }
  | { readonly kind: "panel"; readonly name: string }
  | { readonly kind: "tickets"; readonly id?: string }
  | { readonly kind: "flow" }
  | { readonly kind: "variants" };

type CodeRoute = Extract<OrchestratorRoute, { kind: "login" | "cli" | "panel" }>;

export type RouteKind = OrchestratorRoute["kind"];

/** Each Code route's kit page pattern, under the Code area's path; its `:param` is the route's one value. */
export const routePatterns: Readonly<Record<CodeRoute["kind"], string>> = {
  login: "/login/:email",
  cli: "/cli/:tabId",
  panel: "/panel/:name",
};

/** The area a route opens. */
export function areaOf(route: OrchestratorRoute): AreaId {
  return route.kind === "tickets" || route.kind === "flow" ? route.kind : "code";
}

/** A ticket id as the tickets CLI files them (Core's TicketsDesktop.IsTicketId). */
const TICKET_ID = /^[A-Z][A-Z0-9]*(\.[A-Z0-9]+)*-T\d+$/i;

function isTicketId(id: string): boolean {
  return id.length <= 64 && TICKET_ID.test(id);
}

function decode(segment: string): string | undefined {
  try {
    return decodeURIComponent(segment);
  } catch {
    return undefined;
  }
}

/** The route `text` names, or undefined when it names none of them. */
export function parseRoute(text: string): OrchestratorRoute | undefined {
  let rest = text.trim();
  const scheme = `${DEEP_LINK_SCHEME}:`;
  if (rest.toLowerCase().startsWith(scheme)) rest = rest.slice(scheme.length);
  else if (rest.startsWith("#")) rest = rest.slice(1);
  rest = rest
    .replace(/[?#].*$/s, "")
    .replace(/^\/+/, "")
    .replace(/\/+$/, "");
  const segments = rest.split("/");
  const area = segments[0]?.toLowerCase();
  if (area === "flow") return segments.length === 1 ? { kind: "flow" } : undefined;
  if (area === "tickets") {
    if (segments.length === 1) return { kind: "tickets" };
    const id = segments.length === 2 ? decode(segments[1] ?? "") : undefined;
    return id && isTicketId(id) ? { kind: "tickets", id: id.toUpperCase() } : undefined;
  }
  if (area === "code") segments.shift();
  // The Code area's Variants page, as OrchestratorRoute.Variants parses it (M.ORCH-T4610).
  if (segments.length === 1 && segments[0] === "variants") return { kind: "variants" };
  if (segments.length !== 2) return undefined;
  const [kind = "", raw = ""] = segments;
  const value = decode(raw);
  if (!value) return undefined;
  switch (kind.toLowerCase()) {
    case "login":
      return { kind: "login", email: value };
    case "cli":
      return { kind: "cli", tabId: value };
    case "panel":
      return { kind: "panel", name: value };
    default:
      return undefined;
  }
}

function routeValue(route: CodeRoute): string {
  switch (route.kind) {
    case "login":
      return route.email;
    case "cli":
      return route.tabId;
    case "panel":
      return route.name;
  }
}

/** The route's path, e.g. "/code/cli/abc" or "/tickets/M.ORCH-T1"; parseRoute reads it back. */
export function routePath(route: OrchestratorRoute): string {
  switch (route.kind) {
    case "flow":
      return "/flow";
    case "variants":
      return "/code/variants";
    case "tickets":
      return route.id ? `/tickets/${encodeURIComponent(route.id)}` : "/tickets";
    default:
      return `/code/${route.kind}/${encodeURIComponent(routeValue(route))}`;
  }
}

/** The route as an orchestrator:// deep link, e.g. "orchestrator://code/cli/abc". */
export function deepLinkUrl(route: OrchestratorRoute): string {
  return `${DEEP_LINK_SCHEME}:/${routePath(route)}`;
}

/**
 * What an orchestrator:// link asks for (M.ORCH-T3750): a page (an area's route), a ticket in Tickets Desktop, one of
 * the app's commands, or a file to open.
 */
export type DeepLinkAction =
  | { readonly kind: "route"; readonly route: OrchestratorRoute }
  | { readonly kind: "ticket"; readonly id: string }
  | { readonly kind: "command"; readonly id: string }
  | { readonly kind: "openFile"; readonly path: string };

const COMMAND_ID = /^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$/;
/** A whole Windows path: a drive or a UNC share. */
const ABSOLUTE_PATH = /^(?:[A-Za-z]:[\\/]|\\\\[^\\/]+[\\/][^\\/]+)/;

/**
 * The action a link's path and query name, or undefined for any other form: a route (code/login/{email},
 * code/cli/{tabId}, code/panel/{name}, each also without code/, tickets, tickets/{id} and flow), ticket/{id},
 * command/{id}, and open-file/{absolute path} or open-file?path={absolute path}. `text` is
 * the link itself, a hash route or the path Main's deep-link router gives (its segments already decoded).
 */
export function parseDeepLink(text: string, query: Readonly<Record<string, string>> = {}): DeepLinkAction | undefined {
  let rest = text.trim();
  const scheme = `${DEEP_LINK_SCHEME}:`;
  if (rest.toLowerCase().startsWith(scheme)) {
    const url = safeUrl(rest);
    if (!url) return undefined;
    query = Object.fromEntries(url.searchParams);
    rest = rest.slice(scheme.length);
  }
  rest = rest
    .replace(/^#/, "")
    .replace(/[?#].*$/s, "")
    .replace(/^\/+/, "")
    .replace(/\/+$/, "");
  const slash = rest.indexOf("/");
  const kind = (slash < 0 ? rest : rest.slice(0, slash)).toLowerCase();
  const value = slash < 0 ? "" : rest.slice(slash + 1);
  switch (kind) {
    case "code":
    case "tickets":
    case "flow":
    case "login":
    case "cli":
    case "panel": {
      const route = parseRoute(`/${rest}`);
      return route ? { kind: "route", route } : undefined;
    }
    case "ticket": {
      const id = decode(value);
      return id && isTicketId(id) ? { kind: "ticket", id: id.toUpperCase() } : undefined;
    }
    case "command": {
      const id = decode(value);
      return id && COMMAND_ID.test(id) ? { kind: "command", id } : undefined;
    }
    case "open-file": {
      const path = value ? decode(value) : query.path;
      return path && isWholePath(path) ? { kind: "openFile", path } : undefined;
    }
    default:
      return undefined;
  }
}

/** Whether `path` is a whole drive or UNC path of at most 1024 characters with no control characters. */
export function isWholePath(path: string): boolean {
  return path.length <= 1024 && ABSOLUTE_PATH.test(path) && !hasControl(path);
}

function hasControl(text: string): boolean {
  for (let i = 0; i < text.length; i++) if (text.charCodeAt(i) < 32) return true;
  return false;
}

function safeUrl(text: string): URL | undefined {
  try {
    return new URL(text);
  } catch {
    return undefined;
  }
}
