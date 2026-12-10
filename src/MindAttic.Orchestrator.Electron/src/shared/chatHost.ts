/**
 * Where Main finds ChatHost (M.ORCH-T4680): its listenNodeHost writes chathost.json and chathost.token in the same
 * discovery folder as uihost.json, and the kit's supervised backends read only uihost.json, so Main reaches ChatHost as
 * a `backends.chat` endpoint that reads these two files per connect and starts ChatHost when none is live.
 */
export const CHATHOST_EXE_ENV = "MINDATTIC_CHATHOST_EXE";
export const CHATHOST_DISCOVERY_FILE = "chathost.json";
export const CHATHOST_TOKEN_FILE = "chathost.token";
export const CHATHOST_EXE = "MindAttic.Orchestrator.ChatHost.exe";

/** ChatHost's single executable on `platform`: no `.exe` off Windows (M.ORCH-T4001). */
export const chatHostExe = (platform = "win32"): string =>
  platform === "win32" ? CHATHOST_EXE : "MindAttic.Orchestrator.ChatHost";

/** One way to start ChatHost: `file` must exist; `command` is run with `args`. */
export interface ChatHostLaunch {
  readonly file: string;
  readonly command: string;
  readonly args: readonly string[];
}

export interface ChatHostPlaces {
  /** MINDATTIC_CHATHOST_EXE, used alone when set. */
  readonly exeEnv: string | undefined;
  /** The folder holding Electron's own exe. */
  readonly appFolder: string;
  /** Electron's app path, where the dev paths start. */
  readonly appPath: string;
  readonly isPackaged: boolean;
  readonly resolve: (...parts: string[]) => string;
  /** process.platform; Windows when left out. */
  readonly platform?: string;
  /** process.resourcesPath, the app bundle's resources (Contents/Resources on macOS), searched first off Windows. */
  readonly resourcesPath?: string;
}

/**
 * The ways to start ChatHost, in order: MINDATTIC_CHATHOST_EXE alone when set; else, off Windows, the app bundle's
 * `<resources>/ChatHost/MindAttic.Orchestrator.ChatHost` (M.ORCH-T4001); the installed
 * `<app>/../ChatHost/MindAttic.Orchestrator.ChatHost[.exe]`; then (unpackaged only) the ChatHost project's built exe and
 * its `node dist/chathost.cjs`.
 */
export function chatHostLaunches(places: ChatHostPlaces): ChatHostLaunch[] {
  const exe = (file: string): ChatHostLaunch => ({ file, command: file, args: [] });
  if (places.exeEnv) return [exe(places.resolve(places.appPath, places.exeEnv))];
  const exeName = chatHostExe(places.platform);
  const launches: ChatHostLaunch[] = [];
  if (places.platform !== undefined && places.platform !== "win32" && places.resourcesPath)
    launches.push(exe(places.resolve(places.resourcesPath, "ChatHost", exeName)));
  launches.push(exe(places.resolve(places.appFolder, "..", "ChatHost", exeName)));
  if (!places.isPackaged) {
    const dist = places.resolve(places.appPath, "..", "MindAttic.Orchestrator.ChatHost", "dist");
    launches.push(exe(places.resolve(dist, exeName)));
    const script = places.resolve(dist, "chathost.cjs");
    launches.push({ file: script, command: "node", args: [script] });
  }
  return launches;
}

/** The first launch whose file exists. */
export function pickChatHostLaunch(
  launches: readonly ChatHostLaunch[],
  exists: (file: string) => boolean,
): ChatHostLaunch | undefined {
  return launches.find((launch) => exists(launch.file));
}

/** The kit's discovery checks, passed in so this stays free of Electron. */
export interface DiscoveryChecks {
  readonly isDiscoveryFile: (value: unknown) => boolean;
  readonly isProcessAlive: (pid: number) => boolean;
  readonly isProtocolInRange: (minProtocolVersion: number, protocolVersion: number) => boolean;
  readonly tokenHash: (token: string) => string;
  readonly hashesEqual: (a: string, b: string) => boolean;
}

/** A live ChatHost's socket and its token; the token stays in Main. */
export interface ChatHostTarget {
  readonly port: number;
  readonly path: string;
  readonly token: string;
}

interface ChatHostDiscovery {
  readonly minProtocolVersion: number;
  readonly protocolVersion: number;
  readonly pid: number;
  readonly port: number;
  readonly path?: string;
  readonly tokenHash: string;
}

/**
 * The ChatHost chathost.json and chathost.token describe, or undefined when it is stale: either file missing or
 * unparsable, its protocol range excluding this client's, its pid not running, or the token not hashing to its tokenHash.
 */
export function liveChatHost(
  discoveryText: string | undefined,
  token: string | undefined,
  checks: DiscoveryChecks,
): ChatHostTarget | undefined {
  if (discoveryText === undefined || token === undefined) return undefined;
  let parsed: unknown;
  try {
    parsed = JSON.parse(discoveryText);
  } catch {
    return undefined;
  }
  if (!checks.isDiscoveryFile(parsed)) return undefined;
  const file = parsed as ChatHostDiscovery;
  if (!checks.isProtocolInRange(file.minProtocolVersion, file.protocolVersion)) return undefined;
  if (!checks.isProcessAlive(file.pid)) return undefined;
  if (!checks.hashesEqual(checks.tokenHash(token), file.tokenHash)) return undefined;
  return { port: file.port, path: file.path ?? "/bridge", token };
}
