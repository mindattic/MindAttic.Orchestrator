import { text, todoList } from "./summaries";
import type { ToolBodyProps } from "./registry";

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
