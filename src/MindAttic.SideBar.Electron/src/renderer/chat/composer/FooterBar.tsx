import type { ChatInfo } from "../../../shared/chat-contract";
import type { Transcript } from "../model/transcript";
import { folderName, formatTotals, lastTurnTotals, loginLabel, sessionTotals } from "./footer";
import { ModelPicker } from "./ModelPicker";
import { ModePicker } from "./ModePicker";

export interface FooterBarProps {
  readonly chatId: string;
  readonly transcript: Transcript;
  /** The chat as ChatHost lists it; null until it has answered. */
  readonly info: ChatInfo | null;
  /** The pickers can't change anything while ChatHost is disconnected. */
  readonly disabled: boolean;
  readonly onError: (message: string) => void;
}

/**
 * The bar under the composer (M.ORCH-T3676): the chat's login and folder, the model and permission-mode pickers, and
 * the last turn's and the session's cost and tokens.
 */
export function FooterBar({ chatId, transcript, info, disabled, onError }: FooterBarProps) {
  const last = lastTurnTotals(transcript.items);
  const session = sessionTotals(transcript.items);
  return (
    <div className="orch-composer__footer orch-chat__meta" data-testid="chat-footer-bar">
      {info && (
        <span className="orch-composer__where" title={`${loginLabel(info.login)}\n${info.cwd}`}>
          {loginLabel(info.login)} &middot; {folderName(info.cwd)}
        </span>
      )}
      <ModelPicker chatId={chatId} model={transcript.model ?? info?.model ?? null} disabled={disabled} onError={onError} />
      <ModePicker
        chatId={chatId}
        mode={transcript.permissionMode ?? info?.permissionMode ?? null}
        running={transcript.streaming}
        disabled={disabled}
        onError={onError}
      />
      {last && (
        <span className="orch-composer__cost">
          <span title="The last turn's cost and tokens">Turn {formatTotals(last)}</span>
          <span title="Every turn of this chat added up">Session {formatTotals(session)}</span>
        </span>
      )}
    </div>
  );
}
