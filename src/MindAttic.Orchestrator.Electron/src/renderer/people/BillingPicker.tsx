import { Button, confirm, Radio, RadioGroup } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { billingModes, billingParams, needsConfirm, shownMode, type BillingMode } from "./orgsBilling";
import "./people.css";

/**
 * The billing destination picker: who every CLI bills now (the billing slice's headline, detail and each CLI's own line) and
 * the two destinations, Claude Team and the Vault's API key. Picking one changes nothing; only Apply runs cmd.billing.set,
 * and for the API key only after a confirm, so the API key is never chosen on its own (Core's BillingModel picks nothing
 * either). Before the daemon publishes, neither is shown chosen.
 */
export function BillingPicker() {
  const billing = host.useHostState("billing");
  const [picked, setPicked] = useState<BillingMode | undefined>(undefined);
  const setBilling = host.useHostCall("cmd.billing.set");
  const params = billingParams(billing, picked);
  const apply = async () => {
    if (!params) return;
    if (needsConfirm(params)) {
      const ok = await confirm({
        title: "Bill the API key?",
        message:
          "Every CLI will bill the Vault's API key in API credits until you switch back to Claude Team. Use it for emergencies only.",
        confirmLabel: "Bill the API key",
      });
      if (!ok) return;
    }
    if (await setBilling.call(params)) setPicked(undefined);
  };
  return (
    <div className="orch-people" data-testid="billing-picker">
      {billing?.headline && <p>{billing.headline}</p>}
      {billing?.detail && <p className="orch-people__muted">{billing.detail}</p>}
      <RadioGroup
        aria-label="Billing destination"
        value={shownMode(billing, picked) ?? null}
        onValueChange={(value) => {
          setPicked(billingModes.find((entry) => entry.mode === value)?.mode);
        }}
      >
        {billingModes.map((entry) => (
          <Radio key={entry.mode} value={entry.mode}>
            {entry.label}: <span className="orch-people__muted">{entry.note}</span>
          </Radio>
        ))}
      </RadioGroup>
      <div className="orch-people__row">
        <Button variant="primary" disabled={!params || setBilling.loading} onClick={() => void apply()}>
          Apply
        </Button>
      </div>
      {billing?.clis.map((line) => (
        <span key={line} className="orch-people__facts">
          {line}
        </span>
      ))}
    </div>
  );
}
