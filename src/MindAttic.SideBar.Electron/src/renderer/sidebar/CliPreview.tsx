import { useEffect, useState } from "react";
import { host } from "../host";
import { everyPoll } from "../shared/poll";
import { hoveredCli, PEEK_DELAY_MS, setHoveredCli, useHoveredCli } from "./hoverPreview";
import { doingBySession, ticketChipText, ticketsByTab } from "./cliActivity";
import { findableClis } from "./finder";
import { useWaitedMs, waitLabel } from "./waitClock";

/** The preview's header (M.ORCH-T5130): the CLI, its person, how long it has waited and its ticket. */
function PreviewHeader({ tabId }: { readonly tabId: string }) {
  const machines = host.useHostState("sidebar")?.machines;
  const notices = host.useHostState("notifications")?.toasts;
  const waited = useWaitedMs(tabId);
  const cli = findableClis(machines).find((each) => each.tabId === tabId);
  if (!cli) return null;
  const ticket = ticketsByTab((notices ?? []).map((toast) => toast.row)).get(tabId);
  return (
    <div className="orch-preview__head">
      <span className="orch-preview__title">{cli.title}</span>
      <span className="orch-preview__person">{cli.person}</span>
      {waited !== undefined && <span className="orch-wait">waiting {waitLabel(waited)}</span>}
      {ticket && <span className="orch-preview__ticket">{ticketChipText(ticket)}</span>}
    </div>
  );
}

/**
 * The hover preview (M.ORCH-T5127, the Legion panel's sixth pick): at the sidebar's foot, the last screen lines of the CLI the
 * pointer rests on in the tree, or the one Find highlights, read once from its CliHost (cmd.cli.peek) after a short rest. It
 * draws nothing while no CLI is hovered.
 */
export function CliPreview() {
  const tabId = useHoveredCli();
  const peek = host.useHostCall("cmd.cli.peek");
  const activity = host.useHostState("activity")?.rows;
  const machines = host.useHostState("sidebar")?.machines;
  const live = (machines ?? []).some((machine) =>
    machine.logins.some((login) => login.clis.some((cli) => cli.tabId === tabId)),
  );
  const [shown, setShown] = useState<{ readonly tabId: string; readonly lines: readonly string[] } | undefined>(
    undefined,
  );

  useEffect(() => {
    if (tabId === undefined) return;
    let current = true;
    let reading = false;
    const read = () => {
      // Not while the sidebar is away, and one read at a time (review fix, M.ORCH-T5130).
      if (reading || document.hidden) return;
      reading = true;
      void peek
        .call({ tabId })
        .then((lines) => {
          if (current && Array.isArray(lines)) setShown({ tabId, lines });
        })
        .catch(() => undefined)
        .finally(() => {
          reading = false;
        });
    };
    // The window going away leaves no mouseleave: let go of the preview, so it stops reading.
    const away = () => {
      if (hoveredCli() === tabId) setHoveredCli(undefined);
    };
    globalThis.addEventListener("blur", away);
    // Read after a short rest, then again at each poll while the pointer stays (M.ORCH-T5130).
    let stop: (() => void) | undefined;
    const timer = setTimeout(() => {
      read();
      stop = everyPoll(read);
    }, PEEK_DELAY_MS);
    return () => {
      current = false;
      clearTimeout(timer);
      stop?.();
      globalThis.removeEventListener("blur", away);
      // A later hover of the same CLI starts blank rather than showing its old screen.
      setShown(undefined);
    };
    // peek is a stable host call; only the hovered CLI starts a read.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tabId]);

  // A CLI that has gone (stopped while its row was hovered) shows no preview (review fix, M.ORCH-T5129).
  if (tabId === undefined || shown?.tabId !== tabId || !live) return null;
  return (
    <section className="orch-preview" aria-label="The hovered CLI's last lines" aria-live="polite">
      <PreviewHeader tabId={tabId} />
      {doing(activity, tabId)}
      {shown.lines.length === 0 ? (
        <div className="orch-preview__empty">Nothing on its screen yet</div>
      ) : (
        <pre className="orch-preview__lines">{shown.lines.join("\n")}</pre>
      )}
    </section>
  );
}

/** What the hovered CLI is doing (M.ORCH-T5129), over its lines, when the live activity names it. */
function doing(rows: readonly { readonly sessionId: string; readonly summary: string }[] | undefined, tabId: string) {
  const summary = doingBySession(rows ?? []).get(tabId);
  return summary ? <div className="orch-preview__doing">{summary}</div> : null;
}
