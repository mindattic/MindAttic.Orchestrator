import { Badge, TitleBar } from "@mindattic/electron-react";
import { tabStatusKind, tabStatusOf } from "../theme/variants";
import { useEffect, useState } from "react";
import { chatClient } from "./useTranscript";
import { AnsiOutput } from "./tools/BashTool";
import { pickMode, pickModel } from "./composer/footer";
import { type CliCommand, modeLabel, modelLabel, repoTitle, workingLine } from "./cliMode";

/** How often the working line's clock ticks. */
const WORKING_TICK_MS = 1000;

/**
 * The CliLite window's draggable title bar (M.ORCH-T5510): the repo's name, and the window's caption buttons. Its icon is the
 * chat's state (M.ORCH-T5516), drawn by the same badge from the same chats-slice status as the chat's row in SideBar: a
 * spinner while it works, ? while it waits on you, zzz when idle; the chat glyph when the state isn't known.
 */
export function CliTitleBar({ cwd, status }: { readonly cwd: string | null | undefined; readonly status?: string | null }) {
  const title = repoTitle(cwd);
  const state = tabStatusOf(status);
  const icon = state ? (
    <Badge kind={tabStatusKind(state)} />
  ) : (
    <span className="orch-cli__icon" aria-label="Chat">
      {"\u{1F4AC}"}
    </span>
  );
  return <TitleBar className="orch-cli__titlebar" title={title} icon={icon} />;
}

/** The box an empty CliLite opens with, as Claude Code's welcome box: its name, the shortcuts hint and the folder. */
export function CliWelcome({ cwd }: { readonly cwd: string | null | undefined }) {
  return (
    <div className="orch-cli__welcome" data-testid="cli-welcome">
      <div>
        Welcome to <b>CliLite</b>!
      </div>
      <div className="orch-cli__welcome-dim">/ for commands, @ for files, Alt+V to paste an image</div>
      <div className="orch-cli__welcome-dim">cwd: {cwd ?? ""}</div>
    </div>
  );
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

/** The fewest seconds between two status line runs, whatever the setting says. */
const STATUS_MIN_REFRESH_S = 5;

/**
 * The login's own status line for the chat (M.ORCH-T5514): ChatHost runs its statusLine command, as Claude Code does, when
 * the chat opens, whenever `refreshKey` changes (a turn ended, the model or mode changed) and every refreshInterval seconds.
 * A hidden window runs none and catches up when shown. Undefined until the first answer; null when the login has no
 * statusLine command or it printed nothing.
 */
export function useStatusLine(chatId: string, refreshKey: string): string | null | undefined {
  const [text, setText] = useState<string | null | undefined>(undefined);
  useEffect(() => {
    let live = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    // A hidden or minimised window runs nothing (a status command is a process each time); it catches up when shown.
    let missed = false;
    const run = () => {
      if (document.hidden) {
        missed = true;
        return;
      }
      missed = false;
      chatClient(chatId)
        .statusLine(chatId)
        .then((line) => {
          if (!live) return;
          setText(line.text);
          if (line.refreshSeconds !== null)
            timer = setTimeout(run, Math.max(STATUS_MIN_REFRESH_S, line.refreshSeconds) * 1000);
        })
        .catch(() => {
          if (live) setText(null);
        });
    };
    const shown = () => {
      if (!document.hidden && missed) run();
    };
    document.addEventListener("visibilitychange", shown);
    run();
    return () => {
      live = false;
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", shown);
    };
  }, [chatId, refreshKey]);
  return text;
}

/**
 * The status line under the box, as Claude Code's: the login's own statusLine output when it has one (ANSI colours kept),
 * else the model and the repo; the mode ("⏸ plan mode on (shift+tab to cycle)") under it.
 */
export function CliStatusLine({
  chatId,
  model,
  cwd,
  mode,
  refreshKey,
}: {
  readonly chatId: string;
  readonly model: string | null;
  readonly cwd: string | null | undefined;
  readonly mode: string | null;
  readonly refreshKey: string;
}) {
  const own = useStatusLine(chatId, `${refreshKey}|${model ?? ""}|${mode ?? ""}`);
  const label = modelLabel(model);
  const modeText = modeLabel(mode);
  return (
    <div className="orch-cli__status" data-testid="chat-footer-bar">
      {own ? (
        <pre className="orch-cli__statusline">
          <AnsiOutput text={own} />
        </pre>
      ) : (
        <div>
          {label && <span className="orch-cli__model">{label}</span>}
          {label && <span className="orch-cli__sep"> │ </span>}
          <span>{repoTitle(cwd)}</span>
        </div>
      )}
      <div className={`orch-cli__mode${mode === "plan" ? " orch-cli__mode--plan" : ""}`}>
        {modeText || "? for shortcuts"}
      </div>
    </div>
  );
}

/**
 * Runs a command the window handles itself (/model, /plan, /exit): switches through ChatHost's setModel/setMode. Answers the line
 * to show in the transcript's place (as Claude Code prints its "⎿" result line), or throws with why it couldn't.
 */
export async function runCliCommand(chatId: string, command: CliCommand, model: string | null, mode: string | null): Promise<string> {
  const client = chatClient(chatId);
  if (command.kind === "exit") {
    await client.close(chatId);
    window.close();
    return "Goodbye!";
  }
  if (command.kind === "plan") {
    const next = command.on ? "plan" : "default";
    const changed = await pickMode(client, chatId, mode, next, () => Promise.resolve(true));
    return changed ? (command.on ? "Plan mode on" : "Plan mode off") : command.on ? "Already in plan mode" : "Not in plan mode";
  }
  if (command.kind === "shell") throw new Error("A ! command runs in the composer (bash mode), not here.");
  if (command.model === null) {
    const models = await client.models(chatId);
    const list = models.map((m) => m.value).join(", ");
    return `Model: ${modelLabel(model) || "default"}. Switch with /model <name>${list ? ` (${list})` : ""}`;
  }
  const changed = await pickModel(client, chatId, model, command.model);
  return changed ? `Set model to ${modelLabel(command.model)}` : `Already on ${modelLabel(command.model)}`;
}
