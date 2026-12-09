import type { DeepLink } from "@mindattic/electron-bridge";
import type { ShellApi } from "@mindattic/electron-react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";

// orchestrator:// links in the Tauri app (M.ORCH-T4171), as Electron Main hands them to the page: the link this start
// was given (the launch_link command, once) and each a later start hands over through the Tauri kit's single instance,
// which shows the window and emits mindattic:second-instance with that start's command line.

const SCHEME = "orchestrator:";
const SECOND_INSTANCE_EVENT = "mindattic:second-instance";
const MAX_LINK_LENGTH = 2048;

/** Parses `raw` as an orchestrator:// link, normalised as Electron Main's parseDeepLink does; anything else is undefined. */
export function parseOrchestratorLink(raw: unknown): DeepLink | undefined {
  if (typeof raw !== "string" || raw.length > MAX_LINK_LENGTH) return undefined;
  let url: URL;
  try {
    url = new URL(raw);
  } catch {
    return undefined;
  }
  if (url.protocol !== SCHEME) return undefined;
  const segments: string[] = [];
  for (const part of `${url.host}/${url.pathname}`.split("/")) {
    let segment: string;
    try {
      segment = decodeURIComponent(part);
    } catch {
      return undefined;
    }
    // eslint-disable-next-line no-control-regex
    if (/[\u0000-\u001f\u007f/\\]/.test(segment)) return undefined;
    if (segment === "" || segment === ".") continue;
    if (segment === "..") segments.pop();
    else segments.push(segment);
  }
  const query: Record<string, string> = {};
  for (const [key, value] of url.searchParams) if (!(key in query)) query[key] = value;
  return { url: raw, path: `/${segments.join("/")}`, query };
}

/** The first orchestrator:// link on a command line. */
function findLink(argv: readonly unknown[]): DeepLink | undefined {
  for (const arg of argv) {
    const link = parseOrchestratorLink(arg);
    if (link) return link;
  }
  return undefined;
}

/** `shell` with deep links on: the renderer's routeDeepLinks then routes them as it does in Electron. */
export function withDeepLinks(shell: ShellApi): ShellApi {
  const deepLinks = {
    takeDeepLink: async (): Promise<DeepLink | null> => {
      try {
        return parseOrchestratorLink(await invoke<string | null>("launch_link")) ?? null;
      } catch {
        return null;
      }
    },
    onDeepLink: (listener: (link: DeepLink) => void): (() => void) => {
      let live = true;
      let off: (() => void) | undefined;
      void listen<{ argv?: unknown[] }>(SECOND_INSTANCE_EVENT, (event) => {
        const link = findLink(event.payload?.argv ?? []);
        if (link) listener(link);
      }).then(
        (unlisten) => {
          if (live) off = unlisten;
          else unlisten();
        },
        (error: unknown) => console.warn(error),
      );
      return () => {
        live = false;
        off?.();
      };
    },
  };
  return { ...shell, capabilities: { ...shell.capabilities, deepLinks: true }, deepLinks } as ShellApi;
}
