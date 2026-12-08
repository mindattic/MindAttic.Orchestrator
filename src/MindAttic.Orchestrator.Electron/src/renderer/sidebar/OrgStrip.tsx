import { Chip } from "@mindattic/electron-react";
import { host } from "../host";
import { WPF_ONLY_TIP } from "./loginCards";

/**
 * WPF's org switcher above the logins: every org's pill, the default first, the one shown pressed, each with its waiting
 * count. Switching waits for Core to run cmd.orgs.switch (M.ORCH-T4044), so the pills show but don't switch here yet.
 */
export function OrgStrip() {
  const orgs = host.useHostState("orgs");
  if (!orgs?.hasOrgs) return null;
  return (
    <div className="orch-org-strip" role="group" aria-label="Organizations">
      {orgs.orgs.map((org) => (
        <Chip key={org.id} selectable selected={org.id === orgs.selectedId} disabled title={[org.tip || org.summary, WPF_ONLY_TIP].filter(Boolean).join("\n")}>
          {org.badge ? `${org.name} ${org.badge}` : org.name}
        </Chip>
      ))}
    </div>
  );
}
