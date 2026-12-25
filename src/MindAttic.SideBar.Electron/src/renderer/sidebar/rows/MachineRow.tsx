import { toast } from "@mindattic/electron-react";
import type { CSSProperties } from "react";
import type { SidebarMachine } from "../sidebarNodes";
import { waitingCountOf } from "../finder";
import { useSnoozedIds } from "../cliPrefs";
import "./machineLink.css";

/** A machine's header: its presence colour, name, and why it is greyed or what it notes, as WPF's mesh section header. */
export function MachineRow({ machine }: { readonly machine: SidebarMachine }) {
  const dim = !machine.online || machine.problem !== null;
  // M.ORCH-T5130: how many of this PC's CLIs wait on you, across everyone.
  const waiting = waitingCountOf(
    machine.logins.flatMap((login) => login.clis),
    useSnoozedIds(),
  );
  const note = machine.problem ?? machine.note ?? machine.mirror;
  const colour = { ["--orch-machine-colour" as string]: machine.colour ?? "var(--ma-muted)" } as CSSProperties;
  return (
    <span className={dim ? "orch-sidebar-row orch-sidebar-row--dim" : "orch-sidebar-row"} title={note ?? undefined}>
      <span className="orch-sidebar-machine__dot" style={colour} aria-hidden />
      <span className="orch-sidebar-row__label orch-sidebar-machine__name">{machine.name}</span>
      {machine.isThis && <span className="orch-sidebar-row__muted">this PC</span>}
      {machine.keeper && (
        <span
          className="orch-sidebar-row__muted orch-sidebar-row__note"
          title={`${machine.keeper}'s own machine, lending ${machine.lending ? "on" : "off"}. It shows only its CLIs on the org's repos and the logins they lend.`}
        >
          {`kept by ${machine.keeper} · lending ${machine.lending ? "on" : "off"}`}
        </span>
      )}
      {machine.isThis && waiting > 0 && (
        <span
          className="orch-machine-waiting"
          title="CLIs waiting on you, across everyone"
        >{`${String(waiting)} waiting`}</span>
      )}
      {note && <span className="orch-sidebar-row__muted orch-sidebar-row__note">{note}</span>}
      {/* M.ORCH-T5206: a slow link to this peer, or on this PC a VPN-lowered packet size with its admin fix to copy. */}
      {machine.link && (
        <span
          className="orch-machine-link"
          title={machine.linkFix ? `${machine.link}. As administrator: ${machine.linkFix}` : machine.link}
        >
          {machine.link}
        </span>
      )}
      {machine.link && machine.linkFix && <CopyFix fix={machine.linkFix} />}
    </span>
  );
}

/** Puts the admin fix on the clipboard. */
function CopyFix({ fix }: { readonly fix: string }) {
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(fix);
      toast({ kind: "success", title: "Copied", message: "Run it in an administrator terminal." });
    } catch {
      toast({ kind: "warning", title: "Not copied", message: "The clipboard couldn't be written." });
    }
  };
  return (
    <button
      type="button"
      className="orch-machine-link__copy"
      title={`Copy the fix: ${fix}`}
      aria-label="Copy the fix"
      onClick={(event) => {
        event.stopPropagation();
        void copy();
      }}
    >
      Copy fix
    </button>
  );
}
