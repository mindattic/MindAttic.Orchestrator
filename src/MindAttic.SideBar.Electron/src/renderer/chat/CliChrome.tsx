import { TitleBar } from "@mindattic/electron-react";
import { useEffect, useState } from "react";
import { chatClient } from "./useTranscript";
import { pickMode, pickModel } from "./composer/footer";
import { type CliCommand, modeLabel, modelLabel, repoTitle, workingLine } from "./cliMode";

/** How often the working line's clock ticks. */
const WORKING_TICK_MS = 1000;

/** The CliLite window's draggable title bar (M.ORCH-T5510): the repo's name, and the window's caption buttons. */
export function CliTitleBar({ cwd }: { readonly cwd: string | null | undefined }) {
  const title = repoTitle(cwd);
  return <TitleBar className="orch-cli__titlebar" title={title} icon={<span className="orch-cli__icon" aria-hidden>✻</span>} />;
}

/** Claude Code's working line over the box while a turn runs: "✻ Working… (12s · esc to interrupt)", ticking each second.
 * Mount it only while the turn runs: the clock starts at mount. */
export function CliWorkingLine() {
  const [startedAt] = useState(() => Date.now());
  const [now, setNow] = useState(startedAt);
  useEffect(() => {
    const tick = setInterval(() => {
      setNow(Date.now());
    }, WORKING_TICK_MS);
    return () => {
      clearInterval(tick);
    };
  }, []);
  return (
    <div className="orch-cli__working" role="status">
      <span className="orch-cli__spinner" aria-hidden>
        ✻
      </span>{" "}
      {workingLine(now - startedAt)}
    </div>
  );
}

/** The status line under the box, as Claude Code's: the model, the repo and the mode ("⏸ plan mode on"). */
export function CliStatusLine({ model, cwd, mode }: { readonly model: string | null; readonly cwd: string | null | undefined; readonly mode: string | null }) {
  const label = modelLabel(model);
  const modeText = modeLabel(mode);
  return (
    <div className="orch-cli__status" data-testid="chat-footer-bar">
      <div>
        {label && <span className="orch-cli__model">{label}</span>}
        {label && <span className="orch-cli__sep"> │ </span>}
        <span>{repoTitle(cwd)}</span>
      </div>
      <div className={`orch-cli__mode${mode === "plan" ? " orch-cli__mode--plan" : ""}`}>
        {modeText || "? for shortcuts"}
      </div>
    </div>
  );
}

/**
 * Runs a command the window handles itself (/model, /plan): switches through ChatHost's setModel/setMode. Answers the line
 * to show in the transcript's place (as Claude Code prints its "⎿" result line), or throws with why it couldn't.
 */
export async function runCliCommand(chatId: string, command: CliCommand, model: string | null, mode: string | null): Promise<string> {
  const client = chatClient(chatId);
  if (command.kind === "plan") {
    const next = command.on ? "plan" : "default";
    const changed = await pickMode(client, chatId, mode, next, () => Promise.resolve(true));
    return changed ? (command.on ? "Plan mode on" : "Plan mode off") : command.on ? "Already in plan mode" : "Not in plan mode";
  }
  if (command.model === null) {
    const models = await client.models(chatId);
    const list = models.map((m) => m.value).join(", ");
    return `Model: ${modelLabel(model) || "default"}. Switch with /model <name>${list ? ` (${list})` : ""}`;
  }
  const changed = await pickModel(client, chatId, model, command.model);
  return changed ? `Set model to ${modelLabel(command.model)}` : `Already on ${modelLabel(command.model)}`;
}
