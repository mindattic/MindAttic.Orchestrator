import { Button, TextArea } from "@mindattic/electron-react";
import { useState } from "react";
import type { ChatPermissionDecision } from "../../../shared/chat-contract";
import type { ToolBlock, TurnBlock } from "../model/transcript";
import { toolView } from "../tools/registry";
import { chatClient } from "../useTranscript";
import { AskFrame } from "./AskFrame";
import { useCliMode } from "../cliContext";
import { allowAlwaysLabel, answerPermission, decisionText, permissionKeyDecision, type AskKey } from "./permission";

export type PermissionBlock = Extract<TurnBlock, { type: "permission" }>;

/** The call the request is for, as its tool card would show it before it runs. */
function previewTool(block: PermissionBlock): ToolBlock {
  return {
    type: "tool",
    id: block.toolUseId,
    name: block.toolName,
    input: block.input,
    partialJson: "",
    result: null,
    children: [],
  };
}

/**
 * A permission request (M.ORCH-T3671): what the tool will do, through its own tool body (a diff for edits, the command
 * for Bash), and Allow, Allow always (naming the rule kept) and Deny (with an optional message) on keys 1, 2 and 3.
 * A permission.resolved from any page shows the answer and takes the buttons away, so two pages never both answer.
 */
export function PermissionCard({ chatId, block }: { readonly chatId: string; readonly block: PermissionBlock }) {
  // M.ORCH-T5510: in a CliLite window the choices read as Claude Code's numbered list.
  const cli = useCliMode();
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const view = toolView(block.toolName);
  const Body = view.Body;
  const tool = previewTool(block);
  const answer = (decision: ChatPermissionDecision) => {
    setBusy(true);
    setError(null);
    const client = chatClient(chatId);
    answerPermission((params) => client.respondPermission(params), chatId, block.id, decision, message)
      .catch((e: unknown) => {
        setError(e instanceof Error ? e.message : String(e));
      })
      .finally(() => {
        setBusy(false);
      });
  };
  const onKey = (key: AskKey, armed: boolean) => {
    const decision = permissionKeyDecision(key, {
      resolved: block.decision !== null,
      busy,
      allowAlways: block.allowAlways,
      armed,
    });
    if (decision === null) return false;
    answer(decision);
    return true;
  };
  const title = (
    <>
      <span className="orch-ask__icon" aria-hidden>
        {view.icon}
      </span>
      {block.title ?? `Allow ${view.summary(block.input)}?`}
    </>
  );
  return (
    <AskFrame
      title={title}
      resolved={block.decision && decisionText(block.decision)}
      onKey={onKey}
      testId="chat-permission"
    >
      {Body ? <Body tool={tool} /> : <pre className="orch-tool__code">{view.summary(block.input)}</pre>}
      {block.decision === null && (
        <>
          <TextArea
            value={message}
            onValueChange={setMessage}
            autoGrow
            rows={1}
            maxRows={6}
            placeholder={cli ? "" : "Tell Claude what to do instead (sent with Deny)"}
            disabled={busy}
          />
          <div className="orch-ask__actions">
            <Button
              variant="primary"
              busy={busy}
              disabled={busy}
              onClick={() => {
                answer("allow");
              }}
            >
              {cli ? "1. Yes" : "1 Allow"}
            </Button>
            {block.allowAlways && (
              <Button
                className="orch-ask__always"
                disabled={busy}
                title={`2 ${allowAlwaysLabel(block.suggestions)}`}
                onClick={() => {
                  answer("allowAlways");
                }}
              >{cli ? `2. Yes, and ${allowAlwaysLabel(block.suggestions).replace(/^Allow always/i, "don't ask again")}` : `2 ${allowAlwaysLabel(block.suggestions)}`}</Button>
            )}
            <Button
              disabled={busy}
              onClick={() => {
                answer("deny");
              }}
            >
              {cli ? "3. No, and tell Claude what to do differently" : "3 Deny"}
            </Button>
          </div>
          {error && <div className="orch-chat__notice orch-chat__notice--error">{error}</div>}
        </>
      )}
    </AskFrame>
  );
}
