import type { UsageWindow } from "./loginCards";

/** Another provider's own limits as its CLI last reported them (M.ORCH-T5626). */
export interface ProviderUsageRow {
  /** "Codex", as Core names the provider. */
  readonly provider: string;
  readonly fiveHour: UsageWindow;
  readonly weekly: UsageWindow;
}

/** What UiHost's `providerUsage` state holds: every provider but Claude that reports a limit, and the cap their CLIs hold at. */
export interface ProviderUsageState {
  /** The ProviderCapPercent setting; null when nothing holds them. */
  readonly capPercent: number | null;
  readonly providers: readonly ProviderUsageRow[];
}
