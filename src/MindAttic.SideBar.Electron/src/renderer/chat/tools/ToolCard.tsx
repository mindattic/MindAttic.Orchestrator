import { Button } from "@mindattic/electron-react";
import { useState } from "react";
import type { ToolBlock } from "../model/transcript";
import { toolView, type ToolView } from "./registry";
import { resultPreview } from "./summaries";
import { useCliMode, useCliVerbose } from "../cliContext";
import { cliBashLines, cliResultLines, cliToolLine } from "../cliMode";

export type ToolState = "writing" | "running" | "done" | "error";

export function toolState(tool: ToolBlock): ToolState {
  if (tool.result) return tool.result.isError ? "error" : "done";
  return tool.input === undefined ? "writing" : "running";
}

const stateText: Readonly<Record<ToolState, string>> = {
  writing: "Writing...",
  running: "Running...",
  done: "Done",
  error: "Failed",
};

/** One tool call (M.ORCH-T3668): a collapsed header with its glyph, one-line summary and state; open, its input, its subagent's calls and its result. */
export function ToolCard({ tool }: { readonly tool: ToolBlock }) {
  const cli = useCliMode();
  if (cli) return <CliToolCard tool={tool} />;
  return <PanelToolCard tool={tool} />;
}

/**
 * A tool call as Claude Code prints it (M.ORCH-T5510): "● Bash(git status)" with the result's first lines under a "⎿" and
 * "… +N lines (ctrl+o to expand)", as Claude Code words it; Ctrl+O or a click opens the whole result, and a subagent's own calls are listed under its line.
 */
function CliToolCard({ tool }: { readonly tool: ToolBlock }) {
  const [opened, setOpen] = useState(false);
  const { verbose } = useCliVerbose();
  const open = opened || verbose;
  const state = toolState(tool);
  const bash = tool.input === undefined ? undefined : cliBashLines(tool.name, tool.input);
  const folded = tool.result ? cliResultLines(tool.result.content) : null;
  const lines = tool.result && open ? tool.result.content.split(/\r?\n/) : (folded?.lines ?? []);
  return (
    <div className={`orch-tool orch-tool--${state} orch-cli-tool`}>
      <div className="orch-cli-tool__line">
        {tool.input === undefined ? tool.name : (bash?.head ?? cliToolLine(tool.name, tool.input))}
      </div>
      {tool.children.length > 0 && (
        <div className="orch-tool__children">
          {tool.children.map((child) => (
            <ToolCard key={child.id} tool={child} />
          ))}
        </div>
      )}
      {state === "running" && <div className="orch-tool__body">{bash?.command ?? "Running…"}</div>}
      {tool.result && (
        <div
          className={tool.result.isError ? "orch-tool__body orch-cli-tool__result--error" : "orch-tool__body"}
          onClick={() => {
            setOpen((was) => !was);
          }}
        >
          <pre className="orch-cli-tool__result">{lines.join("\n")}</pre>
          {!open && folded && folded.hidden > 0 && (
            <div className="orch-cli-tool__more">… +{folded.hidden.toLocaleString()} lines (ctrl+o to expand)</div>
          )}
        </div>
      )}
    </div>
  );
}

/** One tool call in the chat page's panel look (M.ORCH-T3668). */
function PanelToolCard({ tool }: { readonly tool: ToolBlock }) {
  const view = toolView(tool.name);
  const state = toolState(tool);
  const summary = tool.input === undefined ? tool.name : view.summary(tool.input);
  const Body = view.Body;
  return (
    <details className={`orch-tool orch-tool--${state}`}>
      <summary className="orch-tool__header" title={summary}>
        <span className="orch-tool__icon" aria-hidden>
          {view.icon}
        </span>
        <span className="orch-tool__summary">{summary}</span>
        <span className="orch-tool__state">{stateText[state]}</span>
      </summary>
      <div className="orch-tool__body">
        {Body && <Body tool={tool} />}
        {tool.children.length > 0 && (
          <div className="orch-tool__children">
            {tool.children.map((child) => (
              <ToolCard key={child.id} tool={child} />
            ))}
          </div>
        )}
        {tool.result && <ToolResult result={tool.result} Output={view.Output} />}
      </div>
    </details>
  );
}

function ToolResult({
  result,
  Output,
}: {
  readonly result: NonNullable<ToolBlock["result"]>;
  readonly Output: ToolView["Output"];
}) {
  const [all, setAll] = useState(false);
  const preview = resultPreview(result.content);
  return (
    <div className={result.isError ? "orch-tool__result orch-tool__result--error" : "orch-tool__result"}>
      <pre className="orch-tool__code">
        {Output ? <Output text={all ? result.content : preview.text} /> : all ? result.content : preview.text}
      </pre>
      {!all && preview.hiddenLines > 0 && (
        <Button
          size="sm"
          onClick={() => {
            setAll(true);
          }}
        >
          Show all ({preview.hiddenLines.toLocaleString()} more lines)
        </Button>
      )}
      {result.truncated && <div className="orch-chat__meta">Cut short by ChatHost.</div>}
    </div>
  );
}
