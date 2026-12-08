import { confirm, prompt, Spinner, TabStrip, toast, type TabItem } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import type { ComponentType, DragEvent, KeyboardEvent } from "react";
import { openRoute } from "../app/routes";
import { host } from "../host";
import { BroadcastBanner } from "./BroadcastBanner";
import { ghostText, tabReorderPlan } from "./drops";
import { tabBadgeOf } from "../theme/variants";
import { loginOfTab, loginTabs, renameCall, type LoginTabsEntry, type TabEntry } from "./tabStrip";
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
 * One login's CLI tabs, as WPF's CLI tab bar: badges, task colours, blink while waiting, Rename (F2) and close through commands.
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
  const rename = host.useHostCall("cmd.tab.rename");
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

  const askRename = async (tabId: string) => {
    const tab = entry.tabs.find((item) => item.id === tabId);
    if (!tab) return;
    const typed = await prompt({ title: "Rename tab", label: "Name", defaultValue: tab.title, confirmLabel: "Rename" });
    const params = renameCall(tab, typed);
    if (!params) return;
    const done = await rename.call(params);
    if (done === undefined) failed(`Couldn't rename ${tab.title}.`);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key !== "F2" || !selectedTabId) return;
    event.preventDefault();
    void askRename(selectedTabId);
  };

  const onDragStart = (event: DragEvent<HTMLDivElement>) => {
    const key =
      event.target instanceof HTMLElement ? event.target.closest("[data-key]")?.getAttribute("data-key") : null;
    const tab = entry.tabs.find((item) => item.id === key);
    if (tab) setDragGhost(event.dataTransfer, ghostText(tab, entry.login));
  };

  return (
    <div className="orch-login-tabs" onKeyDown={onKeyDown} onDragStart={onDragStart}>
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
