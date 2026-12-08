// The secret shapes of MindAttic.Orchestrator.Term's SecretShapes.cs (M.ORCH-T963), ported so ChatHost's log masks
// the same tokens the gateway, the dashboard's activity text and the context gate do. A shape added there is added here.

const start = String.raw`(?<![A-Za-z0-9_\-])`;

export const tokenShapes: readonly string[] = [
  start + String.raw`sk-ant-[A-Za-z0-9_\-]{20,}`,
  start + String.raw`sk-(?:proj-|svcacct-|admin-)?[A-Za-z0-9_\-]{20,}`,
  start + String.raw`gh[pousr]_[A-Za-z0-9]{30,}`,
  start + String.raw`github_pat_[A-Za-z0-9_]{40,}`,
  start + String.raw`(?:AKIA|ASIA)[A-Z0-9]{16}(?![A-Za-z0-9])`,
  start + String.raw`eyJ[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]{10,}`,
  start + String.raw`xox[abposr]-[A-Za-z0-9\-]{10,}`,
  start + String.raw`AIza[A-Za-z0-9_\-]{35,}`,
  start + String.raw`[spr]k_(?:live|test)_[A-Za-z0-9]{16,}`,
];

// SecretShapes.Assigned: group 1 is the name part (kept), group 2 the value. Node 20 has no scoped (?i:...), so the
// whole pattern runs case-insensitively; its value class already takes both cases.
const assigned = String.raw`((?:key|token|secret|password|passwd|pwd)["']?[ \t]*[:=][ \t]*["']?|\bbearer[ \t]+)([A-Za-z0-9+/_\-.~]{16,}={0,2})`;

const longRun = String.raw`(?<![A-Za-z0-9+/=_\-])(?=[A-Za-z0-9+/=_\-]*[0-9])[A-Za-z0-9+/=_\-]{32,}`;

export const mask = "***";

const assignedRegex = new RegExp(assigned, "gi");
const tokenRegex = new RegExp([...tokenShapes, longRun].join("|"), "g");

/** `text` with every secret shape replaced by `***`; a name before an assigned value is kept (`token=***`). */
export function redact(text: string): string {
  if (!text) return text;
  return text.replace(assignedRegex, (_m, name: string) => name + mask).replace(tokenRegex, mask);
}

/** A copy of `value` with every string inside it redacted, for a log entry's fields. */
export function redactValue(value: unknown, depth = 0): unknown {
  if (typeof value === "string") return redact(value);
  if (value === null || typeof value !== "object") return value;
  if (depth > 8) return "[deep]";
  if (value instanceof Error) return { name: value.name, message: redact(value.message), stack: redact(value.stack ?? "") };
  if (Array.isArray(value)) return value.map((item) => redactValue(item, depth + 1));
  const out: Record<string, unknown> = {};
  for (const [key, item] of Object.entries(value)) out[key] = redactValue(item, depth + 1);
  return out;
}
