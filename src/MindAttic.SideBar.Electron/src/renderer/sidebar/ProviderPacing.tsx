import { host } from "../host";
import { useNow } from "../live/LiveActivity";
import type { ProviderUsageRow } from "./providerUsage";
import { UsageBar } from "./UsageBar";
import "./loginCard.css";

/** Another provider's line in the Pacing pane (M.ORCH-T5626): its name, then its own weekly and 5-hour bars as a login card draws
 * them, each tip naming the cap its CLIs hold at. */
export function ProviderPacing({ usage, capPercent }: { readonly usage: ProviderUsageRow; readonly capPercent: number | null }) {
  const nowMs = useNow();
  const symbols = host.useHostState("preferences")?.symbolTabLabels !== false;
  const cutoff = capPercent ?? undefined;
  return (
    <span className="orch-sidebar-row orch-login-card">
      <span className="orch-login-card__body">
        <span className="orch-login-card__top">
          <span className="orch-sidebar-row__label orch-sidebar-login__name">{usage.provider}</span>
        </span>
        <span className="orch-login-card__bars">
          <UsageBar label={symbols ? "Σ" : "wk"} what={`${usage.provider} weekly`} window={usage.weekly} cutoff={cutoff} nowMs={nowMs} percent reset />
          <UsageBar label={symbols ? "λ" : "5h"} what={`${usage.provider} 5-hour`} window={usage.fiveHour} cutoff={cutoff} nowMs={nowMs} percent reset />
        </span>
      </span>
    </span>
  );
}
