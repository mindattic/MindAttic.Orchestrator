import { text, todoList } from "./summaries";
import type { ToolBodyProps } from "./registry";

/** Bash: the whole command, as its summary shows only the first line. */
export function CommandBody({ tool }: ToolBodyProps) {
  const command = text(tool.input, "command");
  return command.includes("\n") ? <pre className="orch-tool__code">{command}</pre> : null;
}

/** Task/Agent: the prompt the subagent was given. */
export function PromptBody({ tool }: ToolBodyProps) {
  const prompt = text(tool.input, "prompt");
  return prompt ? <div className="orch-tool__prose">{prompt}</div> : null;
}

/** TodoWrite: the list as it was written. */
export function TodoBody({ tool }: ToolBodyProps) {
  return (
    <ul className="orch-tool__todos">
      {todoList(tool.input).map((todo, i) => (
        <li key={i} className={`orch-tool__todo orch-tool__todo--${todo.status}`}>
          {todo.content}
        </li>
      ))}
    </ul>
  );
}
