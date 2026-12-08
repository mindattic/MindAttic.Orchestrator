import { Badge, Button, Modal } from "@mindattic/electron-react";
import { navigateTo } from "@mindattic/electron-shell";
import { host } from "../host";
import { BillingPicker } from "./BillingPicker";
import { orgFacts, switchParams } from "./orgsBilling";
import "./people.css";

/**
 * Settings > Organizations and billing: every org from the orgs slice, the default first, with who's in it and how many of
 * its repos need you; Show switches the dashboard to it (cmd.orgs.switch, the same call as the sidebar's org pills). Under
 * them, the billing destination picker.
 */
export function OrganizationsDialog() {
  const orgs = host.useHostState("orgs");
  const switchOrg = host.useHostCall("cmd.orgs.switch");
  const close = () => {
    navigateTo("/");
  };
  return (
    <Modal
      open
      onClose={close}
      title="Organizations and billing"
      size="lg"
      footer={<Button onClick={close}>Close</Button>}
    >
      <div className="orch-people" data-testid="organizations-dialog">
        <div className="orch-people__section">ORGANIZATIONS</div>
        {(orgs?.orgs ?? []).map((org) => {
          const params = switchParams(orgs, org.id);
          return (
            <div key={org.id} className="orch-people__row" title={org.tip || undefined}>
              <div className="orch-people__who">
                <span className="orch-people__name">{org.name}</span>
                <span className="orch-people__facts">{orgFacts(org)}</span>
              </div>
              {params ? (
                <Button
                  disabled={switchOrg.loading}
                  aria-label={`Show ${org.name}`}
                  onClick={() => void switchOrg.call(params)}
                >
                  Show
                </Button>
              ) : (
                <Badge>Shown</Badge>
              )}
            </div>
          );
        })}
        <div className="orch-people__section">BILLING</div>
        <BillingPicker />
      </div>
    </Modal>
  );
}
