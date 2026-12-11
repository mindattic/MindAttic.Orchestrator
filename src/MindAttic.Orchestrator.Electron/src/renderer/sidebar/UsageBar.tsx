import { ProgressBar, Tooltip } from "@mindattic/electron-react";
import { weeklyPaceText, type WeeklyPace } from "../pacing/pacing";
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
  /** The week's pace (weekly bar only): its line now is a marker on the bar, the rest is in the tip. */
  readonly pace?: WeeklyPace;
}

/** One of a login card's small usage bars, banded on the raw used percent, its reset countdown and cutoff in the tip. */
export function UsageBar({ label, what, window, cutoff, nowMs, pace }: UsageBarProps) {
  const usage = usageTip(what, window, cutoff, nowMs);
  const tip = pace ? `${usage}; ${weeklyPaceText(pace)}` : usage;
  const line = pace?.linePercent ?? null;
  return (
    <Tooltip content={tip}>
      <span className="orch-usage-bar" aria-label={tip}>
        <span className="orch-sidebar-row__muted orch-usage-bar__label">{label}</span>
        <span className="orch-usage-bar__bar">
          <ProgressBar className="orch-usage-bar__progress" value={barValue(window)} tone={bandTone(window.band)} label={tip} />
          {line !== null && (
            <span className="orch-usage-bar__pace" style={{ left: `${String(Math.min(100, Math.max(0, line)))}%` }} aria-hidden />
          )}
        </span>
      </span>
    </Tooltip>
  );
}

/** Where a login card's 5-hour bar would be, for a login with no 5-hour window: says so instead. */
export function NoFiveHourWindow() {
  const tip = "No 5-hour window: only its week paces it";
  return (
    <Tooltip content={tip}>
      <span className="orch-sidebar-row__muted orch-usage-bar__label" aria-label={tip}>
        no 5h window
      </span>
    </Tooltip>
  );
}
