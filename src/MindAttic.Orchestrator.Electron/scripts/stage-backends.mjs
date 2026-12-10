// Stages UiHost and ChatHost for this machine's OS and CPU where the macOS and Linux packages pick them up (M.ORCH-T4755):
// artifacts/backends/<os>-<arch>/UiHost and .../ChatHost, which mindattic-electron.config.js's mac and linux extraResources copy
// into the bundle's resources as backend/ (where the kit's locateExe looks for UiHost) and ChatHost/ (where chatHostLaunches
// looks), so the app finds both inside itself. <os> and <arch> are electron-builder's ${os} and ${arch}: mac or linux, x64 or
// arm64. ChatHost's single executable is packaged only on its own OS and CPU, so each package is built on the machine it is for.
// Windows packages don't need this: the installer puts UiHost and ChatHost beside the app.
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const src = path.resolve(here, "..", "..");
const repo = path.resolve(src, "..");

if (process.platform !== "darwin" && process.platform !== "linux")
  throw new Error(
    "stage-backends is for the macOS and Linux packages; the Windows install puts UiHost and ChatHost beside the app.",
  );
if (process.arch !== "x64" && process.arch !== "arm64") throw new Error(`No package is built for ${process.arch}.`);

const os = process.platform === "darwin" ? "mac" : "linux";
const rid = `${process.platform === "darwin" ? "osx" : "linux"}-${process.arch}`;
const out = path.join(repo, "artifacts", "backends", `${os}-${process.arch}`);
const run = (file, args, cwd) => execFileSync(file, args, { cwd, stdio: "inherit" });

fs.rmSync(out, { recursive: true, force: true });

const uiHost = path.join(out, "UiHost");
run("dotnet", [
  "publish",
  path.join(src, "MindAttic.Orchestrator.UiHost", "MindAttic.Orchestrator.UiHost.csproj"),
  "--configuration",
  "Release",
  "--runtime",
  rid,
  "--self-contained",
  "--output",
  uiHost,
]);
if (!fs.existsSync(path.join(uiHost, "MindAttic.Orchestrator.UiHost")))
  throw new Error(`Publishing UiHost for ${rid} left no ${path.join(uiHost, "MindAttic.Orchestrator.UiHost")}.`);

const chatHostDir = path.join(src, "MindAttic.Orchestrator.ChatHost");
run("npm", ["run", `package:${rid}`], chatHostDir);
const chatHost = path.join(out, "ChatHost");
fs.mkdirSync(chatHost, { recursive: true });
fs.copyFileSync(
  path.join(chatHostDir, "dist", "MindAttic.Orchestrator.ChatHost"),
  path.join(chatHost, "MindAttic.Orchestrator.ChatHost"),
);
fs.chmodSync(path.join(chatHost, "MindAttic.Orchestrator.ChatHost"), 0o755);

console.log(`Staged UiHost and ChatHost for ${rid} in ${out}.`);
