import { Badge, ContextMenu } from "@mindattic/electron-react";
import type { CSSProperties } from "react";
import { host } from "../host";
import { useNow } from "../live/LiveActivity";
import { tabStatusKind } from "../theme/variants";
import { LoginMenu, loginMenuItems, useRefreshProjects, useSetLoginColour } from "./LoginMenu";
import { cardOf, chartOf } from "./loginCards";
import type { SidebarLogin } from "./sidebarNodes";
import { NoFiveHourWindow, UsageBar } from "./UsageBar";
import "./loginCard.css";

/**
 * A login's card in the tree, as WPF's login tree header: its colour, its lock or off badge, its name and the last remote
 * start's or stop's answer, its weekly and 5-hour bars (from the logins slice, each tip with its reset countdown, ticking
 * here, and the login's own cutoff from the charts slice) and its menu, on "⋯" and on a right click.
 */
export function LoginCard({ login }: { readonly login: SidebarLogin }) {
  const card = cardOf(host.useHostState("logins"), login.email);
  const chart = chartOf(host.useHostState("charts")?.charts, login.email);
  const nowMs = useNow();
  const setColour = useSetLoginColour();
  const refreshProjects = useRefreshProjects();
  const tip = [login.statusWord, login.said].filter(Boolean).join(" · ");
  const colour = { ["--orch-login-colour" as string]: card?.color ?? "var(--ma-muted)" } as CSSProperties;
  return (
    <ContextMenu
      className={login.off ? "orch-sidebar-row orch-login-card orch-sidebar-row--dim" : "orch-sidebar-row orch-login-card"}
      items={loginMenuItems(login.email, card, setColour, refreshProjects)}
      label={`${login.name}'s login`}
      title={tip || undefined}
    >
      <span className="orch-login-card__colour" style={colour} aria-hidden />
      {login.locked && <Badge kind={tabStatusKind("locked")} label={login.statusWord || "Locked"} />}
      {!login.locked && login.off && <Badge kind={tabStatusKind("idle")} label={login.statusWord || "Off"} />}
      <span className="orch-sidebar-row__label orch-sidebar-login__name">{login.name}</span>
      {login.said && <span className="orch-sidebar-row__muted orch-sidebar-row__note">{login.said}</span>}
      {login.showBars && card && (
        <span className="orch-login-card__bars">
          <UsageBar label="wk" what="Weekly" window={card.weekly} cutoff={chart?.weeklyCutoffPercent} nowMs={nowMs} pace={card.weeklyPace} />
          {card.weeklyPace.noFiveHourWindow ? (
            <NoFiveHourWindow />
          ) : (
            chart?.fiveHour !== null && <UsageBar label="5h" what="5-hour" window={card.fiveHour} cutoff={chart?.fiveHourCutoffPercent} nowMs={nowMs} />
          )}
        </span>
      )}
      <LoginMenu email={login.email} name={login.name} card={card} />
    </ContextMenu>
  );
}
