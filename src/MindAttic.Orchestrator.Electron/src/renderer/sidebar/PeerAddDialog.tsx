import { Button, Modal, Textbox, TreeView, toast, treeFromPaths } from "@mindattic/electron-react";
import { useState, useSyncExternalStore } from "react";
import "../dialogs/dialogs.css";
import { host } from "../host";
import { emptyText, filterRepos, groupKeys, pickedRepos } from "../dialogs/openProject";
import { peerAddHint, startOnPeerParams, type SidebarLogin, type SidebarMachine } from "./sidebarNodes";

interface PeerAdd {
  readonly machine: SidebarMachine;
  readonly login: SidebarLogin;
}

let openFor: PeerAdd | undefined;
const listeners = new Set<() => void>();
const setOpenFor = (next: PeerAdd | undefined) => {
  openFor = next;
  for (const listener of listeners) listener();
};
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

/** Shows another machine's "+ Add" for `login` there. */
export const openPeerAddDialog = (machine: SidebarMachine, login: SidebarLogin): void => {
  setOpenFor({ machine, login });
};

/** Mounts the dialog while it's open; rendered once inside the shell so it has the host's context. */
export function PeerAddDialogHost() {
  const open = useSyncExternalStore(subscribe, () => openFor);
  return open ? (
    <PeerAddDialog
      machine={open.machine}
      login={open.login}
      onClose={() => {
        setOpenFor(undefined);
      }}
    />
  ) : null;
}

/**
 * WPF's remote Add window (OpenProjectWindow titled "Start on {machine}"): the roster's repos, cloned here or not (that
 * machine clones one it lacks), each ticked one started there on the login through cmd.mesh.startOnPeer; its answer shows
 * under the login in the sidebar.
 */
export function PeerAddDialog({
  machine,
  login,
  onClose,
}: {
  readonly machine: SidebarMachine;
  readonly login: SidebarLogin;
  readonly onClose: () => void;
}) {
  const repos = host.useHostState("repos")?.repos ?? [];
  const start = host.useHostCall("cmd.mesh.startOnPeer");
  const [filter, setFilter] = useState("");
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [expanded, setExpanded] = useState<ReadonlySet<string> | undefined>(undefined);

  const shown = filterRepos(repos, filter);
  const nodes = treeFromPaths(shown, (r) => r.name);
  const picks = pickedRepos(repos, checked);
  const problem = picks.length === 0 ? "Tick a repo to start." : undefined;

  const add = async () => {
    if (problem || start.loading) return;
    onClose();
    for (const repo of picks) {
      const started = await start.call(startOnPeerParams(machine, login, repo.name));
      if (started === false)
        toast({
          kind: "warning",
          message: `${repo.name} didn't start on ${machine.name}; its line in the sidebar says why.`,
        });
    }
  };

  return (
    <Modal
      open
      title={`Start on ${machine.name}`}
      size="md"
      onClose={onClose}
      footer={
        <>
          <span className="orch-newcli__problem" role="status" data-testid="peer-add-problem">
            {start.error?.message ?? problem ?? ""}
          </span>
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={problem !== undefined || start.loading} onClick={() => void add()}>
            Add
          </Button>
        </>
      }
    >
      <div className="orch-open-project" data-testid="peer-add-dialog">
        <div className="orch-open-project__header">
          <span className="orch-open-project__hint">{peerAddHint(machine, login)}</span>
          <Textbox
            aria-label="Filter"
            placeholder="Filter…"
            title="3 or more characters narrows the list to repos whose name contains it (case-insensitive)"
            clearable
            value={filter}
            onValueChange={(text) => {
              setFilter(text);
              setExpanded(undefined);
            }}
          />
        </div>
        <TreeView
          className="orch-open-project__tree"
          label="Projects"
          nodes={nodes}
          checkboxes
          checkedKeys={checked}
          onCheckedChange={(keys) => {
            setChecked(new Set(keys));
          }}
          expandedKeys={expanded ?? groupKeys(nodes)}
          onExpandedChange={setExpanded}
          renderNode={(node) => <span title={node.data?.path}>{node.label}</span>}
        />
        {shown.length === 0 ? <p className="orch-open-project__empty">{emptyText(repos.length)}</p> : null}
      </div>
    </Modal>
  );
}
