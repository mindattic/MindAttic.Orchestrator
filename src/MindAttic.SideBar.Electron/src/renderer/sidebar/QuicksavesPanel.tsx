import { confirm, ContextMenu, toast, type MenuItem } from "@mindattic/electron-react";
import type { ResultOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import { useEffect, useMemo, useState } from "react";
import { isApiKey, loginProblem, type LoginCard } from "../dialogs/newCli";
import { host } from "../host";
import { agoLabel } from "./cliActivity";
import "./quicksaves.css";

export type QuicksaveHandoff = ResultOf<typeof contract, "cmd.sessions.quicksaves">[number];

/** How often the list is read again while the sidebar is up. */
const REFRESH_MS = 30_000;

/** A handoff's heading: its alias and code, or its code alone, as /quicksaves heads its blocks. */
export const handoffLabel = (handoff: QuicksaveHandoff): string =>
  handoff.alias ? `${handoff.alias} · ${handoff.code}` : handoff.code;

/** The cmd.cli.new that resumes `handoff` on `login`: a terminal Claude CLI in its repo running /quickload. */
export const quickloadParams = (handoff: QuicksaveHandoff, login: string) => ({
  login,
  repo: handoff.repoPath,
  openWindow: true,
  prompt: `/quickload ${handoff.code}`,
  kind: "terminal" as const,
});

/** Delete: asks once, then retires the handoff (the runner's consume), which the list's next read drops. */
export const deleteItem = (handoff: QuicksaveHandoff, remove: () => void): MenuItem => ({
  id: "quicksave.delete",
  label: "Delete",
  toolTip: `Retire ${handoff.code}: it leaves this list, /quicksaves and /quickload (filed under the registry's consumed folder, not destroyed)`,
  onSelect: remove,
});

/** Open in CLI as: every person's login (the API key is not offered), one that can't start a CLI greyed. */
export function openAsItems(handoff: QuicksaveHandoff, logins: readonly LoginCard[], open: (login: string) => void): MenuItem[] {
  return [
    {
      id: "quicksave.openAs",
      type: "submenu" as const,
      label: "Open in CLI as",
      toolTip: `Start a CLI in ${handoff.repo} on the login picked and run /quickload ${handoff.code} in it`,
      submenu: logins.filter((login) => !isApiKey(login.email)).map((login) => {
        const why = loginProblem(login);
        return {
          id: `quicksave.openAs.${login.email}`,
          label: login.displayName,
          enabled: why === undefined,
          toolTip: why ?? login.email,
          onSelect: () => {
            open(login.email);
          },
        };
      }),
    },
  ];
}

/** Dispatched on window after a Delete so the list is read again at once. */
const CHANGED = "orch:quicksaves-changed";

/**
 * The sidebar's Quicksaves (M.ORCH-T5385, M.ORCH-T5419): the newest pending /quicksave handoffs on this machine, as /quicksaves
 * lists them, read again every REFRESH_MS. They are the rows of the sidebar tree's Quicksaves pane, a pane like Users and
 * Resources, so its header, chevron and remembered fold are theirs; none pending, no pane.
 */
export function useQuicksaves(): readonly QuicksaveHandoff[] {
  const list = host.useHostCall("cmd.sessions.quicksaves");
  const [handoffs, setHandoffs] = useState<readonly QuicksaveHandoff[]>([]);

  useEffect(() => {
    let live = true;
    const read = () => {
      void list.call({}).then((rows) => {
        if (live && rows) setHandoffs(rows);
      });
    };
    read();
    const timer = setInterval(read, REFRESH_MS);
    window.addEventListener(CHANGED, read);
    return () => {
      live = false;
      clearInterval(timer);
      window.removeEventListener(CHANGED, read);
    };
    // Read on mount, on the timer and after a Delete; the call's own state changing doesn't.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return handoffs;
}

/** Handoff codes whose start hasn't answered yet: a second pick of one is ignored. */
const pending = new Set<string>();

/**
 * One handoff's row: its alias or code, repo and age, its description in the tooltip. Right-click: Open in CLI as, which starts
 * a CLI on the login picked in that handoff's repo and runs /quickload on it, and Delete.
 */
export function QuicksaveRow({ handoff }: { readonly handoff: QuicksaveHandoff }) {
  const start = host.useHostCall("cmd.cli.new");
  const retire = host.useHostCall("cmd.sessions.deleteQuicksave");
  const logins = host.useHostState("logins")?.logins ?? [];
  // The age is as of this read of the list, which hands every row a fresh handoff each REFRESH_MS.
  // eslint-disable-next-line react-hooks/exhaustive-deps, react-hooks/purity
  const readAt = useMemo(() => Date.now(), [handoff]);

  const open = (login: string) => {
    if (pending.has(handoff.code)) return;
    pending.add(handoff.code);
    void start
      .call(quickloadParams(handoff, login))
      .then((ok) => {
        if (ok !== true)
          toast({ kind: "warning", title: "Not started", message: `${handoff.repo} didn't open on ${login}; the log says why.` });
      })
      .catch((error: unknown) => {
        toast({ kind: "error", title: "Not started", message: error instanceof Error ? error.message : String(error) });
      })
      .finally(() => pending.delete(handoff.code));
  };

  const remove = async () => {
    const ok = await confirm({
      title: "Delete quicksave?",
      message: `Delete ${handoffLabel(handoff)} (${handoff.repo})? It leaves this list, /quicksaves and /quickload. It is filed under the registry's consumed folder, not destroyed.`,
      confirmLabel: "Delete",
    });
    if (!ok) return;
    // The call never throws: false is "not pending", undefined a failed call (bughunt M.ORCH-T5465).
    const retired = await retire.call({ code: handoff.code });
    if (retired !== true)
      toast({ kind: "error", title: "Not deleted", message: retire.error?.message ?? "It is no longer pending." });
    window.dispatchEvent(new Event(CHANGED));
  };

  return (
    <ContextMenu
      native
      className="orch-quicksaves__item"
      items={[
        ...openAsItems(handoff, logins, open),
        deleteItem(handoff, () => {
          void remove();
        }),
      ]}
      label={handoffLabel(handoff)}
      title={`${handoff.description}\nRight-click: Open in CLI as, Delete`}
    >
      <span className="orch-quicksaves__label">{handoffLabel(handoff)}</span>
      <span className="orch-quicksaves__repo">{handoff.repo}</span>
      <span className="orch-quicksaves__ago">{agoLabel(handoff.updatedAt, readAt)}</span>
    </ContextMenu>
  );
}