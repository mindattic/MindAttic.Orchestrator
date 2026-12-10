import type { ChatModel, ChatPermissionMode, ChatUsage } from "../../../shared/chat-contract";
import type { TranscriptItem } from "../model/transcript";

/** The modes the picker offers, in Claude Code's order. */
export const pickerModes: readonly { readonly value: ChatPermissionMode; readonly label: string }[] = [
  { value: "default", label: "Default" },
  { value: "acceptEdits", label: "Accept edits" },
  { value: "plan", label: "Plan" },
  { value: "bypassPermissions", label: "Bypass" },
];

/** The modes Shift+Tab steps through: Bypass is never reached by a key, only picked and confirmed. */
const cycle: readonly ChatPermissionMode[] = ["default", "acceptEdits", "plan"];

/** The mode Shift+Tab switches to: Default, Accept edits, Plan, then Default again; from any other mode, Default. */
export function nextMode(current: string | null): ChatPermissionMode {
  const at = cycle.indexOf(current as ChatPermissionMode);
  return cycle[(at + 1) % cycle.length] ?? "default";
}

/** Bypass runs every tool without asking, so switching to it needs the person's explicit yes. */
export function modeNeedsConfirm(mode: ChatPermissionMode): boolean {
  return mode === "bypassPermissions";
}

/** Why a mode can't be picked now, or undefined: ChatHost takes Bypass only while no turn runs. */
export function modeUnavailable(mode: ChatPermissionMode, running: boolean): string | undefined {
  return mode === "bypassPermissions" && running ? "Once the turn ends or is interrupted" : undefined;
}

export function modeLabel(mode: string | null): string {
  return pickerModes.find((m) => m.value === mode)?.label ?? mode ?? "Default";
}

/** What the pickers call on ChatHost. */
export interface FooterCalls {
  setMode(params: { chatId: string; mode: ChatPermissionMode }): Promise<unknown>;
  setModel(params: { chatId: string; model: string }): Promise<unknown>;
}

/**
 * Switches the chat's mode, asking `confirm` first for Bypass; resolves false when the person declined or the mode is
 * already in effect. The picker shows the mode once `mode.changed` comes back, from this client or any other.
 */
export async function pickMode(
  calls: FooterCalls,
  chatId: string,
  current: string | null,
  mode: ChatPermissionMode,
  confirm: () => Promise<boolean>,
): Promise<boolean> {
  if (mode === (current ?? "default")) return false;
  if (modeNeedsConfirm(mode) && !(await confirm())) return false;
  await calls.setMode({ chatId, mode });
  return true;
}

/** Switches the chat's model; resolves false when it is already the one in use. */
export async function pickModel(calls: FooterCalls, chatId: string, current: string | null, model: string): Promise<boolean> {
  if (model === current) return false;
  await calls.setModel({ chatId, model });
  return true;
}

/** The model picker's rows: ChatHost's models, with the one in use added when the list doesn't name it. */
export function modelOptions(
  models: readonly ChatModel[],
  current: string | null,
): { readonly value: string; readonly label: string; readonly description?: string }[] {
  const options = models.map((m) => ({ value: m.value, label: m.displayName, description: m.description || undefined }));
  if (current && !options.some((o) => o.value === current)) options.unshift({ value: current, label: current, description: undefined });
  return options;
}

/** A turn's or a session's spend. */
export interface CostTotals {
  readonly costUsd: number;
  readonly usage: ChatUsage;
}

const noUsage: ChatUsage = { input: 0, output: 0, cacheRead: 0, cacheCreation: 0 };

/** The last ended turn's cost and tokens, or null before any turn ended. */
export function lastTurnTotals(items: readonly TranscriptItem[]): CostTotals | null {
  for (let i = items.length - 1; i >= 0; i--) {
    const item = items[i];
    if (item?.kind === "footer") return { costUsd: item.costUsd, usage: item.usage };
  }
  return null;
}

/** Every ended turn's cost and tokens added up. */
export function sessionTotals(items: readonly TranscriptItem[]): CostTotals {
  let costUsd = 0;
  let usage = noUsage;
  for (const item of items) {
    if (item.kind !== "footer") continue;
    costUsd += item.costUsd;
    usage = {
      input: usage.input + item.usage.input,
      output: usage.output + item.usage.output,
      cacheRead: usage.cacheRead + item.usage.cacheRead,
      cacheCreation: usage.cacheCreation + item.usage.cacheCreation,
    };
  }
  return { costUsd, usage };
}

/** Dollars: four places under a cent, two from a dollar on, three between. */
export function formatCost(usd: number): string {
  const places = usd === 0 ? 2 : usd < 0.01 ? 4 : usd < 1 ? 3 : 2;
  return `$${usd.toFixed(places)}`;
}

/** A token count: exact under a thousand, then 1.2k, 12k, 1.2M. */
export function formatTokens(count: number): string {
  if (count < 1000) return String(count);
  if (count < 1_000_000) {
    const k = count / 1000;
    return `${k < 10 ? k.toFixed(1).replace(/\.0$/, "") : Math.round(k).toString()}k`;
  }
  const m = count / 1_000_000;
  return `${m < 10 ? m.toFixed(1).replace(/\.0$/, "") : Math.round(m).toString()}M`;
}

/** "$0.012 · 1.2k in · 340 out" with cached reads when there were any. */
export function formatTotals(totals: CostTotals): string {
  const { usage } = totals;
  return [
    formatCost(totals.costUsd),
    `${formatTokens(usage.input + usage.cacheCreation)} in`,
    `${formatTokens(usage.output)} out`,
    usage.cacheRead > 0 ? `${formatTokens(usage.cacheRead)} cached` : null,
  ]
    .filter(Boolean)
    .join(" · ");
}

/** The login as the bar shows it: "" is the global login. */
export function loginLabel(login: string): string {
  return login === "" ? "Global login" : login;
}

/** A folder's last name, for a path with either slash. */
export function folderName(cwd: string): string {
  const parts = cwd.split(/[\\/]+/).filter(Boolean);
  return parts.at(-1) ?? cwd;
}
