import { ProgressBar, Tooltip } from "@mindattic/electron-react";
import { barValue, bandTone, usageTip, type UsageWindow } from "./loginCards";

export interface UsageBarProps {
  /** The bar's short label, "wk" or "5h", as WPF's tab labels with symbols off. */
  readonly label: string;
  /** What the tip calls the window: "Weekly" or "5-hour". */
  readonly what: string;
  readonly window: UsageWindow;
  /** The login's own cutoff for this window, shown in the tip. */
  readonly cutoff: number | undefined;
  readonly nowMs: number;
}

/** One of a login card's small usage bars, banded on the raw used percent, its reset countdown and cutoff in the tip. */
export function UsageBar({ label, what, window, cutoff, nowMs }: UsageBarProps) {
  const tip = usageTip(what, window, cutoff, nowMs);
  return (
    <Tooltip content={tip}>
      <span className="orch-usage-bar" aria-label={tip}>
        <span className="orch-sidebar-row__muted orch-usage-bar__label">{label}</span>
        <ProgressBar className="orch-usage-bar__bar" value={barValue(window)} tone={bandTone(window.band)} label={tip} />
      </span>
    </Tooltip>
  );
}
