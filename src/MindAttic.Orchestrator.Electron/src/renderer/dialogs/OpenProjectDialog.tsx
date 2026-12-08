import { Button, Modal, Textbox, TreeView, toast, treeFromPaths } from "@mindattic/electron-react";
import { useState, useSyncExternalStore } from "react";
import "./dialogs.css";
import { parseRoute } from "../../shared/deeplink";
import { host } from "../host";
import { defaultLogin } from "./newCli";
import {
  emptyText,
  filterRepos,
  GENERAL_PROMPT_TIP,
  generalPromptKey,
  groupKeys,
  openProblem,
  openProjectHint,
  openProjectNodes,
  openProjectParams,
  pickedRepos,
  REFRESH_TIP,
} from "./openProject";

/** The login Open Project is open for: an email, "" for the login shown (or the first that can open one), undefined when shut. */
let openFor: string | undefined;
const listeners = new Set<() => void>();
const setOpenFor = (email: string | undefined) => {
  openFor = email;
  for (const listener of listeners) listener();
};
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

/** Shows Open Project for `email` (a login menu's Open Project…), or for the login shown (Projects > Open Project…). */
export const openOpenProjectDialog = (email?: string): void => {
  setOpenFor(email ?? "");
};

/** Mounts Open Project while it's open; rendered once inside the shell so it has the host's context. */
export function OpenProjectDialogHost() {
  const email = useSyncExternalStore(subscribe, () => openFor);
  return email === undefined ? null : <OpenProjectDialog email={email} onClose={() => { setOpenFor(undefined); }} />;
}

/** The login the shell shows: the login route's email, else "". */
function shownLogin(): string {
  const route = parseRoute(window.location.hash);
  return route?.kind === "login" ? route.email : "";
}

/**
 * WPF's OpenProjectWindow on the kit: a filter (3+ characters narrows by name), then a check-box tree of General Prompt, a
 * divider and the repos grouped by "."; Add opens every ticked repo on this login through cmd.cli.new (Claude, a terminal).
 * General Prompt and Refresh wait on Core (M.ORCH-T4053) and say so.
 */
export function OpenProjectDialog({ email, onClose }: { readonly email: string; readonly onClose: () => void }) {
  const logins = host.useHostState("logins")?.logins ?? [];
  const repos = host.useHostState("repos")?.repos ?? [];
  const start = host.useHostCall("cmd.cli.new");
  const [filter, setFilter] = useState("");
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [expanded, setExpanded] = useState<ReadonlySet<string> | undefined>(undefined);

  const wanted = email || shownLogin();
  const login = logins.find((l) => l.email.toLowerCase() === wanted.toLowerCase()) ?? logins.find((l) => l.email === defaultLogin(logins));
  const shown = filterRepos(repos, filter);
  const nodes = openProjectNodes(treeFromPaths(shown, (r) => r.name));
  const allGroups = groupKeys(nodes);
  const picks = pickedRepos(repos, checked);
  const problem = openProblem(login) ?? (picks.length === 0 ? "Tick a repo to open." : undefined);

  const add = async () => {
    if (problem || !login || start.loading) return;
    onClose();
    for (const repo of picks) {
      const started = await start.call(openProjectParams(login.email, repo));
      if (started === false) toast({ kind: "warning", message: `${repo.name} didn't start; the log says why.` });
    }
  };

  return (
    <Modal
      open
      title="Open Project"
      size="md"
      onClose={onClose}
      footer={
        <>
          <span className="orch-newcli__problem" role="status" data-testid="open-project-problem">
            {start.error?.message ?? problem ?? ""}
          </span>
          <Button disabled title={REFRESH_TIP}>
            Refresh
          </Button>
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={problem !== undefined || start.loading} onClick={() => void add()}>
            Add
          </Button>
        </>
      }
    >
      <div className="orch-open-project" data-testid="open-project-dialog">
        <div className="orch-open-project__header">
          <span className="orch-open-project__hint">{openProjectHint(login?.displayName)}</span>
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
          onCheckedChange={(keys) => { setChecked(new Set([...keys].filter((k) => k !== generalPromptKey))); }}
          expandedKeys={expanded ?? allGroups}
          onExpandedChange={setExpanded}
          renderNode={(node) => <span title={node.key === generalPromptKey ? GENERAL_PROMPT_TIP : node.data?.path}>{node.label}</span>}
        />
        {shown.length === 0 ? <p className="orch-open-project__empty">{emptyText(repos.length)}</p> : null}
      </div>
    </Modal>
  );
}
