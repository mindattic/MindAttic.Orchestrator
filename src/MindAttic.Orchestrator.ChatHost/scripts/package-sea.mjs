// Packages dist/chathost.cjs (the esbuild bundle) into a Node single-executable application for one target: a SEA blob
// injected into a copy of this machine's node binary, so a target is packaged on its own OS and CPU.
// node scripts/package-sea.mjs [win-x64|osx-arm64|osx-x64|linux-x64]; with no target, this machine's.
// Output: dist/MindAttic.Orchestrator.ChatHost, with .exe on Windows, where run.ps1, release.ps1 and the hosts look.
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { inject } from "postject";

const targets = {
  "win-x64": { platform: "win32", arch: "x64" },
  "osx-arm64": { platform: "darwin", arch: "arm64" },
  "osx-x64": { platform: "darwin", arch: "x64" },
  "linux-x64": { platform: "linux", arch: "x64" },
};

const here = Object.keys(targets).find((t) => targets[t].platform === process.platform && targets[t].arch === process.arch);
const target = process.argv[2] ?? here;
if (!target || !(target in targets)) throw new Error(`Unknown target ${target ?? `for ${process.platform}-${process.arch}`}; one of ${Object.keys(targets).join(", ")}.`);
if (target !== here) throw new Error(`${target} is packaged on its own OS and CPU; this machine is ${process.platform}-${process.arch}.`);
// The executable is this node binary, and the log sink needs node:sqlite (Node 22.5 or newer, M.ORCH-T4380).
const [major, minor] = process.versions.node.split(".").map(Number);
if (major < 22 || (major === 22 && minor < 5)) throw new Error(`ChatHost needs Node 22.5 or newer for node:sqlite; this is ${process.version}.`);

const { platform } = targets[target];
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const dist = path.join(root, "dist");
const blob = path.join(dist, "chathost.blob");
const exe = path.join(dist, `MindAttic.Orchestrator.ChatHost${platform === "win32" ? ".exe" : ""}`);

if (!fs.existsSync(path.join(dist, "chathost.cjs"))) throw new Error("dist/chathost.cjs is missing: run npm run build first.");

execFileSync(process.execPath, ["--experimental-sea-config", "sea-config.json"], { cwd: root, stdio: "inherit" });
fs.copyFileSync(process.execPath, exe);
if (platform !== "win32") fs.chmodSync(exe, 0o755);
// macOS refuses a binary whose signature no longer matches it: drop node's before injecting, sign ad hoc after.
if (platform === "darwin") execFileSync("codesign", ["--remove-signature", exe], { stdio: "inherit" });

const sentinel = "NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2";
await inject(exe, "NODE_SEA_BLOB", fs.readFileSync(blob), {
  sentinelFuse: sentinel,
  ...(platform === "darwin" ? { machoSegmentName: "NODE_SEA" } : {}),
});
fs.rmSync(blob, { force: true });
if (platform === "darwin") execFileSync("codesign", ["--sign", "-", exe], { stdio: "inherit" });
console.log(`Packaged ${path.relative(root, exe)}`);
