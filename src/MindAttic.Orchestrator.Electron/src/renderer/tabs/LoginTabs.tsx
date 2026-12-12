import { confirm, ContextMenu, Spinner, TabStrip, toast, type ContextMenuProps, type TabItem } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import type { ComponentType, DragEvent } from "react";
import { renameCli } from "../app/keymap";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { BroadcastBanner } from "./BroadcastBanner";
import { ghostText, tabReorderPlan } from "./drops";
import { tabBadgeOf } from "../theme/variants";
import { colourCall, loginOfTab, loginTabs, tabColourChoices, TAB_COLOUR_TIP, type LoginTabsEntry, type TabEntry } from "./tabStrip";
import { TabLabel } from "./TabLabel";
import { setDragGhost, useMovingTabs, useRunDrop } from "./useDrops";

function tabItem(tab: TabEntry, moving: boolean): TabItem {
  return {
    key: tab.id,
    label: <TabLabel tab={tab} />,
    badge: moving ? <Spinner size="xs" label="Moving" /> : undefined,
    status: tabBadgeOf(tab.status),
    statusLabel: tab.status,
    accent: tab.color ?? undefined,
    closable: true,
    title: [tab.title, tab.repo].filter(Boolean).join(" · "),
  };
}

/**
 * One login's CLI tabs, as WPF's CLI tab bar: badges, task colours, blink while waiting and close through its command; Rename (F2)
 * is the kit command orchestrator.cli.rename.
 * Tabs drag to reorder and onto another login in the sidebar to move the CLI, with a ghost naming the tab while it moves.
 */
export function LoginTabs({
  entry,
  selectedTabId,
}: {
  readonly entry: LoginTabsEntry;
  readonly selectedTabId?: string;
}) {
  const close = host.useHostCall("cmd.tab.close");
  const setColour = host.useHostCall("cmd.tab.setColour");
  const pids = host.useHostCall("cmd.cli.pids");
  const logins = host.useHostState("logins")?.logins ?? [];
  const moving = useMovingTabs();
  const runDrop = useRunDrop();

  const failed = (message: string) => {
    toast({ kind: "error", message });
  };

  const askClose = async (tabId: string) => {
    const tab = entry.tabs.find((item) => item.id === tabId);
    if (!tab) return;
    const ok = await confirm({ title: "Close CLI", message: `Close ${tab.title}?`, confirmLabel: "Close" });
    if (!ok) return;
    const done = await close.call({ tabId });
    if (done === undefined) failed(`Couldn't close ${tab.title}.`);
  };

  const tabUnder = (target: EventTarget) => {
    const key = target instanceof HTMLElement ? target.closest("[data-key]")?.getAttribute("data-key") : null;
    return entry.tabs.find((item) => item.id === key);
  };

  const onDragStart = (event: DragEvent<HTMLDivElement>) => {
    const tab = tabUnder(event.target);
    if (tab) setDragGhost(event.dataTransfer, ghostText(tab, entry.login));
  };

  const recolour = async (tab: TabEntry, colour: string | null) => {
    const done = await setColour.call(colourCall(tab.id, colour));
    if (done === undefined) failed(`Couldn't change ${tab.title}'s colour.`);
  };

  /** Copy PID and Copy host PID (WPF AddCopyPidItems, M.ORCH-T4869): asked when picked, since the menu opens synchronously. */
  const copyPid = async (tab: TabEntry, which: "pid" | "hostPid") => {
    const known = await pids.call({ tabId: tab.id });
    const pid = known?.[which];
    const name = which === "pid" ? "PID" : "host PID";
    if (pid === null || pid === undefined) {
      failed(`${tab.title}'s ${name} isn't known yet: it shows up once its first turn starts.`);
      return;
    }
    await navigator.clipboard.writeText(String(pid));
    toast({ kind: "success", message: `Copied ${tab.title}'s ${name} ${String(pid)}.` });
  };

  /** Move to (WPF ShowTerminalMenuAsync, M.ORCH-T4870): every other signed-in, unlocked login, as a drop on it does. */
  const moveToItem = (tab: TabEntry) => {
    const others = logins.filter((card) => card.signedIn && !card.locked && card.email.toLowerCase() !== entry.login.toLowerCase());
    return {
      id: "tab.moveTo",
      label: "Move to",
      toolTip: "Move this CLI onto another login: it resumes its session there",
      submenu:
        others.length === 0
          ? [{ id: "tab.moveTo.none", label: "No other signed-in login", enabled: false }]
          : others.map((card) => ({
              id: `tab.moveTo.${card.email}`,
              label: card.displayName || card.email,
              onSelect: () => {
                runDrop({ kind: "moveTab", params: { tabId: tab.id, toLogin: card.email } });
              },
            })),
    };
  };

  const tabMenu: ContextMenuProps["items"] = (event) => {
    const tab = tabUnder(event.target);
    if (!tab) return [];
    return [
      {
        id: "tab.changeColor",
        label: "Change Color",
        toolTip: TAB_COLOUR_TIP,
        submenu: tabColourChoices(tab).map((choice) => ({
          id: `tab.colour.${choice.colour ?? "login"}`,
          label: choice.label,
          type: "checkbox" as const,
          checked: choice.checked,
          onSelect: () => void recolour(tab, choice.colour),
        })),
      },
      { id: "tab.rename", label: "Rename...", toolTip: "Give this tab a name of your own (F2 does too)", onSelect: () => void renameCli(tab.id) },
      moveToItem(tab),
      ...(tab.node === null && tab.kind === "terminal"
        ? [
            {
              id: "tab.copyPid",
              label: "Copy PID",
              toolTip: "This CLI's process id, the one other CLIs address it by (MINDATTIC_CLI_PID): click to copy it",
              onSelect: () => void copyPid(tab, "pid"),
            },
            {
              id: "tab.copyHostPid",
              label: "Copy host PID",
              toolTip: "The process id of the TermHost that hosts this CLI: click to copy it",
              onSelect: () => void copyPid(tab, "hostPid"),
            },
          ]
        : []),
    ];
  };

  return (
    <div className="orch-login-tabs" onDragStart={onDragStart}>
      <ContextMenu label="CLI tab" items={tabMenu}>
        <TabStrip
          label={`${entry.login} CLIs`}
          items={entry.tabs.map((tab) => tabItem(tab, moving.has(tab.id)))}
          selectedKey={selectedTabId}
          onSelectedKeyChange={(tabId) => {
            openRoute({ kind: "cli", tabId });
          }}
          onClose={(tabId) => void askClose(tabId)}
          allowReorder
          onReorder={(keys, movedKey) => {
            runDrop(tabReorderPlan(keys, movedKey));
          }}
        />
      </ContextMenu>
      {selectedTabId && <BroadcastBanner tabId={selectedTabId} />}
    </div>
  );
}

/** Page `Page` under the strip of its login: the routed CLI's login on cli/{tabId}, login {email} on login/{email}. */
export function withLoginTabs(Page: ComponentType<PageProps>): ComponentType<PageProps> {
  function WithLoginTabs(props: PageProps) {
    const tabs = host.useHostState("tabs");
    const tabId = props.params.tabId;
    const entry = tabId ? loginOfTab(tabs, tabId) : loginTabs(tabs, props.params.email ?? "");
    return (
      <div className="orch-login-view">
        {entry && <LoginTabs entry={entry} selectedTabId={tabId} />}
        <div className="orch-login-view__page">
          <Page {...props} />
        </div>
      </div>
    );
  }
  return WithLoginTabs;
}
