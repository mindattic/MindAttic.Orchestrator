import type { CSSProperties } from "react";
import type { SidebarMachine } from "../sidebarNodes";

/** A machine's header: its presence colour, name, and why it is greyed or what it notes, as WPF's mesh section header. */
export function MachineRow({ machine }: { readonly machine: SidebarMachine }) {
  const dim = !machine.online || machine.problem !== null;
  const note = machine.problem ?? machine.note ?? machine.mirror;
  const colour = { ["--orch-machine-colour" as string]: machine.colour ?? "var(--ma-muted)" } as CSSProperties;
  return (
    <span className={dim ? "orch-sidebar-row orch-sidebar-row--dim" : "orch-sidebar-row"} title={note ?? undefined}>
      <span className="orch-sidebar-machine__dot" style={colour} aria-hidden />
      <span className="orch-sidebar-row__label orch-sidebar-machine__name">{machine.name}</span>
      {machine.isThis && <span className="orch-sidebar-row__muted">this PC</span>}
      {note && <span className="orch-sidebar-row__muted orch-sidebar-row__note">{note}</span>}
    </span>
  );
}
