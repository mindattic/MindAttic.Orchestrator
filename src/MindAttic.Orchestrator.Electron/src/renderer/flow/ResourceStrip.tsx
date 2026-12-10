import { host } from "../host";
import { BarRow } from "../live/HostStats";
import { useNow } from "../live/LiveActivity";
import { UsageBar } from "../sidebar/UsageBar";
import { guardText, guardTone, percentText, stripLogins, stripNodes, windowLine } from "./stripRows";
import "../live/live.css";
import "../sidebar/loginCard.css";

/**
 * The strip above the Flow graph (M.ORCH-T3979): each machine's RAM and CPU bars with its memory guard level (hostStats),
 * then each login's 5-hour and weekly bars with its cutoffs and reset countdowns (logins and charts), the countdowns
 * ticking here once a second. The bars are the Resources card's and the login card's own.
 */
export function ResourceStrip() {
  const nodes = stripNodes(host.useHostState("hostStats"));
  const logins = stripLogins(host.useHostState("logins"), host.useHostState("charts")?.charts);
  const nowMs = useNow(1000);
  if (nodes.length === 0 && logins.length === 0) return null;
  return (
    <div className="orch-flow-strip" data-testid="flow-resources">
      {nodes.map((node) => (
        <div key={node.machine} className="orch-flow-strip__item" data-testid="flow-resources-node">
          <div className="orch-flow-strip__head">
            <span className="orch-flow-strip__name">{node.machine}</span>
            <span className={`orch-host__text--${guardTone(node.guard)}`} title="The memory guard's level">
              guard {guardText(node.guard)}
            </span>
          </div>
          <BarRow label="RAM" used={node.ramUsed} text={percentText(node.ramUsed)} textTone={guardTone(node.guard)} title={`${node.machine} RAM used`} />
          <BarRow label="CPU" used={node.cpu} text={percentText(node.cpu)} title={`${node.machine} CPU`} />
        </div>
      ))}
      {logins.map((login) => (
        <div key={login.email} className="orch-flow-strip__item" data-testid="flow-resources-login">
          <div className="orch-flow-strip__head">
            <span className="orch-login-card__colour" style={{ ["--orch-login-colour" as string]: login.color ?? "var(--ma-muted)" }} aria-hidden />
            <span className="orch-flow-strip__name">{login.name}</span>
          </div>
          {login.showFiveHour && (
            <div className="orch-flow-strip__usage">
              <UsageBar label="5h" what="5-hour" window={login.fiveHour} cutoff={login.fiveHourCutoff} nowMs={nowMs} />
              <span className="orch-host__text--muted">{windowLine(login.fiveHour, login.fiveHourCutoff, nowMs)}</span>
            </div>
          )}
          <div className="orch-flow-strip__usage">
            <UsageBar label="wk" what="Weekly" window={login.weekly} cutoff={login.weeklyCutoff} nowMs={nowMs} />
            <span className="orch-host__text--muted">{windowLine(login.weekly, login.weeklyCutoff, nowMs)}</span>
          </div>
        </div>
      ))}
    </div>
  );
}
