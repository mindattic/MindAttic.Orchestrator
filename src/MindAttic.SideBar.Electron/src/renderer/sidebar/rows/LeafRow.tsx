import { useEffect } from "react";
import {
  Badge,
  ContextMenu,
  confirm,
  prompt,
  toast,
  type ContextMenuProps,
  type MenuItem,
} from "@mindattic/electron-react";
import type { KeyboardEvent, MouseEvent, PointerEvent, ReactNode } from "react";
import { pointAtCli, renameCli, renameToRepoItem } from "../../app/keymap";
import { host } from "../../host";
import { tabStatusKind, tabStatusOf } from "../../theme/variants";
import {
  CHART_ROWS,
  focusesWindow,
  peerCliParams,
  treeRowHeight,
  windowShownOf,
  type Elbow,
  type SidebarLogin,
  type SidebarCli,
  type SidebarMachine,
  type SidebarRow,
} from "../sidebarNodes";
import { withAsking, withHeld } from "../../tabs/tabStrip";
import { PresenceMarks } from "./PresenceMarks";
import { CliStateMarks } from "./CliStateMarks";
import { useFocusMode } from "../focusMode";
import { hoveredCli, setHoveredCli } from "../hoverPreview";
import { setCliColour, snooze, SNOOZE_LENGTHS, togglePin, useCliPrefs, useIsSnoozed, withPins } from "../cliPrefs";
import { cardOf, LOGIN_SWATCHES } from "../loginCards";
import { useWaitedMs, waitLabel } from "../waitClock";
import { allocateAction, allocateOf } from "../../pacing/pacing";
import { providerChoices } from "../../app/providers";
import { OPEN_PROJECT_PROVIDER } from "../../dialogs/openProject";
import { runningClis } from "../layouts";
import { carryOut } from "../../app/hostInstruction";
import { doingBySession, ticketChipText, ticketsByTab } from "../cliActivity";
import { useIsStuck } from "../stuckWatch";
import { UsageStrip } from "../../terminal/UsageStrip";
import { handOffTargets, rankedHandOffs, tabDropPlan } from "../../tabs/drops";
import { useRunDrop } from "../../tabs/useDrops";
import { isApiKey, isLite } from "../../dialogs/newCli";
import { orchestratorNative } from "../../native";

/** The spine connector WPF draws left of each login's child: a tee, or the last child's "L". */
function Connector({ elbow }: { readonly elbow: Elbow }) {
  if (elbow === "none") return null;
  return <span className={`orch-elbow orch-elbow--${elbow}`} data-elbow={elbow} aria-hidden />;
}

/** A login's cutoff chart under its name (M.ORCH-T5396), as the terminal's usage strip draws it: its 5-hour window, or its week
 * for an Ultra login, over CHART_ROWS rows from the login's left edge. */
function LoginChart({ login, first }: { readonly login: SidebarLogin; readonly first: boolean }) {
  const logins = host.useHostState("logins");
  const { dense } = useCliPrefs();
  const weeklyOnly = cardOf(logins, login.email)?.weeklyPace.noFiveHourWindow === true;
  return (
    <span className="orch-sidebar-row orch-login-chart">
      {first && (
        <UsageStrip
          login={login.email}
          height={treeRowHeight(dense) * CHART_ROWS - 4}
          weeklyOnly={weeklyOnly}
          labelsOutside
          className="orch-login-chart__strip"
        />
      )}
    </span>
  );
}

function Leaf({
  elbow,
  icon,
  label,
  className,
  title,
  trailing,
  menu,
  menuLabel,
  previewTab,
  renameTab,
}: {
  readonly elbow: Elbow;
  readonly icon: ReactNode;
  readonly label: ReactNode;
  readonly className?: string;
  readonly title?: string;
  readonly trailing?: ReactNode;
  /** A right-click menu over this row (e.g. Rename), its own twin of LoginCard's ContextMenu. */
  readonly menu?: ContextMenuProps["items"];
  readonly menuLabel?: string;
  /** This machine's terminal CLI whose last lines show at the sidebar's foot while the pointer rests here (M.ORCH-T5127). */
  readonly previewTab?: string;
  /** The CLI this row's Rename... names: F2 renames it while the pointer is over the row (M.ORCH-T5405). */
  readonly renameTab?: string;
}) {
  const rowClassName = ["orch-sidebar-row", "orch-sidebar-leaf", className].filter(Boolean).join(" ");
  // A row that goes while hovered (its CLI stopped, the list re-sorted) gets no mouseleave: let go of its preview then too.
  useEffect(
    () => () => {
      if (previewTab !== undefined && hoveredCli() === previewTab) setHoveredCli(undefined);
      if (renameTab !== undefined) pointAtCli(undefined, renameTab);
    },
    [previewTab, renameTab],
  );
  const inner = (
    <>
      <Connector elbow={elbow} />
      <span className="orch-sidebar-leaf__icon">{icon}</span>
      <span className="orch-sidebar-row__label">{label}</span>
      {trailing}
    </>
  );
  const content =
    previewTab === undefined && renameTab === undefined ? (
      inner
    ) : (
      <span
        className="orch-sidebar-leaf__hover"
        // F2 on the tree renames the CLI under the keyboard (M.ORCH-T5247): this names it.
        data-cli-tab={renameTab ?? previewTab}
        onMouseOver={() => {
          if (previewTab !== undefined) setHoveredCli(previewTab);
          if (renameTab !== undefined) pointAtCli(renameTab);
        }}
        onMouseLeave={() => {
          // Only its own preview: a Find highlight shown meanwhile stays (review fix, M.ORCH-T5129).
          if (previewTab !== undefined && hoveredCli() === previewTab) setHoveredCli(undefined);
          if (renameTab !== undefined) pointAtCli(undefined, renameTab);
        }}
      >
        {inner}
      </span>
    );
  if (menu)
    return (
      // The OS menu, at the pointer (M.ORCH-T5138): the kit's own menu anchors inside the tree's transformed rows and lands
      // under the row instead.
      <ContextMenu native className={rowClassName} items={menu} label={menuLabel} title={title}>
        {content}
      </ContextMenu>
    );
  return (
    <span className={rowClassName} title={title}>
      {content}
    </span>
  );
}

/** Another machine's CLI Stop, as WPF's mesh CLI row: ends it there through its gateway after a confirm. */
function PeerStop({ machine, cli }: { readonly machine: SidebarMachine; readonly cli: SidebarCli }) {
  const stop = host.useHostCall("cmd.mesh.stopOnPeer");
  const onClick = async (event: MouseEvent) => {
    event.stopPropagation();
    const ok = await confirm({
      title: "Stop CLI",
      message: `Stop ${cli.title} on ${machine.name}?`,
      confirmLabel: "Stop",
    });
    if (ok) await stop.call(peerCliParams(machine, cli));
  };
  return (
    <button
      type="button"
      className="orch-sidebar-leaf__action"
      title={`Stop ${cli.title} on ${machine.name}`}
      aria-label={`Stop ${cli.title} on ${machine.name}`}
      disabled={stop.loading}
      onClick={(event) => void onClick(event)}
    >
      {"\u2715"}
    </button>
  );
}

/** A terminal CLI's window mark (M.ORCH-T4984): filled while its own window is open, hollow while it runs headless. */
function WindowMark({ shown, title }: { readonly shown: boolean; readonly title: string }) {
  return (
    <span
      className={shown ? "orch-sidebar-leaf__window orch-sidebar-leaf__window--shown" : "orch-sidebar-leaf__window"}
      data-window={shown ? "shown" : "hidden"}
      title={
        shown
          ? `${title}'s window is open; right-click the row to bring it forward`
          : `${title} runs without a window; right-click the row to show it`
      }
      aria-label={shown ? "Window open" : "No window"}
    >
      {shown ? "\u25A3" : "\u25A1"}
    </span>
  );
}

/**
 * This machine's terminal CLI's menu (M.ORCH-T4984): Bring window forward (cmd.cli.focus) and Hide window while its window is
 * open, else Show window (cmd.cli.visible), Rename and Stop (cmd.tab.close, after a confirm). A click on the row opens its
 * Virtual CLI here (M.ORCH-T5103); the CLI's keyboard stays its own window's.
 */
/** Stop for this machine's CLI (cmd.tab.close after a confirm): the row's × and its menu's Stop (M.ORCH-T5116). */
/** How long, after a CLI is stopped, its toast offers Reopen (M.ORCH-T5129). */
const UNDO_CLOSE_MS = 60_000;

function useStopCli(cli: SidebarCli): () => Promise<void> {
  const close = host.useHostCall("cmd.tab.close");
  const open = host.useHostCall("cmd.project.open");
  const machines = host.useHostState("sidebar")?.machines;
  const tabs = host.useHostState("tabs");
  return async () => {
    const ok = await confirm({
      title: "Stop CLI",
      message: `Stop ${cli.title}? Its CLI ends and its window closes.`,
      confirmLabel: "Stop",
    });
    if (!ok) return;
    // Whose it was and its repo, taken before it goes, so Reopen can start it again (undo close, M.ORCH-T5129).
    const was = runningClis(machines, tabs).find((each) => each.tabId === cli.tabId);
    // Only true is stopped (bughunt M.ORCH-T5465): a failed call resolves undefined, and Reopen would start a second CLI.
    if ((await close.call({ tabId: cli.tabId })) !== true) {
      toast({ kind: "warning", title: "Not stopped", message: `${cli.title} couldn't be stopped; the log says why.` });
      return;
    }
    if (!was) return;
    toast({
      kind: "info",
      title: "CLI stopped",
      message: `${cli.title} stopped.`,
      duration: UNDO_CLOSE_MS,
      actions: [
        {
          label: "Reopen",
          onClick: () => {
            void open
              .call({ login: was.login, repo: was.repo, kind: providerChoices()?.default ?? OPEN_PROJECT_PROVIDER })
              .then((started) => {
                if (started === false)
                  toast({
                    kind: "warning",
                    title: "Not reopened",
                    message: `${was.repo} didn't start again; the log says why.`,
                  });
              });
          },
        },
      ],
    });
  };
}

/** This machine's chat CLI's × (M.ORCH-T5135): every CLI row can be closed, not only the terminal ones. */
function ChatStop({ cli }: { readonly cli: SidebarCli }) {
  const stop = useStopCli(cli);
  return <StopButton cli={cli} stop={stop} />;
}

/** A CLI row's ×: asks to stop the CLI. Its press never reaches the row, so it doesn't also bring the window forward. */
function StopButton({ cli, stop }: { readonly cli: SidebarCli; readonly stop: () => Promise<void> }) {
  const hold = (event: MouseEvent | PointerEvent | KeyboardEvent) => {
    event.stopPropagation();
  };
  return (
    <button
      type="button"
      className="orch-sidebar-leaf__stop"
      title={`Stop ${cli.title}`}
      aria-label={`Stop ${cli.title}`}
      onMouseDown={hold}
      onPointerDown={hold}
      onKeyDown={hold}
      onClick={(event) => {
        event.stopPropagation();
        void stop();
      }}
    >
      {"×"}
    </button>
  );
}

/** A quick reply (M.ORCH-T5129): asks for one line and types it into the CLI with Enter, at once. */
function useReply(cli: SidebarCli): () => Promise<void> {
  const reply = host.useHostCall("cmd.cli.reply");
  return async () => {
    const text = await prompt({
      title: `Reply to ${cli.title}`,
      label: cli.status === "asking" && cli.askingText ? cli.askingText : "Reply",
      confirmLabel: "Send",
    });
    if (text === null || text.trim() === "") return;
    if ((await reply.call({ tabId: cli.tabId, text })) !== true)
      toast({
        kind: "warning",
        title: "Not sent",
        message: `${cli.title} didn't take the reply; it may have started working. The log says why.`,
      });
  };
}

/**
 * A waiting CLI's Yes and No on its row (M.ORCH-T5129): Yes presses Enter, taking its question's highlighted first choice; No
 * presses Escape. The engine refuses unless the CLI is still asking. Their presses never reach the row.
 */
function AnswerButtons({ cli }: { readonly cli: SidebarCli }) {
  const answer = host.useHostCall("cmd.cli.answer");
  const hold = (event: MouseEvent | PointerEvent | KeyboardEvent) => {
    event.stopPropagation();
  };
  const send = async (yes: boolean) => {
    if ((await answer.call({ tabId: cli.tabId, yes })) !== true)
      toast({
        kind: "warning",
        title: "Not answered",
        message: `${cli.title} isn't asking any more, or couldn't be reached.`,
      });
  };
  const button = (yes: boolean) => (
    <button
      type="button"
      className={yes ? "orch-answer orch-answer--yes" : "orch-answer orch-answer--no"}
      title={yes ? "Yes: press Enter, taking the first choice" : "No: press Escape, declining"}
      aria-label={`${yes ? "Yes" : "No"} to ${cli.title}${cli.askingText ? `: ${cli.askingText}` : ""}`}
      onMouseDown={hold}
      onPointerDown={hold}
      onKeyDown={hold}
      onClick={(event) => {
        event.stopPropagation();
        void send(yes);
      }}
    >
      {yes ? "Yes" : "No"}
    </button>
  );
  return (
    <>
      {button(true)}
      {button(false)}
    </>
  );
}

/** The ticket a CLI is on, as a chip on its row (M.ORCH-T5129): the newest one its notifications named; a click opens it. */
function TicketChip({ tabId }: { readonly tabId: string }) {
  const rows = host.useHostState("notifications")?.toasts.map((toast) => toast.row);
  const openTicket = host.useHostCall("cmd.tickets.open");
  const ticket = ticketsByTab(rows ?? []).get(tabId);
  if (!ticket) return null;
  const hold = (event: MouseEvent | PointerEvent | KeyboardEvent) => {
    event.stopPropagation();
  };
  return (
    <button
      type="button"
      className="orch-ticket-chip"
      title={`On ${ticket}: open it`}
      onMouseDown={hold}
      onPointerDown={hold}
      onKeyDown={hold}
      onClick={(event) => {
        event.stopPropagation();
        void openTicket.call({ id: ticket }).then((instruction) => carryOut(instruction));
      }}
    >
      {ticketChipText(ticket)}
    </button>
  );
}

/** How long a CLI has waited on you, on its row (M.ORCH-T5129): "asking 12m", warm from the warm-wait setting (M.ORCH-T5130). */
function WaitMark({ tabId }: { readonly tabId: string }) {
  const waited = useWaitedMs(tabId);
  const warmMs = useCliPrefs().warmMinutes * 60_000;
  if (waited === undefined) return null;
  const warm = waited >= warmMs;
  return (
    <span
      className={warm ? "orch-wait orch-wait--warm" : "orch-wait"}
      title={`Waiting on you for ${waitLabel(waited)}`}
    >
      {waitLabel(waited)}
    </span>
  );
}

function useTerminalMenu(
  row: Extract<SidebarRow, { kind: "cli" }>,
  shown: boolean,
  stop: () => Promise<void>,
): MenuItem[] {
  const cli = row.cli;
  const runDrop = useRunDrop();
  // M.ORCH-T5129: hand it to another person, as dragging its row onto theirs does (cmd.tab.move, which waits until it's idle).
  // M.ORCH-T5130: the person with the most weekly room first, each with their week.
  const loginCards = host.useHostState("logins");
  const handOffs = rankedHandOffs(
    handOffTargets(row.machine, row.login.email),
    (email) => cardOf(loginCards, email)?.weekly.used,
  );
  const prefs = useCliPrefs();
  const pinned = prefs.pinned.has(cli.tabId);
  const snoozed = useIsSnoozed(cli.tabId);
  const peek = host.useHostCall("cmd.cli.peek");
  const reply = useReply(cli);
  const stuck = useIsStuck(cli.tabId);
  const restart = host.useHostCall("cmd.tab.restart");
  // M.ORCH-T5129: a CLI running /allocate can be paused (its subagents finish, then it stops taking tickets) or resumed here.
  const allocation = allocateOf(host.useHostState("unattended"), cli.tabId);
  const setAllocate = host.useHostCall("cmd.allocate.set");
  // M.ORCH-T5129: its last screen lines to the clipboard, read once from its CliHost as the hover preview reads them.
  const copyLines = async () => {
    const lines = await peek.call({ tabId: cli.tabId });
    const text = Array.isArray(lines) ? lines.join("\n") : "";
    if (text === "") {
      toast({ kind: "info", title: "Nothing to copy", message: `${cli.title} has nothing on its screen yet.` });
      return;
    }
    try {
      await navigator.clipboard.writeText(text);
      toast({ kind: "success", title: "Copied", message: `${cli.title}'s last lines are on the clipboard.` });
    } catch {
      toast({ kind: "warning", title: "Not copied", message: "The clipboard couldn't be written." });
    }
  };
  const visible = host.useHostCall("cmd.cli.visible");
  const focusWindow = host.useHostCall("cmd.cli.focus");
  const focusMode = useFocusMode();
  const focus = async () => {
    if ((await focusWindow.call(withPins({ tabId: cli.tabId }))) !== true)
      toast({
        kind: "warning",
        title: "Window not shown",
        message: `${cli.title}'s own window couldn't open; the log says why.`,
      });
  };
  const setShown = async (show: boolean) => {
    const now = await visible.call({ tabId: cli.tabId, visible: show });
    if (show && now !== true)
      toast({
        kind: "warning",
        title: "Window not opened",
        message: `${cli.title}'s own window couldn't open; the log says why.`,
      });
  };
  return [
    ...(shown
      ? [
          {
            id: "cli.focusWindow",
            label: "Bring window forward",
            toolTip: "Bring its own window to the front",
            onSelect: () => void focus(),
          },
          {
            id: "cli.focusMode",
            label: "Focus on this alone",
            toolTip: "Bring its window forward and minimise every other CLI window",
            onSelect: () => void focusMode(cli.tabId, cli.title),
          },
          {
            id: "cli.hideWindow",
            label: "Hide window",
            toolTip: "Close its window; the CLI runs on headless",
            onSelect: () => void setShown(false),
          },
        ]
      : [
          {
            id: "cli.showWindow",
            label: "Show window",
            toolTip: "Open the CLI in its own window",
            onSelect: () => void setShown(true),
          },
        ]),
    { id: "cli.rename", label: "Rename...", onSelect: () => void renameCli(cli.tabId) },
    ...renameToRepoItem(cli.tabId, "cli"),
    ...(cli.status === "asking" || cli.status === "idle"
      ? [
          {
            id: "cli.reply",
            label: "Reply...",
            toolTip: "Type a line into it and press Enter, without bringing its window forward",
            onSelect: () => void reply(),
          },
        ]
      : []),
    // M.ORCH-T5129: a CLI that looks stuck can be restarted; it comes back on the same login and resumes the same session.
    ...(stuck
      ? [
          {
            id: "cli.restart",
            label: "Restart (looks stuck)",
            toolTip:
              "Busy with no change on its screen for 15 minutes: restart it on the same login, resuming the same session",
            onSelect: () =>
              void (async () => {
                const ok = await confirm({
                  title: "Restart CLI",
                  message: `${cli.title} looks stuck. Restart it? It resumes the same session.`,
                  confirmLabel: "Restart",
                });
                if (ok && (await restart.call({ tabId: cli.tabId })) === false)
                  toast({
                    kind: "warning",
                    title: "Not restarted",
                    message: `${cli.title} couldn't be restarted; the log says why.`,
                  });
              })(),
          },
        ]
      : []),
    ...(allocation
      ? [
          {
            id: "cli.allocate",
            label: allocation.allocate ? "Pause /allocate" : "Resume /allocate",
            toolTip: allocation.allocate
              ? "Its subagents finish, then it stops taking tickets"
              : "It starts taking its repo's tickets again",
            onSelect: () => void setAllocate.call(allocateAction(allocation).params),
          },
        ]
      : []),
    {
      id: "cli.copyLines",
      label: "Copy its last lines",
      toolTip: "Put the last lines on its screen on the clipboard",
      onSelect: () => void copyLines(),
    },
    // M.ORCH-T5129: pinned to the top of its person; snoozed, it stays quiet for 30 minutes.
    {
      id: "cli.pin",
      label: pinned ? "Unpin" : "Pin to the top",
      onSelect: () => {
        togglePin(cli.tabId);
      },
    },
    ...(handOffs.length > 0
      ? [
          {
            id: "cli.handOff",
            type: "submenu" as const,
            label: "Hand off to",
            toolTip: "Move it to another person's login; it moves once it's idle. Most weekly room first",
            submenu: handOffs.map((target) => ({
              id: `cli.handOff.${target.login.email}`,
              label: target.label,
              onSelect: () => {
                runDrop(tabDropPlan(cli.tabId, row.login.email, { machine: target.machine, login: target.login }));
              },
            })),
          },
        ]
      : []),
    {
      id: "cli.colour",
      type: "submenu",
      label: "Colour tag",
      submenu: [
        ...LOGIN_SWATCHES.map(([name, hex]) => ({
          id: `cli.colour.${name}`,
          type: "radio" as const,
          label: name,
          checked: prefs.colours[cli.tabId] === hex,
          onSelect: () => {
            setCliColour(cli.tabId, hex);
          },
        })),
        { type: "separator" as const },
        {
          id: "cli.colour.none",
          type: "radio" as const,
          label: "None",
          checked: prefs.colours[cli.tabId] === undefined,
          onSelect: () => {
            setCliColour(cli.tabId, null);
          },
        },
      ],
    },
    snoozed
      ? {
          id: "cli.snooze",
          label: "Wake (notify me again)",
          onSelect: () => {
            snooze(cli.tabId, false);
          },
        }
      : {
          id: "cli.snooze",
          type: "submenu" as const,
          label: "Snooze",
          toolTip: "No notification, no glow, and the next-waiting hotkey skips it",
          // M.ORCH-T5130: how long, not only 30 minutes.
          submenu: SNOOZE_LENGTHS.map(([length, words]) => ({
            id: `cli.snooze.${length}`,
            label: words,
            onSelect: () => {
              snooze(cli.tabId, true, Date.now(), length);
            },
          })),
        },
    { type: "separator" },
    { id: "cli.stop", label: "Stop", onSelect: () => void stop() },
  ];
}

/** This machine's terminal CLI row: its status, window mark and presence marks, and its window menu (M.ORCH-T4984). */
function TerminalCliRow({
  row,
  icon,
}: {
  readonly row: Extract<SidebarRow, { kind: "cli" }>;
  readonly icon: ReactNode;
}) {
  const tabs = host.useHostState("tabs");
  const shown = windowShownOf(tabs, row.cli.tabId);
  const stop = useStopCli(row.cli);
  const menu = useTerminalMenu(row, shown, stop);
  const prefs = useCliPrefs();
  const pinned = prefs.pinned.has(row.cli.tabId);
  const snoozed = useIsSnoozed(row.cli.tabId);
  const stuck = useIsStuck(row.cli.tabId);
  // What it's doing (M.ORCH-T5129), in its tooltip: the live-activity summary, when one is published for it.
  const doing = doingBySession(host.useHostState("activity")?.rows ?? []).get(row.cli.tabId);
  return (
    <Leaf
      previewTab={row.cli.tabId}
      renameTab={row.cli.tabId}
      className={snoozed ? "orch-sidebar-leaf--snoozed" : undefined}
      elbow={row.elbow}
      icon={icon}
      label={
        <>
          {prefs.colours[row.cli.tabId] !== undefined && (
            <span className="orch-cli-tag" style={{ background: prefs.colours[row.cli.tabId] }} aria-hidden />
          )}
          {pinned && (
            <span className="orch-pin" title="Pinned" aria-label="Pinned">
              {"\u{1F4CC}"}
            </span>
          )}
          {row.byRepo === true ? row.login.name.trim() || row.login.email : row.cli.title}
          {stuck && (
            <span
              className="orch-stuck"
              title="Busy with no change on its screen for 15 minutes; right-click to restart"
            >
              stuck?
            </span>
          )}
          {snoozed && (
            <span className="orch-snoozed" title="Snoozed" aria-label="Snoozed">
              {"\u{1F4A4}"}
            </span>
          )}
        </>
      }
      title={withHeld(
        withAsking(
          `${doing ? `Doing: ${doing}\n` : ""}Bring ${row.cli.title}'s window forward; right-click for more`,
          row.cli.status === "asking" ? row.cli.askingText : null,
        ),
        row.cli.heldText,
      )}
      trailing={
        <span className="orch-sidebar-leaf__trail">
          {row.cli.status === "asking" && <AnswerButtons cli={row.cli} />}
          <TicketChip tabId={row.cli.tabId} />
          <WaitMark tabId={row.cli.tabId} />
          <CliStateMarks tabId={row.cli.tabId} email={row.login.email} heldText={row.cli.heldText} />
          <CliMarks tabId={row.cli.tabId} />
          <WindowMark shown={shown} title={row.cli.title} />
          <StopButton cli={row.cli} stop={stop} />
        </span>
      }
      menu={menu}
      menuLabel={`${row.cli.title}'s menu`}
    />
  );
}

/** A CliLite's mark (M.ORCH-T5344): it runs ChatHost's Lite loop on the API key, not a Claude Code CLI. */
function LiteMark() {
  return (
    <span
      className="orch-lite"
      title="CliLite: ChatHost's own loop on the API key, not a Claude Code CLI"
      aria-label="CliLite"
    >
      lite
    </span>
  );
}

/** A CliLite's "Open in its own window" (M.ORCH-T5351), where the shell can open one. */
function ownWindowItems(chatId: string): readonly MenuItem[] {
  const native = orchestratorNative();
  if (!native?.openChatWindow) return [];
  return [
    { id: "cli.ownWindow", label: "Open in its own window", onSelect: () => void native.openChatWindow?.([chatId]) },
  ];
}

/** Whether this machine's chat `chatId` runs on provider Lite, from the chats slice. */
function useIsLiteChat(chatId: string): boolean {
  const chats = host.useHostState("chats")?.chats;
  return isLite(chats?.find((chat) => chat.chatId === chatId)?.provider);
}

/** This machine's chat CLI row: a click opens its chat page; its menu renames or pins it, and a CliLite is marked lite. */
function ChatCliRow({ row, icon }: { readonly row: Extract<SidebarRow, { kind: "cli" }>; readonly icon: ReactNode }) {
  const lite = useIsLiteChat(row.cli.tabId);
  const pinned = useCliPrefs().pinned.has(row.cli.tabId);
  return (
    <Leaf
      renameTab={row.cli.tabId}
      elbow={row.elbow}
      icon={icon}
      label={
        <>
          {pinned && (
            <span className="orch-pin" title="Pinned" aria-label="Pinned">
              {"\u{1F4CC}"}
            </span>
          )}
          {row.cli.title}
          {lite && <LiteMark />}
        </>
      }
      title={
        withHeld(withAsking("", row.cli.status === "asking" ? row.cli.askingText : null), row.cli.heldText).trim() ||
        undefined
      }
      trailing={
        <>
          <CliMarks tabId={row.cli.tabId} />
          <ChatStop cli={row.cli} />
        </>
      }
      menu={[
        { id: "cli.rename", label: "Rename...", onSelect: () => void renameCli(row.cli.tabId) },
        ...renameToRepoItem(row.cli.tabId, "cli"),
        {
          id: "cli.pin",
          label: pinned ? "Unpin" : "Pin to the top",
          onSelect: () => {
            togglePin(row.cli.tabId);
          },
        },
        ...(lite ? ownWindowItems(row.cli.tabId) : []),
      ]}
      menuLabel={`${row.cli.title}'s menu`}
    />
  );
}

/** A CLI's or chat's other-node presence marks, from the presence slice. */
function CliMarks({ tabId }: { readonly tabId: string }) {
  const presence = host.useHostState("presence");
  return <PresenceMarks marks={presence?.viewers[tabId]} />;
}

/** A login's child: a CLI or chat with its status badge, the General Prompt's place, "+ Add", the Agents node or one agent. */
export function LeafRow({ row }: { readonly row: Exclude<SidebarRow, { kind: "machine" | "login" }> }) {
  switch (row.kind) {
    case "cli": {
      const status = tabStatusOf(row.cli.status);
      const peerChat = !row.machine.isThis && row.cli.kind === "chat";
      const icon = status ? (
        <Badge kind={tabStatusKind(status)} />
      ) : (
        <span className="orch-sidebar-leaf__glyph">{row.cli.kind === "chat" ? "\u{1F4AC}" : ">_"}</span>
      );
      if (focusesWindow(row)) return <TerminalCliRow row={row} icon={icon} />;
      if (row.machine.isThis && row.cli.kind === "chat") return <ChatCliRow row={row} icon={icon} />;
      const trailing = (
        <>
          <CliMarks tabId={row.cli.tabId} />
          {!row.machine.isThis && !peerChat && <PeerStop machine={row.machine} cli={row.cli} />}
          {row.machine.isThis && <ChatStop cli={row.cli} />}
        </>
      );
      return (
        <Leaf
          renameTab={row.machine.isThis ? row.cli.tabId : undefined}
          elbow={row.elbow}
          icon={icon}
          label={row.cli.title}
          title={
            row.machine.isThis
              ? withHeld(
                  withAsking("", row.cli.status === "asking" ? row.cli.askingText : null),
                  row.cli.heldText,
                ).trim() || undefined
              : withHeld(
                  withAsking(
                    peerChat
                      ? `${row.cli.title} is a chat on ${row.machine.name}; it opens here through the mesh`
                      : `Open ${row.cli.title} on ${row.machine.name} here`,
                    row.cli.status === "asking" ? row.cli.askingText : null,
                  ),
                  row.cli.heldText,
                )
          }
          className={peerChat ? "orch-sidebar-row--dim" : undefined}
          trailing={trailing}
          menu={
            row.machine.isThis
              ? [
                  { id: "cli.rename", label: "Rename...", onSelect: () => void renameCli(row.cli.tabId) },
                  ...renameToRepoItem(row.cli.tabId, "cli"),
                ]
              : undefined
          }
          menuLabel={`${row.cli.title}'s menu`}
        />
      );
    }
    case "chat": {
      const status = tabStatusOf(row.chat.status);
      const chatMark = (
        <span className="orch-sidebar-leaf__glyph" aria-label="Chat">
          {"\u{1F4AC}"}
        </span>
      );
      return (
        <Leaf
          elbow={row.elbow}
          icon={status ? <Badge kind={tabStatusKind(status)} /> : chatMark}
          label={
            <>
              {row.chat.title}
              {isLite(row.chat.provider) && <LiteMark />}
            </>
          }
          className={row.chat.status === "unavailable" ? "orch-sidebar-row--dim" : undefined}
          title={row.chat.cwd}
          menu={
            row.machine.isThis && isLite(row.chat.provider) && orchestratorNative()?.openChatWindow
              ? ownWindowItems(row.chat.chatId)
              : undefined
          }
          menuLabel={`${row.chat.title}'s menu`}
          trailing={
            <>
              {status && chatMark}
              <CliMarks tabId={row.chat.chatId} />
            </>
          }
        />
      );
    }
    case "generalPrompt":
      return (
        <Leaf
          elbow={row.elbow}
          icon={<span className="orch-sidebar-leaf__glyph">{">_"}</span>}
          label="General Prompt"
          className="orch-sidebar-row--dim"
          title="Opens on its own for a signed-in login"
        />
      );
    case "add":
      return (
        <Leaf
          elbow={row.elbow}
          icon={
            <span className="orch-sidebar-leaf__add" aria-hidden="true">
              +
            </span>
          }
          label="Open Claude"
          className={row.login.addDimmed ? "orch-sidebar-row--dim" : undefined}
          title={
            !row.machine.isThis
              ? `A CLI starts from ${row.machine.name}'s own UI`
              : row.login.canAdd
                ? `Open a new CLI for ${row.login.name}`
                : row.login.statusWord || "Can't open a CLI here now"
          }
        />
      );
    case "addLite":
      return (
        <Leaf
          elbow={row.elbow}
          icon={
            <span className="orch-sidebar-leaf__add" aria-hidden="true">
              +
            </span>
          }
          label={
            <>
              Open CliLite
              <LiteMark />
            </>
          }
          className={row.login.addDimmed ? "orch-sidebar-row--dim" : undefined}
          title={
            row.login.canAdd
              ? isApiKey(row.login.email)
                ? "Open a CliLite: a light chat on ChatHost's own loop, billed per token to the Vault API key"
                : `Open a CliLite for ${row.login.name}: a light Claude session on ${row.login.name}'s plan`
              : row.login.statusWord || "Can't open a CliLite here now"
          }
        />
      );
    case "chart":
      return <LoginChart login={row.login} first={row.first} />;
    case "agents":
      return (
        <Leaf
          elbow="none"
          icon={null}
          label={`Agents (${row.count.toLocaleString()})`}
          className="orch-sidebar-row--heading"
        />
      );
    case "agent":
      return (
        <span className="orch-sidebar-row orch-sidebar-leaf" title={row.agent.tip}>
          <span className="orch-sidebar-row__label orch-sidebar-agent__role">{row.agent.role}</span>
          <span className="orch-sidebar-row__muted orch-sidebar-row__note">{row.agent.line}</span>
        </span>
      );
  }
}
