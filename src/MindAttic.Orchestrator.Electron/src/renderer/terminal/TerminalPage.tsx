import { Badge, Button, confirm, toast, usePlatform, type BadgeKind } from "@mindattic/electron-react";
import { Terminal, TerminalSession, type TerminalHandle, type TerminalSize } from "@mindattic/electron-react/rich";
import { useCallback, useEffect, useRef, useState } from "react";
import { routePath } from "../../shared/deeplink";
import { host } from "../host";
import { registerShownTerminal } from "../shell/shownTerminal";
import { TermCloseCode, type TermHostText } from "../../shared/termWire";
import { dialogOpen, focusedKind, shouldPinFocus } from "./focus";
import { TermConnection, type TermState } from "./termConnection";
import {
  copyChord,
  droppedPathsText,
  isKeptChord,
  isShiftInsert,
  pastedLineCount,
  pasteNeedsConfirm,
  pastePayload,
  TERMINAL_FONT_PX,
  TERMINAL_SCROLLBACK,
} from "./termRules";
import { chartHeightFor } from "./usageChart";
import { UsageStrip } from "./UsageStrip";
import "./terminal.css";

export interface TerminalPageProps {
  /** The TermHost session: the tab's id in the tabs slice. */
  readonly sessionId: string;
  readonly title: string;
  /** The login the CLI runs on: its usage line shows over the terminal. */
  readonly login: string;
}

/** What Restart session does (cmd.tab.restart, M.ORCH-T4045). */
const RESTART_TIP = "Restart this CLI on the same login, resuming the same session at its next idle point";

/**
 * A TermHost CLI in xterm (M.ORCH-T3729), over UiHost's /term socket relayed by Main: the replay then live output,
 * typing, paste (bracketed when the CLI asks, confirmed when several lines would each press Enter), Ctrl+C and Ctrl+X
 * over a selection, the host's size while another viewer owns it, and attaching again whenever the socket drops.
 * Dropped files type their paths, and the CLI can open in its own window attached to the same session (M.ORCH-T4040).
 * Its login's usage line sits over it, sized with the page, and it takes the keyboard back by WPF's rules (M.ORCH-T3730).
 */
export function TerminalPage({ sessionId, title, login }: TerminalPageProps) {
  const page = useRef<HTMLDivElement>(null);
  const [chartHeight, setChartHeight] = useState(0);
  const restart = host.useHostCall("cmd.tab.restart");
  const restartSession = async () => {
    const ok = await confirm({
      title: "Restart session?",
      message: `Restart ${title}? It ends at its next idle point and resumes the same session on the same login.`,
      confirmLabel: "Restart",
    });
    if (!ok) return;
    const asked = await restart.call({ tabId: sessionId });
    if (asked === false) toast({ kind: "warning", title: "Not restarted", message: `${title} couldn't be restarted; the log says why.` });
  };
  const terminal = useRef<TerminalHandle>(null);
  const frame = useRef<HTMLDivElement>(null);
  const connection = useRef<TermConnection | undefined>(undefined);
  const owned = useRef(true);
  const [state, setState] = useState<TermState>({ kind: "connecting", attempt: 0 });
  const session = useRef<TerminalSession | undefined>(undefined);
  const shell = usePlatform();

  const pinFocus = useCallback((onlyIfLost = false) => {
    const screen = frame.current;
    if (!screen) return;
    const context = {
      windowFocused: document.hasFocus(),
      dialogOpen: dialogOpen(document),
      terminalVisible: screen.offsetParent !== null && screen.clientHeight > 0,
      focused: focusedKind(document.activeElement, screen),
    };
    if (shouldPinFocus(context, onlyIfLost)) terminal.current?.focus();
  }, []);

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
        pinFocus();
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
  }, [sessionId, pinFocus]);

  useEffect(() => {
    const element = page.current;
    if (!element) return;
    const resized = new ResizeObserver(() => {
      setChartHeight(chartHeightFor(element.clientHeight));
    });
    resized.observe(element);
    const shown = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting)) pinFocus();
    });
    shown.observe(element);
    const onWindowFocus = () => {
      pinFocus();
    };
    const onFocusOut = () => {
      setTimeout(() => {
        pinFocus(true);
      }, 0);
    };
    window.addEventListener("focus", onWindowFocus);
    document.addEventListener("focusout", onFocusOut);
    return () => {
      resized.disconnect();
      shown.disconnect();
      window.removeEventListener("focus", onWindowFocus);
      document.removeEventListener("focusout", onFocusOut);
    };
  }, [pinFocus]);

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

  useEffect(
    () =>
      registerShownTerminal({
        input: (data) => session.current?.input(data),
        bracketed: () => terminal.current?.xterm?.modes.bracketedPasteMode ?? false,
      }),
    [],
  );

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
    const onDragOver = (event: DragEvent) => {
      if (!event.dataTransfer?.types.includes("Files")) return;
      event.preventDefault();
      event.dataTransfer.dropEffect = shell.pathForFile ? "copy" : "none";
    };
    const onDrop = (event: DragEvent) => {
      const files = event.dataTransfer?.files;
      if (!files?.length) return;
      event.preventDefault();
      event.stopPropagation();
      if (!shell.pathForFile) return;
      void paste(droppedPathsText(Array.from(files, (file) => shell.pathForFile?.(file))));
    };
    element.addEventListener("keydown", onKeyDown, true);
    element.addEventListener("paste", onPaste, true);
    element.addEventListener("dragover", onDragOver, true);
    element.addEventListener("drop", onDrop, true);
    return () => {
      element.removeEventListener("keydown", onKeyDown, true);
      element.removeEventListener("paste", onPaste, true);
      element.removeEventListener("dragover", onDragOver, true);
      element.removeEventListener("drop", onDrop, true);
    };
  }, [paste, shell]);

  const status = describe(state);
  return (
    <div ref={page} className="orch-terminal-page">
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
      <div className="orch-terminal-page__bar">
        <Button size="sm" disabled={restart.loading} title={RESTART_TIP} onClick={() => void restartSession()}>
          Restart session
        </Button>
        {shell.capabilities.secondaryWindows && (
          <Button
            size="sm"
            title="Open this CLI in its own window, attached to the same session"
            onClick={() => {
              void shell.openWindow?.(routePath({ kind: "cli", tabId: sessionId })).catch(() => undefined);
            }}
          >
            Open in own window
          </Button>
        )}
      </div>
      <UsageStrip login={login} height={chartHeight} />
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
