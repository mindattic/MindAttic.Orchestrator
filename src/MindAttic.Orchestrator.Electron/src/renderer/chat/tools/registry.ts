import type { ComponentType } from "react";
import type { ToolBlock } from "../model/transcript";
import { AnsiOutput, BashBody } from "./BashTool";
import { PromptBody, TodoBody } from "./bodies";
import { FileBody } from "./FileTool";
import { GenericTool } from "./GenericTool";
import { PlanBody } from "./PlanTool";
import { mcpName, toolSummary } from "./summaries";

export interface ToolBodyProps {
  readonly tool: ToolBlock;
}

/** How a tool's card looks: its glyph (Segoe Fluent Icons), its header line and what it shows above its result. */
export interface ToolView {
  readonly icon: string;
  readonly summary: (input: unknown) => string;
  /** Null when the summary says all of the input. */
  readonly Body: ComponentType<ToolBodyProps> | null;
  /** Draws the result's text; plain text when absent. */
  readonly Output?: ComponentType<{ readonly text: string }>;
}

function view(name: string, icon: string, Body: ComponentType<ToolBodyProps> | null): ToolView {
  return { icon, summary: (input) => toolSummary(name, input), Body };
}

const views: Readonly<Record<string, ToolView>> = {
  Read: view("Read", "", null),
  Write: view("Write", "", FileBody),
  Edit: view("Edit", "", FileBody),
  MultiEdit: view("MultiEdit", "", FileBody),
  NotebookEdit: view("NotebookEdit", "", FileBody),
  Grep: view("Grep", "", null),
  Glob: view("Glob", "", null),
  Bash: { ...view("Bash", "", BashBody), Output: AnsiOutput },
  WebFetch: view("WebFetch", "", null),
  WebSearch: view("WebSearch", "", null),
  Task: view("Task", "", PromptBody),
  Agent: view("Agent", "", PromptBody),
  TodoWrite: view("TodoWrite", "", TodoBody),
  ExitPlanMode: view("ExitPlanMode", "", PlanBody),
};

/** The view for a tool by name; unknown and mcp__* tools get GenericTool. */
export function toolView(name: string): ToolView {
  return views[name] ?? view(name, mcpName(name) ? "" : "", GenericTool);
}
