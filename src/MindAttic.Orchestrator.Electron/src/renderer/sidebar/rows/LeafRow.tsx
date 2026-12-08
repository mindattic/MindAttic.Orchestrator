import { Badge } from "@mindattic/electron-react";
import type { ReactNode } from "react";
import { tabStatusKind, tabStatusOf } from "../../theme/variants";
import type { Elbow, SidebarRow } from "../sidebarNodes";

/** The spine connector WPF draws left of each login's child: a tee, or the last child's "L". */
function Connector({ elbow }: { readonly elbow: Elbow }) {
  if (elbow === "none") return null;
  return <span className={`orch-elbow orch-elbow--${elbow}`} data-elbow={elbow} aria-hidden />;
}

function Leaf({ elbow, icon, label, className, title }: { readonly elbow: Elbow; readonly icon: ReactNode; readonly label: ReactNode; readonly className?: string; readonly title?: string }) {
  return (
    <span className={["orch-sidebar-row", "orch-sidebar-leaf", className].filter(Boolean).join(" ")} title={title}>
      <Connector elbow={elbow} />
      <span className="orch-sidebar-leaf__icon">{icon}</span>
      <span className="orch-sidebar-row__label">{label}</span>
    </span>
  );
}

/** A login's child: a CLI with its status badge, the General Prompt's place, "+ Add", the Agents node or one agent. */
export function LeafRow({ row }: { readonly row: Exclude<SidebarRow, { kind: "machine" | "login" }> }) {
  switch (row.kind) {
    case "cli": {
      const status = tabStatusOf(row.cli.status);
      const icon = status ? <Badge kind={tabStatusKind(status)} /> : <span className="orch-sidebar-leaf__glyph">{row.cli.kind === "chat" ? "\u{1F4AC}" : ">_"}</span>;
      return <Leaf elbow={row.elbow} icon={icon} label={row.cli.title} />;
    }
    case "generalPrompt":
      return <Leaf elbow={row.elbow} icon={<span className="orch-sidebar-leaf__glyph">{">_"}</span>} label="General Prompt" className="orch-sidebar-row--dim" title="Opens on its own for a signed-in login" />;
    case "add":
      return (
        <Leaf
          elbow={row.elbow}
          icon={<span className="orch-sidebar-leaf__glyph">+</span>}
          label="Add"
          className={row.login.addDimmed ? "orch-sidebar-row--dim" : undefined}
          title={row.login.canAdd ? `Open a new CLI for ${row.login.name}` : row.login.statusWord || "Can't open a CLI here now"}
        />
      );
    case "agents":
      return <Leaf elbow="none" icon={null} label={`Agents (${row.count.toLocaleString()})`} className="orch-sidebar-row--heading" />;
    case "agent":
      return (
        <span className="orch-sidebar-row orch-sidebar-leaf" title={row.agent.tip}>
          <span className="orch-sidebar-row__label orch-sidebar-agent__role">{row.agent.role}</span>
          <span className="orch-sidebar-row__muted orch-sidebar-row__note">{row.agent.line}</span>
        </span>
      );
  }
}
