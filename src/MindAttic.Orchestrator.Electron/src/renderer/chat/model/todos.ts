import type { ChatTodo } from "../../../shared/chat-contract";

export type TodoState = "pending" | "in_progress" | "completed";

/** A todo as the panel shows it: an item in progress reads its activeForm ("Running the build"), the others their content. */
export interface TodoRow {
  readonly state: TodoState;
  readonly label: string;
}

/** The latest TodoWrite list as rows (M.ORCH-T3670); a status the panel does not know reads as pending. */
export function todoRows(todos: readonly ChatTodo[]): TodoRow[] {
  return todos.map((todo) => {
    const state: TodoState = todo.status === "in_progress" || todo.status === "completed" ? todo.status : "pending";
    return { state, label: state === "in_progress" ? todo.activeForm || todo.content : todo.content };
  });
}

export interface TodoCounts {
  readonly total: number;
  readonly completed: number;
  readonly inProgress: number;
  readonly pending: number;
}

export function todoCounts(rows: readonly TodoRow[]): TodoCounts {
  const count = (state: TodoState) => rows.filter((row) => row.state === state).length;
  return { total: rows.length, completed: count("completed"), inProgress: count("in_progress"), pending: count("pending") };
}
