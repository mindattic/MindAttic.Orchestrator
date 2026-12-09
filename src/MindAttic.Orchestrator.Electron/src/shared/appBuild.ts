/** This Electron app's own version and build for Dashboard > About (M.ORCH-T4566): Main answers it over this channel. */
export const APP_BUILD_CHANNEL = "orchestrator:app-build";

export interface AppBuild {
  /** "v1191": the packaged app's vN; undefined unpackaged, where app.getVersion() is package.json's 1.0.0. */
  readonly version?: string;
  /** A packaged app is the kit's release; an unpackaged one is a dev run. */
  readonly build: "Debug" | "Release";
}

/** `version` is app.getVersion() ("1191.0.0", version.ps1's vN as the kit's release writes it). */
export function appBuildOf(version: string, packaged: boolean): AppBuild {
  const major = Number.parseInt(version, 10);
  return packaged && major > 0 ? { version: `v${String(major)}`, build: "Release" } : { build: packaged ? "Release" : "Debug" };
}
