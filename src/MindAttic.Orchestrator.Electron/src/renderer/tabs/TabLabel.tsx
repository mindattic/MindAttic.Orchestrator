import type { CSSProperties } from "react";
import { blinkPhase, blinks, blinkTiming, type TabEntry } from "./tabStrip";

/** A tab's name; it blinks while the CLI waits on you, at the tab's own phase, and is muted while the CLI is disabled. */
export function TabLabel({ tab }: { readonly tab: TabEntry }) {
  const className = ["orch-tab-label", blinks(tab) && "orch-tab-label--blink", tab.status === "disabled" && "orch-tab-label--disabled"].filter(Boolean).join(" ");
  const style = blinks(tab)
    ? ({
        ["--orch-blink-period" as string]: `${String(blinkTiming.periodMs)}ms`,
        animationDelay: `${String(-Math.round(blinkPhase(tab.id) * blinkTiming.periodMs))}ms`,
      } as CSSProperties)
    : undefined;
  return (
    <span className={className} style={style}>
      {tab.title}
    </span>
  );
}
