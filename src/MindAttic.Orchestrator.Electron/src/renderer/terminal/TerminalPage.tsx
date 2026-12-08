import { Badge, Button, confirm, type BadgeKind } from "@mindattic/electron-react";
import { Terminal, TerminalSession, type TerminalHandle, type TerminalSize } from "@mindattic/electron-react/rich";
import { useCallback, useEffect, useRef, useState } from "react";
import { TermCloseCode, type TermHostText } from "../../shared/termWire";
import { TermConnection, type TermState } from "./termConnection";
import {
  copyChord,
  isKeptChord,
  isShiftInsert,
  pastedLineCount,
  pasteNeedsConfirm,
  pastePayload,
  TERMINAL_FONT_PX,
  TERMINAL_SCROLLBACK,
} from "./termRules";
import "./terminal.css";

export interface TerminalPageProps {
  /** The TermHost session: the tab's id in the tabs slice. */
  readonly sessionId: string;
  readonly title: string;
}

/**
 * A TermHost CLI in xterm (M.ORCH-T3729), over UiHost's /term socket relayed by Main: the replay then live output,
 * typing, paste (bracketed when the CLI asks, confirmed when several lines would each press Enter), Ctrl+C and Ctrl+X
 * over a selection, the host's size while another viewer owns it, and attaching again whenever the socket drops.
 */
export function TerminalPage({ sessionId, title }: TerminalPageProps) {
  const terminal = useRef<TerminalHandle>(null);
  const frame = useRef<HTMLDivElement>(null);
  const connection = useRef<TermConnection | undefined>(undefined);
  const owned = useRef(true);
  const [state, setState] = useState<TermState>({ kind: "connecting", attempt: 0 });
  const session = useRef<TerminalSession | undefined>(undefined);

  useEffect(() => {
    const size = terminal.current?.size;
    const onHostText = (message: TermHostText) => {
      if (message.type !== "resize" || message.owned === undefined) return;
      owned.current = message.owned;
      if (!message.owned) {
        terminal.current?.xterm?.resize(message.cols, message.rows);
        return;
      }
      const own = terminal.current?.size;
      if (own && own.cols > 0) live.sendResize(own.cols, own.rows);
    };
    const output = new TerminalSession({
      write: (data) => {
        terminal.current?.write(data);
      },
      sendInput: (data) => (live.sendInput(data) ? Promise.resolve() : Promise.reject(new Error("offline"))),
      sendResize: () => Promise.resolve(),
    });
    const live = new TermConnection(sessionId, size && size.cols > 0 ? size : { cols: 120, rows: 30 }, {
      output: (text) => {
        output.output(text);
      },
      attached: () => {
        owned.current = true;
        terminal.current?.reset();
      },
      hostText: onHostText,
      state: (next) => {
        setState(next);
        output.setOnline(next.kind === "open");
      },
    });
    connection.current = live;
    session.current = output;
    return () => {
      live.close();
      output.dispose();
      connection.current = undefined;
      session.current = undefined;
    };
  }, [sessionId]);

  const onSizeChange = useCallback((size: TerminalSize) => {
    if (owned.current && size.cols > 0 && size.rows > 0) connection.current?.sendResize(size.cols, size.rows);
  }, []);

  const paste = useCallback(async (text: string) => {
    if (!text) return;
    const bracketed = terminal.current?.xterm?.modes.bracketedPasteMode ?? false;
    if (pasteNeedsConfirm(text, bracketed)) {
      const ok = await confirm({
        title: "Paste several lines?",
        message: `This CLI hasn't turned on bracketed paste, so each of the ${String(pastedLineCount(text))} lines is sent with its own Enter.`,
        confirmLabel: "Paste",
      });
      if (!ok) return;
    }
    session.current?.input(pastePayload(text, bracketed));
    terminal.current?.focus();
  }, []);

  useEffect(() => {
    const element = frame.current;
    if (!element) return;
    let swallowRepeats = false;
    const onKeyDown = (event: KeyboardEvent) => {
      if (isKeptChord(event)) {
        event.stopPropagation();
        element.parentElement?.dispatchEvent(new KeyboardEvent("keydown", event));
        return;
      }
      const chord = copyChord(event);
      if (!chord) {
        swallowRepeats = false;
        if (isShiftInsert(event)) {
          event.preventDefault();
          event.stopPropagation();
          void navigator.clipboard.readText().then(paste, () => undefined);
        }
        return;
      }
      if (event.repeat && swallowRepeats) {
        event.preventDefault();
        event.stopPropagation();
        return;
      }
      const xterm = terminal.current?.xterm;
      swallowRepeats = !!xterm?.hasSelection();
      if (chord === "cut" && xterm?.hasSelection()) {
        void navigator.clipboard.writeText(xterm.getSelection()).catch(() => undefined);
        xterm.clearSelection();
        event.preventDefault();
        event.stopPropagation();
      }
    };
    const onPaste = (event: ClipboardEvent) => {
      event.preventDefault();
      event.stopPropagation();
      void paste(event.clipboardData?.getData("text/plain") ?? "");
    };
    element.addEventListener("keydown", onKeyDown, true);
    element.addEventListener("paste", onPaste, true);
    return () => {
      element.removeEventListener("keydown", onKeyDown, true);
      element.removeEventListener("paste", onPaste, true);
    };
  }, [paste]);

  const status = describe(state);
  return (
    <div className="orch-terminal-page">
      {status && (
        <div className="orch-terminal-page__status" role="status">
          <Badge kind={status.kind}>{status.text}</Badge>
          {(state.kind === "exited" || state.kind === "waiting") && (
            <Button
              size="sm"
              onClick={() => {
                connection.current?.reconnect();
              }}
            >
              Reconnect
            </Button>
          )}
        </div>
      )}
      <div ref={frame} className="orch-terminal-page__screen">
        <Terminal
          className="orch-terminal"
          handle={terminal}
          label={title}
          fontSize={TERMINAL_FONT_PX}
          scrollback={TERMINAL_SCROLLBACK}
          onInput={(data) => {
            session.current?.input(data);
          }}
          onSizeChange={onSizeChange}
        />
      </div>
    </div>
  );
}

function describe(state: TermState): { kind: BadgeKind; text: string } | undefined {
  switch (state.kind) {
    case "open":
      return undefined;
    case "connecting":
      return { kind: "busy", text: state.attempt === 0 ? "Connecting..." : "Reconnecting..." };
    case "waiting":
      return state.retryMs < 0
        ? { kind: "bad", text: `Disconnected (${String(state.code)})${state.reason ? `: ${state.reason}` : ""}` }
        : {
            kind: "warn",
            text: `${waitingText(state.code)} Trying again in ${String(Math.round(state.retryMs / 1000) || 1)}s.`,
          };
    case "exited":
      return { kind: "idle", text: `The CLI exited with code ${String(state.code)}.` };
    case "unavailable":
      return { kind: "bad", text: "Terminals open in the desktop app." };
  }
}

function waitingText(code: number): string {
  switch (code) {
    case TermCloseCode.notFound:
      return "No running host serves this CLI.";
    case TermCloseCode.backendDown:
      return "The backend isn't running yet.";
    default:
      return "The terminal's connection dropped.";
  }
}
