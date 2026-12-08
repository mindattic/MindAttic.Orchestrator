// The Orchestrator's vN for the Tauri build (M.ORCH-T1888, M.ORCH-T4166): version.ps1 in the repo root counts it, as
// mindattic-electron.config.js has it counted for Electron.
//   node scripts/version.mjs                    prints vN
//   node scripts/version.mjs build [tauri args] runs `tauri build --no-bundle` with vN as the exe's version and in the
//                                               window title, then copies the exe to src-tauri/target/flat
import { execFileSync, spawnSync } from "node:child_process";
import { copyFileSync, mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const project = join(dirname(fileURLToPath(import.meta.url)), "..");
const tauriDir = join(project, "src-tauri");
const targetDir = join(tauriDir, "target");

function version() {
  const shell = process.platform === "win32" ? "powershell" : "pwsh";
  const script = join(project, "..", "..", "version.ps1");
  const out = execFileSync(shell, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script], { encoding: "utf8" }).trim();
  if (!/^v\d+$/.test(out)) throw new Error(`version.ps1 answered "${out}", not vN.`);
  return out;
}

function build(vN, args) {
  const conf = JSON.parse(readFileSync(join(tauriDir, "tauri.conf.json"), "utf8"));
  // A merge replaces an array whole, so every window is passed with its title changed.
  const override = {
    version: `${vN.slice(1)}.0.0`,
    app: { windows: conf.app.windows.map((window) => ({ ...window, title: `${window.title} ${vN} (Tauri)` })) },
  };
  mkdirSync(targetDir, { recursive: true });
  const overridePath = join(targetDir, "tauri.version.conf.json");
  writeFileSync(overridePath, JSON.stringify(override));

  const cli = join(project, "node_modules", "@tauri-apps", "cli", "tauri.js");
  const run = spawnSync(process.execPath, [cli, "build", "--no-bundle", "--config", overridePath, ...args], { cwd: project, stdio: "inherit" });
  if (run.status !== 0) process.exit(run.status ?? 1);

  const exe = conf.mainBinaryName + (process.platform === "win32" ? ".exe" : "");
  const flat = join(targetDir, "flat");
  rmSync(flat, { recursive: true, force: true });
  mkdirSync(flat, { recursive: true });
  copyFileSync(join(targetDir, args.includes("--debug") ? "debug" : "release", exe), join(flat, exe));
  console.log(`${vN}: ${join(flat, exe)} (${statSync(join(flat, exe)).size} bytes)`);
}

const [mode, ...args] = process.argv.slice(2);
const vN = version();
if (mode === "build") build(vN, args);
else console.log(vN);
