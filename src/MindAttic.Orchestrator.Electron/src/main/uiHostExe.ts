import { existsSync } from "node:fs";
import { dirname, join, resolve } from "node:path";

export const UIHOST_EXE_ENV = "MINDATTIC_UIHOST_EXE";
export const UIHOST_EXE_NAME = "MindAttic.Orchestrator.UiHost.exe";

export interface UiHostLocation {
  readonly env: NodeJS.ProcessEnv;
  /** The Electron exe (process.execPath); its folder is the installed app. */
  readonly execPath: string;
  /** Electron's app path: the package root when unpackaged. */
  readonly appPath: string;
  readonly resourcesPath: string;
  readonly isPackaged: boolean;
}

/**
 * Where UiHost may be, in order (M.ORCH-T3650): MINDATTIC_UIHOST_EXE alone when set; else the installed
 * `<app>/../UiHost`, the kit release's `resources/backend`, and unpackaged UiHost's bin for this configuration (Debug
 * under `mindattic-electron dev`, else Release) and then the other one.
 */
export function uiHostExeCandidates(location: UiHostLocation): string[] {
  const given = location.env[UIHOST_EXE_ENV];
  if (given) return [resolve(location.appPath, given)];
  const candidates = [
    join(dirname(location.execPath), "..", "UiHost", UIHOST_EXE_NAME),
    join(location.resourcesPath, "backend", UIHOST_EXE_NAME),
  ];
  if (!location.isPackaged) {
    const configurations = location.env.NODE_ENV === "development" ? ["Debug", "Release"] : ["Release", "Debug"];
    for (const configuration of configurations) {
      candidates.push(
        resolve(
          location.appPath,
          "..",
          "MindAttic.Orchestrator.UiHost",
          "bin",
          configuration,
          "net10.0-windows",
          UIHOST_EXE_NAME,
        ),
      );
    }
  }
  return candidates;
}

/** The first candidate that exists, or undefined when none does. */
export function findUiHostExe(
  location: UiHostLocation,
  exists: (path: string) => boolean = existsSync,
): string | undefined {
  return uiHostExeCandidates(location).find((candidate) => exists(candidate));
}
