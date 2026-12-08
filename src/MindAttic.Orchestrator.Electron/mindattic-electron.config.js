import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { parseWholeVersion } from "@mindattic/electron-build/builder";

/**
 * M.ORCH-T1888: the Orchestrator's vN, N = 1 + the commits since OrchestratorVersionBase that touch src\, as the UiHost
 * csproj and version.ps1 count it. OrchestratorVersion in the environment (release.ps1, building from a git archive) wins.
 */
function orchestratorVersion() {
  const given = process.env.OrchestratorVersion;
  if (given) return parseWholeVersion(given, "OrchestratorVersion");
  const csproj = new URL("../MindAttic.Orchestrator.UiHost/MindAttic.Orchestrator.UiHost.csproj", import.meta.url);
  const base = /<OrchestratorVersionBase>([^<]+)<\/OrchestratorVersionBase>/.exec(readFileSync(csproj, "utf8"))?.[1];
  if (!base) throw new Error(`${csproj.pathname} has no OrchestratorVersionBase.`);
  const count = execFileSync("git", ["rev-list", "--count", `${base}..HEAD`, "--", "."], {
    cwd: new URL("..", import.meta.url),
    encoding: "utf8",
  });
  return parseWholeVersion(String(Number(count.trim()) + 1), `git rev-list --count ${base}..HEAD -- src`);
}

/** Options for `mindattic-electron` (build, dev, release); everything left out is the kit's default. */
export default {
  appName: "MindAttic.Orchestrator",
  main: { bundle: [/^@mindattic\//] },
  builder: {
    appId: "com.mindattic.orchestrator.electron",
    version: orchestratorVersion(),
    config: { productName: "MindAttic Orchestrator", executableName: "MindAttic.Orchestrator.Electron" },
  },
};
