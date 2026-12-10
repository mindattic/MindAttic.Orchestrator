import type { ToolBodyProps } from "./registry";

/** Any tool without a body of its own, MCP tools among them: its input as pretty JSON. */
export function GenericTool({ tool }: ToolBodyProps) {
  if (tool.input === undefined && tool.partialJson === "") return null;
  return <pre className="orch-tool__code">{tool.input === undefined ? tool.partialJson : JSON.stringify(tool.input, null, 2)}</pre>;
}
