import { Badge, Button } from "@mindattic/electron-react";
import { CodeBlock } from "@mindattic/electron-react/rich";
import { useShell } from "@mindattic/electron-shell";
import { openDeepLink } from "../../app/deepLinks";
import { isWholePath } from "../../../shared/deeplink";
import { fileChange } from "./diff";
import { GenericTool } from "./GenericTool";
import type { ToolBodyProps } from "./registry";

/**
 * Edit, MultiEdit, Write and NotebookEdit (M.ORCH-T3669): the file's path, which opens the file when it is a whole
 * path, then the edits as a unified diff in the kit's highlighter, or the new text collapsed and highlighted by the
 * file's extension; until its input is whole, the JSON written so far. Everything shows as text.
 */
export function FileBody({ tool }: ToolBodyProps) {
  const change = fileChange(tool.name, tool.input);
  if (!change) return <GenericTool tool={tool} />;
  return (
    <div className="orch-file">
      <div className="orch-file__header">
        <FilePath path={change.path} />
        {change.kind === "diff" && (
          <span className="orch-file__counts">
            <span className="orch-file__added">+{change.added.toLocaleString()}</span>{" "}
            <span className="orch-file__removed">-{change.removed.toLocaleString()}</span>
          </span>
        )}
        {change.kind === "diff" && change.replaceAll && <Badge kind="warn">every occurrence</Badge>}
        {change.kind === "file" && change.note && <span className="orch-chat__meta">{change.note}</span>}
      </div>
      {change.kind === "diff" ? (
        change.diff ? (
          <CodeBlock lang="diff" code={change.diff} />
        ) : (
          <div className="orch-chat__meta">No change.</div>
        )
      ) : (
        change.text && (
          <details className="orch-file__content">
            <summary>{`${change.text.split(/\r?\n/).length.toLocaleString()} lines`}</summary>
            <CodeBlock lang={change.lang} code={change.text} />
          </details>
        )
      )}
    </div>
  );
}

function FilePath({ path }: { readonly path: string }) {
  const { registry } = useShell();
  if (!isWholePath(path)) return <code className="orch-file__path">{path}</code>;
  return (
    <Button
      size="sm"
      variant="tool"
      className="orch-file__path"
      title={`Open ${path}`}
      onClick={() => {
        openDeepLink(registry, { kind: "openFile", path });
      }}
    >
      {path}
    </Button>
  );
}
