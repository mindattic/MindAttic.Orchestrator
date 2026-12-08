import type { ParamsOf, StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

export type OrgsSlice = StateOf<typeof contract, "orgs">;
export type OrgRow = OrgsSlice["orgs"][number];
export type BillingSlice = StateOf<typeof contract, "billing">;
export type OrgSwitchParams = ParamsOf<typeof contract, "cmd.orgs.switch">;
export type BillingSetParams = ParamsOf<typeof contract, "cmd.billing.set">;
export type BillingMode = BillingSetParams["mode"];

/** The two billing destinations as the picker names them (Core's BillingModes.Name). */
export const billingModes: readonly { readonly mode: BillingMode; readonly label: string; readonly note: string }[] = [
  { mode: "team", label: "Claude Team", note: "Every CLI bills its own login's seat." },
  { mode: "api", label: "API key", note: "Every CLI bills the Vault's API key. For emergencies only." },
];

/** Show's `cmd.orgs.switch` params, or undefined for the org already shown or one that isn't in the slice. */
export function switchParams(orgs: OrgsSlice | undefined, orgId: string): OrgSwitchParams | undefined {
  if (!orgs || orgId === orgs.selectedId || !orgs.orgs.some((org) => org.id === orgId)) return undefined;
  return { orgId };
}

/** An org row's line under its name: who's in it and how many of its repos need you. */
export function orgFacts(org: Pick<OrgRow, "summary" | "waiting">): string {
  return [org.summary, ...(org.waiting > 0 ? [`${String(org.waiting)} need${org.waiting === 1 ? "s" : ""} you`] : [])]
    .filter((part) => part !== "")
    .join(" · ");
}

/** What the daemon published as a destination; undefined before it publishes or for anything that isn't one. */
export function currentMode(billing: Pick<BillingSlice, "mode"> | undefined): BillingMode | undefined {
  return billing?.mode === "team" || billing?.mode === "api" ? billing.mode : undefined;
}

/**
 * The destination the picker shows chosen: the person's own pick, else what bills now. Nothing is chosen before the daemon
 * publishes, so the API key is only ever shown chosen because it bills now or because the person picked it.
 */
export function shownMode(
  billing: Pick<BillingSlice, "mode"> | undefined,
  picked: BillingMode | undefined,
): BillingMode | undefined {
  return picked ?? currentMode(billing);
}

/** Apply's `cmd.billing.set` params: only for a destination the person picked that isn't the one billing now. */
export function billingParams(
  billing: Pick<BillingSlice, "mode"> | undefined,
  picked: BillingMode | undefined,
): BillingSetParams | undefined {
  return picked === undefined || picked === currentMode(billing) ? undefined : { mode: picked };
}

/** Whether Apply asks first: switching to the API key spends API credits, so it takes a second, explicit yes. */
export function needsConfirm(params: BillingSetParams): boolean {
  return params.mode === "api";
}
