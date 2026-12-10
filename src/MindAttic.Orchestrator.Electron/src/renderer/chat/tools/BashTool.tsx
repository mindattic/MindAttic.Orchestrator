import { Badge } from "@mindattic/electron-react";
import type { CSSProperties } from "react";
import { parseAnsi, type AnsiStyle } from "./ansi";
import type { ToolBodyProps } from "./registry";
import { bashOutcome, text } from "./summaries";

/** Bash (M.ORCH-T3670): the whole command, and once it ran, its exit code or that it was interrupted. */
export function BashBody({ tool }: ToolBodyProps) {
  const outcome = bashOutcome(tool.result);
  return (
    <div className="orch-bash">
      <pre className="orch-tool__code orch-bash__command">
        <span className="orch-bash__prompt" aria-hidden>
          ${" "}
        </span>
        {text(tool.input, "command")}
      </pre>
      {outcome && (
        <Badge kind={outcome.kind === "exit" && outcome.code === 0 ? "good" : outcome.kind === "interrupted" ? "warn" : "bad"}>
          {outcome.kind === "exit" ? `exit ${String(outcome.code)}` : outcome.kind === "interrupted" ? "interrupted" : "failed"}
        </Badge>
      )}
    </div>
  );
}

/** A command's output with its ANSI colours as styled spans; the text stays text. */
export function AnsiOutput({ text: output }: { readonly text: string }) {
  return (
    <>
      {parseAnsi(output).map((span, i) => (
        <span key={i} style={spanStyle(span.style)}>
          {span.text}
        </span>
      ))}
    </>
  );
}

function spanStyle(style: AnsiStyle): CSSProperties | undefined {
  const fg = style.inverse ? (style.bg ?? "var(--ma-surface)") : style.fg;
  const bg = style.inverse ? (style.fg ?? "var(--ma-text)") : style.bg;
  if (!fg && !bg && !style.bold && !style.dim && !style.italic && !style.underline) return undefined;
  return {
    color: fg ?? undefined,
    backgroundColor: bg ?? undefined,
    fontWeight: style.bold ? "bold" : undefined,
    opacity: style.dim ? 0.7 : undefined,
    fontStyle: style.italic ? "italic" : undefined,
    textDecoration: style.underline ? "underline" : undefined,
  };
}
