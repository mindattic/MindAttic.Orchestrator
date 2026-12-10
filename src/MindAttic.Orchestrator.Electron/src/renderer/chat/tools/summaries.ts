/** A tool result longer than this many lines opens cut to RESULT_PREVIEW_LINES, with Show all. */
export const RESULT_LONG_LINES = 200;
export const RESULT_PREVIEW_LINES = 40;

/** The one line a tool card's header reads, as Claude Code writes it: `Read src/x.cs (lines 10-80)`, `Grep "pattern" in src`. */
export function toolSummary(name: string, input: unknown): string {
  const field = (key: string) => text(input, key);
  switch (name) {
    case "Read": {
      const offset = number(input, "offset");
      const limit = number(input, "limit");
      const from = offset ?? 1;
      const lines = limit !== null ? ` (lines ${String(from)}-${String(from + limit - 1)})` : offset !== null ? ` (from line ${String(offset)})` : "";
      return `Read ${field("file_path")}${lines}`;
    }
    case "Write":
    case "Edit":
    case "MultiEdit":
      return `${name} ${field("file_path")}`;
    case "NotebookEdit":
      return `Edit ${field("notebook_path")}`;
    case "Grep":
    case "Glob": {
      const path = field("path");
      const glob = name === "Grep" ? field("glob") : "";
      return `${name} "${field("pattern")}"${path ? ` in ${path}` : ""}${glob ? ` (${glob})` : ""}`;
    }
    case "Bash": {
      const lines = field("command").trim().split(/\r?\n/);
      return `Bash: ${lines[0] ?? ""}${lines.length > 1 ? " ..." : ""}`;
    }
    case "WebFetch":
      return `Fetch ${field("url")}`;
    case "WebSearch":
      return `Search "${field("query")}"`;
    case "Task":
    case "Agent": {
      const kind = field("subagent_type");
      return `Agent: ${field("description") || "subagent"}${kind ? ` (${kind})` : ""}`;
    }
    case "TodoWrite": {
      const todos = todoList(input);
      const done = todos.filter((t) => t.status === "completed").length;
      return `Update todos (${String(done)} of ${String(todos.length)} done)`;
    }
    case "ExitPlanMode":
      return "Plan";
  }
  const mcp = mcpName(name);
  return mcp ? `${mcp.server}: ${mcp.tool}` : name;
}

/** `mcp__server__tool` split into its server and tool; null for any other name. */
export function mcpName(name: string): { readonly server: string; readonly tool: string } | null {
  const match = /^mcp__(.+?)__(.+)$/.exec(name);
  return match?.[1] && match[2] ? { server: match[1], tool: match[2] } : null;
}

/** What a result shows before Show all: all of it up to RESULT_LONG_LINES lines, else its first RESULT_PREVIEW_LINES. */
export function resultPreview(content: string): { readonly text: string; readonly hiddenLines: number } {
  const lines = content.split(/\r?\n/);
  if (lines.length <= RESULT_LONG_LINES) return { text: content, hiddenLines: 0 };
  return { text: lines.slice(0, RESULT_PREVIEW_LINES).join("\n"), hiddenLines: lines.length - RESULT_PREVIEW_LINES };
}

/** How a Bash call ended, for its badge: Claude Code starts a failed command's result with `Exit code N`; null while it runs. */
export function bashOutcome(
  result: { readonly isError: boolean; readonly content: string } | null,
): { readonly kind: "exit"; readonly code: number } | { readonly kind: "failed" | "interrupted" } | null {
  if (!result) return null;
  if (/\[Request interrupted by user|^Command (was )?(manually )?interrupted/im.test(result.content)) return { kind: "interrupted" };
  const exit = /^Exit code (\d+)/.exec(result.content);
  if (exit?.[1]) return { kind: "exit", code: Number(exit[1]) };
  return result.isError ? { kind: "failed" } : { kind: "exit", code: 0 };
}

/** A TodoWrite call's items; none when its input has no list. */
export function todoList(input: unknown): readonly { readonly content: string; readonly status: string }[] {
  const todos = record(input)?.todos;
  if (!Array.isArray(todos)) return [];
  return todos.map((t: unknown) => ({ content: text(t, "content"), status: text(t, "status") }));
}

/** The input's string field `key`; empty when it is missing or not a string. */
export function text(input: unknown, key: string): string {
  const value = record(input)?.[key];
  return typeof value === "string" ? value : "";
}

function number(input: unknown, key: string): number | null {
  const value = record(input)?.[key];
  return typeof value === "number" && Number.isFinite(value) ? value : null;
}

function record(input: unknown): Record<string, unknown> | null {
  return typeof input === "object" && input !== null ? (input as Record<string, unknown>) : null;
}
