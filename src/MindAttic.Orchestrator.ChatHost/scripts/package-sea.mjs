// Packages dist/chathost.cjs (the esbuild bundle) into dist/MindAttic.Orchestrator.ChatHost.exe as a Node
// single-executable application: a SEA blob injected into a copy of this machine's node.exe.
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { inject } from "postject";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const dist = path.join(root, "dist");
const blob = path.join(dist, "chathost.blob");
const exe = path.join(dist, "MindAttic.Orchestrator.ChatHost.exe");

if (!fs.existsSync(path.join(dist, "chathost.cjs"))) throw new Error("dist/chathost.cjs is missing: run npm run build first.");

execFileSync(process.execPath, ["--experimental-sea-config", "sea-config.json"], { cwd: root, stdio: "inherit" });
fs.copyFileSync(process.execPath, exe);

const sentinel = "NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2";
await inject(exe, "NODE_SEA_BLOB", fs.readFileSync(blob), { sentinelFuse: sentinel });
fs.rmSync(blob, { force: true });
console.log(`Packaged ${path.relative(root, exe)}`);
