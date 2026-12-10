// M.ORCH-T3959: electron-builder's afterSign hook. With MINDATTIC_MAC_SIGN=1 it runs tools/mac-sign.ps1 on the built .app
// (sign inside-out, notarise, staple) before electron-builder packs the dmg and zip; without it the build stays unsigned.
const { spawnSync } = require("node:child_process");
const path = require("node:path");

exports.default = async function afterSign(context) {
  if (context.electronPlatformName !== "darwin" || process.env.MINDATTIC_MAC_SIGN !== "1") return;
  const app = path.join(context.appOutDir, `${context.packager.appInfo.productFilename}.app`);
  const script = path.resolve(__dirname, "../../tools/mac-sign.ps1");
  const run = spawnSync("pwsh", ["-NoProfile", "-File", script, "-App", app], { stdio: "inherit" });
  if (run.status !== 0) throw new Error(`mac-sign.ps1 failed (exit ${run.status ?? run.error?.message}).`);
};
