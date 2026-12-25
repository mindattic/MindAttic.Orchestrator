import { AppVersion } from "./AppVersion";
import { host } from "../host";
import { PollPaceSync } from "../shared/PollPace";
import { TooltipDelaySync } from "../tooltips/TooltipDelay";
import { ArrangeSquare } from "./ArrangeStrip";
import { FindButton } from "./CliFinder";
import { ForemanStrip } from "./ForemanStrip";
import { CliPreview } from "./CliPreview";
import { PinButton } from "./PinButton";
import { SettingsCog } from "./SettingsCog";
import { DoneFeed } from "./DoneFeed";
import { HotkeyBanner } from "./HotkeyBanner";
import { StuckWatcher } from "./StuckWatcher";
import { WaitingNotifier } from "./WaitingNotifier";
import { WrongAccountBanner } from "./WrongAccountBanner";
import { MemberUpdateBanner } from "./MemberUpdateBanner";
import { LinkNotifier } from "./LinkNotifier";
import { NextWaiting } from "./NextWaiting";
import { UserSettingsHost } from "./LoginMenu";
import { OrgStrip } from "./OrgStrip";
import { usePanelGroup } from "./panelLayout";
import { SidebarPanel } from "./SidebarPanel";
import { StoriesStrip } from "./StoriesStrip";
import { SidebarTree } from "./SidebarTree";

/** The group's panel keys and titles, in their default order; WPF's "orgs" and "machine" PanelKeys (M.ORCH-T4921). */
const PANELS = [
  { key: "orgs", title: "Organizations" },
  { key: "machines", title: "Machines" },
] as const;

/** The Code area's sidebar: the org strip and the machines > logins > CLIs tree, each in its own collapsible, draggable
 * panel (M.ORCH-T4921, WPF's MaPanelGroup), reorderable against each other by their grip. Resources lives inside the
 * Machines panel, under the tree and its Add machine… button (M.ORCH-T4990), so collapsing the whole panel folds them away together (M.ORCH-T4920). No page links
 * (owner, 2026-12-12, M.ORCH-T4908): Home, Variants and Chat are reached by route, and Settings from the menu bar. */
export function CodeSidebar() {
  const orgs = host.useHostState("orgs");
  const { order, isCollapsed, toggleCollapsed, dragPropsFor } = usePanelGroup(PANELS.map((panel) => panel.key));

  const shown = (key: string) => key !== "orgs" || orgs?.hasOrgs === true || !!orgs?.usageCredits;
  // The machines have no panel header of their own (M.ORCH-T5249): each machine folds by its own
  // chevron, so only Organizations is a panel, and with one panel there's nothing to reorder.
  const reorderable = false;

  const panel = (key: string) => {
    const title = PANELS.find((entry) => entry.key === key)?.title ?? key;
    if (!shown(key)) return null;
    if (key === "machines")
      return (
        <section key={key} className="orch-panel orch-panel--grow orch-panel--bare" aria-label="Machines">
          <div className="orch-panel__body">
            <SidebarTree />
          </div>
        </section>
      );
    return (
      <SidebarPanel
        key={key}
        title={title}
        collapsed={isCollapsed(key)}
        onToggleCollapsed={() => {
          toggleCollapsed(key);
        }}
        reorderable={reorderable}
        {...dragPropsFor(key)}
      >
        <OrgStrip />
      </SidebarPanel>
    );
  };

  return (
    <div className="orch-code-sidebar">
      {/* Outside every panel, so collapsing one never silences the notifications or takes Find away (M.ORCH-T5121, T5123). */}
      <WaitingNotifier />
      <TooltipDelaySync />
      <PollPaceSync />
      <LinkNotifier />
      <NextWaiting />
      <StuckWatcher />
      {/* The top bar (M.ORCH-T5237): Find and Arrange as square buttons, with the cog at its right end. */}
      <div className="orch-topbar" role="toolbar" aria-label="Find and arrange CLIs">
        <AppVersion />
        <FindButton />
        <ArrangeSquare />
      </div>
      <SettingsCog />
      <PinButton />
      <div className="ma-scroll orch-code-sidebar__scroll">
        <WrongAccountBanner />
        <MemberUpdateBanner />
        <HotkeyBanner />
        <ForemanStrip />
        <StoriesStrip />
        {order.map((key) => panel(key))}
      </div>
      <CliPreview />
      <DoneFeed />
      <UserSettingsHost />
    </div>
  );
}
