import type { ChatOk, ChatPermissionRespondParams } from "../../../shared/chat-contract";
import { text } from "./summaries";

/** Told to Claude when the person keeps planning without saying why. */
export const KEEP_PLANNING_MESSAGE = "Keep planning: the plan is not approved yet.";

/** An ExitPlanMode call's plan, as markdown; empty when its input has none. */
export function planText(input: unknown): string {
  return text(input, "plan");
}

/** The answer to ExitPlanMode's permission request (M.ORCH-T3670): approve allows it; keep planning denies it with the person's note. */
export function planResponse(chatId: string, requestId: string, approve: boolean, note = ""): ChatPermissionRespondParams {
  if (approve) return { chatId, requestId, decision: "allow" };
  return { chatId, requestId, decision: "deny", message: note.trim() || KEEP_PLANNING_MESSAGE };
}

/** Sends the plan's answer through `respond` (the ChatClient's respondPermission). */
export function answerPlan(
  respond: (params: ChatPermissionRespondParams) => Promise<ChatOk>,
  chatId: string,
  requestId: string,
  approve: boolean,
  note?: string,
): Promise<ChatOk> {
  return respond(planResponse(chatId, requestId, approve, note));
}
