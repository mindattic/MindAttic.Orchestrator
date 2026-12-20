import { existsSync, readdirSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { ClientError } from "./chatHost.js";

/** Each member login's Claude config folder, named by its email; a signed-in one holds .credentials.json. */
const accountsDir = (): string => path.join(os.homedir(), ".claude-accounts");

function logins(): { readonly email: string; readonly signedIn: boolean }[] {
  try {
    return readdirSync(accountsDir(), { withFileTypes: true })
      .filter((entry) => entry.isDirectory() && entry.name.includes("@"))
      .map((entry) => ({ email: entry.name, signedIn: existsSync(path.join(accountsDir(), entry.name, ".credentials.json")) }))
      .sort((a, b) => a.email.localeCompare(b.email));
  } catch {
    return [];
  }
}

const signedInList = (): string =>
  logins()
    .filter((login) => login.signedIn)
    .map((login) => login.email)
    .join(", ") || "none";

/**
 * The login a new chat runs on: `wanted` as an email or the part before its @; else the login this terminal's Claude runs
 * on (CLAUDE_CONFIG_DIR inside the accounts folder); else the first signed-in member login.
 */
export function pickLogin(wanted: string | undefined): string {
  const all = logins();
  if (wanted !== undefined) {
    const key = wanted.toLowerCase();
    const found = all.find((login) => login.email.toLowerCase() === key || login.email.toLowerCase().split("@")[0] === key);
    if (found) return found.email;
    if (key.includes("@")) return wanted;
    throw new ClientError(`No login matches "${wanted}". Signed in: ${signedInList()}.`);
  }
  const configDir = process.env.CLAUDE_CONFIG_DIR;
  if (configDir && path.dirname(path.resolve(configDir)).toLowerCase() === accountsDir().toLowerCase()) {
    const own = all.find((login) => login.email.toLowerCase() === path.basename(configDir).toLowerCase());
    if (own?.signedIn) return own.email;
  }
  const first = all.find((login) => login.signedIn);
  if (!first) throw new ClientError(`No member login is signed in; pass --login <email>. Known: ${all.map((l) => l.email).join(", ") || "none"}.`);
  return first.email;
}
