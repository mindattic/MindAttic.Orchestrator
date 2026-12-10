import { Button, TextArea } from "@mindattic/electron-react";
import { useState } from "react";
import type { ChatPermissionDecision } from "../../../shared/chat-contract";
import { StreamingMarkdown } from "../markdown/StreamingMarkdown";
import { chatClient } from "../useTranscript";
import { answerPlan, planText } from "./plan";
import type { ToolBodyProps } from "./registry";

/** ExitPlanMode's card: the plan as markdown. */
export function PlanBody({ tool }: ToolBodyProps) {
  const plan = planText(tool.input);
  return plan ? <StreamingMarkdown text={plan} /> : null;
}

export interface PlanApprovalProps {
  readonly chatId: string;
  readonly requestId: string;
  readonly input: unknown;
  readonly decision: ChatPermissionDecision | null;
}

/**
 * ExitPlanMode's permission request (M.ORCH-T3670): the plan as markdown with Approve (allow) and Keep planning (deny,
 * with the person's note told to Claude). Once answered it says which.
 */
export function PlanApproval({ chatId, requestId, input, decision }: PlanApprovalProps) {
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const plan = planText(input);
  const answer = (approve: boolean) => {
    setBusy(true);
    setError(null);
    const client = chatClient(chatId);
    answerPlan((params) => client.respondPermission(params), chatId, requestId, approve, note)
      .catch((e: unknown) => {
        setError(e instanceof Error ? e.message : String(e));
      })
      .finally(() => {
        setBusy(false);
      });
  };
  return (
    <div className="orch-plan" data-testid="chat-plan">
      <div className="orch-plan__title">Plan</div>
      {plan ? <StreamingMarkdown text={plan} /> : <div className="orch-chat__meta">No plan text.</div>}
      {decision === null ? (
        <>
          <TextArea
            value={note}
            onValueChange={setNote}
            autoGrow
            rows={1}
            maxRows={6}
            placeholder="What should change? (sent with Keep planning)"
            disabled={busy}
          />
          <div className="orch-plan__actions">
            <Button variant="primary" label="Approve" busy={busy} disabled={busy} onClick={() => { answer(true); }} />
            <Button label="Keep planning" disabled={busy} onClick={() => { answer(false); }} />
          </div>
          {error && <div className="orch-chat__notice orch-chat__notice--error">{error}</div>}
        </>
      ) : (
        <div className="orch-chat__meta">{decision === "deny" ? "Kept planning" : "Approved"}</div>
      )}
    </div>
  );
}
