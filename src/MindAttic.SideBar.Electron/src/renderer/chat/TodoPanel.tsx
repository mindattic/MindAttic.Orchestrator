import { useCliMode } from "./cliContext";
import { Spinner } from "@mindattic/electron-react";
import type { ChatTodo } from "../../shared/chat-contract";
import { todoCounts, todoRows } from "./model/todos";

/**
 * The chat's current TodoWrite list (M.ORCH-T3670), from the latest todo.update: pending, in progress (its activeForm
 * with a spinner) and completed (struck through), collapsible under its counts. Hidden while the list is empty.
 */
export function TodoPanel({ todos }: { readonly todos: readonly ChatTodo[] }) {
  // M.ORCH-T5510: in a CliLite window the list reads as Claude Code's, ☐ to do and ☒ done, the one in progress bold.
  const cli = useCliMode();
  const rows = todoRows(todos);
  if (rows.length === 0) return null;
  const counts = todoCounts(rows);
  return (
    <details className="orch-todos" open data-testid="chat-todos">
      <summary className="orch-todos__header">
        <span className="orch-todos__title">Todos</span>
        <span className="orch-chat__meta">
          {[
            `${String(counts.completed)} of ${String(counts.total)} done`,
            counts.inProgress > 0 ? `${String(counts.inProgress)} in progress` : null,
            counts.pending > 0 ? `${String(counts.pending)} pending` : null,
          ]
            .filter(Boolean)
            .join(" · ")}
        </span>
      </summary>
      <ul className="orch-todos__list">
        {rows.map((row, i) => (
          <li key={i} className={`orch-todos__item orch-todos__item--${row.state}`}>
            <span className="orch-todos__mark" aria-hidden>
              {cli ? (
                row.state === "completed" ? "☒" : "☐"
              ) : row.state === "in_progress" ? (
                <Spinner size="xs" label="In progress" />
              ) : row.state === "completed" ? (
                "\uE73E"
              ) : (
                "\uEA3A"
              )}
            </span>
            <span className="orch-todos__label">{row.label}</span>
          </li>
        ))}
      </ul>
    </details>
  );
}
