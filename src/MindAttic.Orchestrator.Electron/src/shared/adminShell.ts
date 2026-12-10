import { isWholePath } from "./deeplink";

/** Shells > Command Prompt (Admin) and PowerShell (Admin): the renderer asks Main over this channel, as WPF's OpenAdminShell. */
export const ADMIN_SHELL_CHANNEL = "orchestrator:admin-shell";

/** The shells Main starts elevated; it starts nothing else. */
export const ADMIN_SHELLS = ["cmd.exe", "powershell.exe"] as const;

export type AdminShell = (typeof ADMIN_SHELLS)[number];

const psQuote = (text: string) => `'${text.replace(/'/g, "''")}'`;

/**
 * The PowerShell command that starts `exe` elevated in `root`: an elevated start ignores its working directory and lands in
 * System32, so the shell changes to the root itself, as WPF's OpenAdminShell does. Undefined for any other program or a
 * root that isn't a whole path.
 */
export function adminShellCommand(exe: unknown, root: unknown): string | undefined {
  if (!ADMIN_SHELLS.includes(exe as AdminShell) || typeof root !== "string" || !isWholePath(root)) return undefined;
  const args =
    exe === "cmd.exe" ? `/k cd /d "${root}"` : `-NoExit -Command "Set-Location -LiteralPath ${psQuote(root)}"`;
  return `Start-Process -FilePath ${psQuote(exe as string)} -Verb RunAs -ArgumentList ${psQuote(args)}`;
}

/**
 * The workspace root the shells open in: the folder most of the roster's repos sit in (the projects slice lists each
 * repo's path under it; a whole Unix path off Windows), or undefined while no repo is listed.
 */
export function workspaceRootOf(paths: readonly string[]): string | undefined {
  const counts = new Map<string, number>();
  for (const path of paths) {
    const parent = path.replace(/[\\/]+$/, "").replace(/[\\/][^\\/]*$/, "");
    if (parent && parent !== path && (isWholePath(parent) || parent.startsWith("/")))
      counts.set(parent, (counts.get(parent) ?? 0) + 1);
  }
  let best: string | undefined;
  for (const [parent, count] of counts) if (best === undefined || count > (counts.get(best) ?? 0)) best = parent;
  return best;
}
