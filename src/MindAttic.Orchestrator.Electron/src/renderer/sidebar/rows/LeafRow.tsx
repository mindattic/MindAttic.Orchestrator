import { Badge, confirm } from "@mindattic/electron-react";
import type { MouseEvent, ReactNode } from "react";
import { host } from "../../host";
import { tabStatusKind, tabStatusOf } from "../../theme/variants";
import { peerCliParams, type Elbow, type SidebarCli, type SidebarMachine, type SidebarRow } from "../sidebarNodes";
import { PresenceMarks } from "./PresenceMarks";

/** The spine connector WPF draws left of each login's child: a tee, or the last child's "L". */
function Connector({ elbow }: { readonly elbow: Elbow }) {
  if (elbow === "none") return null;
  return <span className={`orch-elbow orch-elbow--${elbow}`} data-elbow={elbow} aria-hidden />;
}

function Leaf({
  elbow,
  icon,
  label,
  className,
  title,
  trailing,
}: {
  readonly elbow: Elbow;
  readonly icon: ReactNode;
  readonly label: ReactNode;
  readonly className?: string;
  readonly title?: string;
  readonly trailing?: ReactNode;
}) {
  return (
    <span className={["orch-sidebar-row", "orch-sidebar-leaf", className].filter(Boolean).join(" ")} title={title}>
      <Connector elbow={elbow} />
      <span className="orch-sidebar-leaf__icon">{icon}</span>
      <span className="orch-sidebar-row__label">{label}</span>
      {trailing}
    </span>
  );
}

/** Another machine's CLI Stop, as WPF's mesh CLI row: ends it there through its gateway after a confirm. */
function PeerStop({ machine, cli }: { readonly machine: SidebarMachine; readonly cli: SidebarCli }) {
  const stop = host.useHostCall("cmd.mesh.stopOnPeer");
  const onClick = async (event: MouseEvent) => {
    event.stopPropagation();
    const ok = await confirm({
      title: "Stop CLI",
      message: `Stop ${cli.title} on ${machine.name}?`,
      confirmLabel: "Stop",
    });
    if (ok) await stop.call(peerCliParams(machine, cli));
  };
  return (
    <button
      type="button"
      className="orch-sidebar-leaf__action"
      title={`Stop ${cli.title} on ${machine.name}`}
      aria-label={`Stop ${cli.title} on ${machine.name}`}
      disabled={stop.loading}
      onClick={(event) => void onClick(event)}
    >
      {"\u2715"}
    </button>
  );
}

/** A CLI's or chat's other-node presence marks, from the presence slice. */
function CliMarks({ tabId }: { readonly tabId: string }) {
  const presence = host.useHostState("presence");
  return <PresenceMarks marks={presence?.viewers[tabId]} />;
}

/** A login's child: a CLI or chat with its status badge, the General Prompt's place, "+ Add", the Agents node or one agent. */
export function LeafRow({ row }: { readonly row: Exclude<SidebarRow, { kind: "machine" | "login" }> }) {
  switch (row.kind) {
    case "cli": {
      const status = tabStatusOf(row.cli.status);
      const peerChat = !row.machine.isThis && row.cli.kind === "chat";
      const icon = status ? (
        <Badge kind={tabStatusKind(status)} />
      ) : (
        <span className="orch-sidebar-leaf__glyph">{row.cli.kind === "chat" ? "\u{1F4AC}" : ">_"}</span>
      );
      const trailing = (
        <>
          <CliMarks tabId={row.cli.tabId} />
          {!row.machine.isThis && !peerChat && <PeerStop machine={row.machine} cli={row.cli} />}
        </>
      );
      return (
        <Leaf
          elbow={row.elbow}
          icon={icon}
          label={row.cli.title}
          title={
            row.machine.isThis
              ? undefined
              : peerChat
                ? `${row.cli.title} is a chat on ${row.machine.name}; it opens here through the mesh`
                : `Open ${row.cli.title} on ${row.machine.name} here`
          }
          className={peerChat ? "orch-sidebar-row--dim" : undefined}
          trailing={trailing}
        />
      );
    }
    case "chat": {
      const status = tabStatusOf(row.chat.status);
      const chatMark = (
        <span className="orch-sidebar-leaf__glyph" aria-label="Chat">
          {"\u{1F4AC}"}
        </span>
      );
      return (
        <Leaf
          elbow={row.elbow}
          icon={status ? <Badge kind={tabStatusKind(status)} /> : chatMark}
          label={row.chat.title}
          className={row.chat.status === "unavailable" ? "orch-sidebar-row--dim" : undefined}
          title={row.chat.cwd}
          trailing={
            <>
              {status && chatMark}
              <CliMarks tabId={row.chat.chatId} />
            </>
          }
        />
      );
    }
    case "generalPrompt":
      return (
        <Leaf
          elbow={row.elbow}
          icon={<span className="orch-sidebar-leaf__glyph">{">_"}</span>}
          label="General Prompt"
          className="orch-sidebar-row--dim"
          title="Opens on its own for a signed-in login"
        />
      );
    case "add":
      return (
        <Leaf
          elbow={row.elbow}
          icon={<span className="orch-sidebar-leaf__glyph">+</span>}
          label="Add"
          className={row.login.addDimmed ? "orch-sidebar-row--dim" : undefined}
          title={
            row.login.canAdd
              ? row.machine.isThis
                ? `Open a new CLI for ${row.login.name}`
                : `Start a CLI for ${row.login.name} on ${row.machine.name}`
              : row.login.statusWord || "Can't open a CLI here now"
          }
        />
      );
    case "agents":
      return (
        <Leaf
          elbow="none"
          icon={null}
          label={`Agents (${row.count.toLocaleString()})`}
          className="orch-sidebar-row--heading"
        />
      );
    case "agent":
      return (
        <span className="orch-sidebar-row orch-sidebar-leaf" title={row.agent.tip}>
          <span className="orch-sidebar-row__label orch-sidebar-agent__role">{row.agent.role}</span>
          <span className="orch-sidebar-row__muted orch-sidebar-row__note">{row.agent.line}</span>
        </span>
      );
  }
}
