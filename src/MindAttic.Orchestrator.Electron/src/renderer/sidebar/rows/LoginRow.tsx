import { Badge } from "@mindattic/electron-react";
import { tabStatusKind } from "../../theme/variants";
import type { SidebarLogin } from "../sidebarNodes";

/** A login's header: its lock or off badge, its name, and the last remote start's or stop's answer. */
export function LoginRow({ login }: { readonly login: SidebarLogin }) {
  const tip = [login.statusWord, login.said].filter(Boolean).join(" · ");
  return (
    <span className={login.off ? "orch-sidebar-row orch-sidebar-row--dim" : "orch-sidebar-row"} title={tip || undefined}>
      {login.locked && <Badge kind={tabStatusKind("locked")} label={login.statusWord || "Locked"} />}
      {!login.locked && login.off && <Badge kind={tabStatusKind("idle")} label={login.statusWord || "Off"} />}
      <span className="orch-sidebar-row__label orch-sidebar-login__name">{login.name}</span>
      {login.said && <span className="orch-sidebar-row__muted orch-sidebar-row__note">{login.said}</span>}
    </span>
  );
}
