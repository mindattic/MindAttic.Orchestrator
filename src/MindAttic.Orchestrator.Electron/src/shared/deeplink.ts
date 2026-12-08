/**
 * The Orchestrator's routes, one parser for the renderer's hash routes and Main's orchestrator:// deep links:
 * login/{email}, cli/{tabId} and panel/{name}. `orchestrator://cli/abc`, `#/cli/abc`, `/cli/abc` and `cli/abc` are the
 * same route.
 */

export const DEEP_LINK_SCHEME = "orchestrator";

export type OrchestratorRoute =
  | { readonly kind: "login"; readonly email: string }
  | { readonly kind: "cli"; readonly tabId: string }
  | { readonly kind: "panel"; readonly name: string };

export type RouteKind = OrchestratorRoute["kind"];

/** Each route's kit page pattern; its `:param` is the route's one value. */
export const routePatterns: Readonly<Record<RouteKind, string>> = {
  login: "/login/:email",
  cli: "/cli/:tabId",
  panel: "/panel/:name",
};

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
  rest = rest.replace(/[?#].*$/s, "").replace(/^\/+/, "").replace(/\/+$/, "");
  const segments = rest.split("/");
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

function routeValue(route: OrchestratorRoute): string {
  switch (route.kind) {
    case "login":
      return route.email;
    case "cli":
      return route.tabId;
    case "panel":
      return route.name;
  }
}

/** The route's path, e.g. "/cli/abc"; parseRoute reads it back. */
export function routePath(route: OrchestratorRoute): string {
  return `/${route.kind}/${encodeURIComponent(routeValue(route))}`;
}

/** The route as an orchestrator:// deep link, e.g. "orchestrator://cli/abc". */
export function deepLinkUrl(route: OrchestratorRoute): string {
  return `${DEEP_LINK_SCHEME}:/${routePath(route)}`;
}
