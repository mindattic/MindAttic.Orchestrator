import { Chip } from "@mindattic/electron-react";
import { host } from "../host";

/**
 * WPF's org switcher above the logins: every org's pill, the default first, the one shown pressed, each with its waiting
 * count. Pressing another org's pill shows it (cmd.orgs.switch, run by Core, M.ORCH-T4044).
 */
export function OrgStrip() {
  const orgs = host.useHostState("orgs");
  const switchOrg = host.useHostCall("cmd.orgs.switch");
  if (!orgs?.hasOrgs) return null;
  return (
    <div className="orch-org-strip" role="group" aria-label="Organizations">
      {orgs.orgs.map((org) => (
        <Chip
          key={org.id}
          selectable
          selected={org.id === orgs.selectedId}
          title={org.tip || org.summary || undefined}
          onSelectedChange={(selected) => {
            if (selected && org.id !== orgs.selectedId) void switchOrg.call({ orgId: org.id });
          }}
        >
          {org.badge ? `${org.name} ${org.badge}` : org.name}
        </Chip>
      ))}
    </div>
  );
}
