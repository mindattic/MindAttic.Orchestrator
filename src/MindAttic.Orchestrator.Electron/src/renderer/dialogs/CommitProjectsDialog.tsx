import { Button, Modal, ProgressBar, TextArea, TreeView, toast, treeFromPaths } from "@mindattic/electron-react";
import { useEffect, useState, useSyncExternalStore } from "react";
import "./dialogs.css";
import { host } from "../host";
import { CommitAllDialog, CommitLog } from "./CommitAllDialog";
import { CommitProjectDialog } from "./CommitProjectDialog";
import {
  canCommit,
  canPickChanged,
  changedCounts,
  clearPicks,
  COMMIT_PROJECTS_HEADER,
  COMMIT_PROJECTS_TIP,
  COMMIT_PROJECTS_TITLE,
  commitLabel,
  commitRunReduce,
  commitRunStart,
  leafLabel,
  onThisMachine,
  PICK_CHANGED_TIP,
  pickChanged,
  STILL_PUSHING,
  type ChangedCounts,
} from "./commit";
import { groupKeys, pickedRepos, projectTip } from "./openProject";

/** The commit dialog shown: Commit and push projects, Commit + push all, or one project's Commit…. */
type Shown = { readonly kind: "projects" } | { readonly kind: "all" } | { readonly kind: "project"; readonly name: string };

let shown: Shown | undefined;
/** The Git menu's ask the host hasn't answered yet: `all` is Commit + push all dirty projects…. */
let asked: { readonly all: boolean } | undefined;
const listeners = new Set<() => void>();
const notify = () => {
  for (const listener of listeners) listener();
};
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};
const show = (next: Shown | undefined) => {
  shown = next;
  notify();
};

/** The Git menu's Commit and push projects… (or, with `all`, Commit + push all dirty projects…): cmd.commit.start says which dialog. */
export const startCommit = (all = false): void => {
  asked = { all };
  notify();
};

/** A project's Commit…: shows Commit project for the roster project `name`. */
export const openCommitProjectDialog = (name: string): void => {
  show({ kind: "project", name });
};

/** Mounts the commit dialogs, and opens the one cmd.commit.start's host instruction names; rendered once inside the shell. */
export function CommitDialogsHost() {
  const dialog = useSyncExternalStore(subscribe, () => shown);
  const ask = useSyncExternalStore(subscribe, () => asked);
  const start = host.useHostCall("cmd.commit.start");
  useEffect(() => {
    if (!ask) return;
    void start.call(ask.all ? { all: true } : {}).then((instruction) => {
      if (instruction?.kind === "showCommitAll") show({ kind: "all" });
      else if (instruction?.kind === "showCommitProjects") show({ kind: "projects" });
    });
    // Only a new ask sends; the call's own state changing doesn't.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ask]);
  const close = () => {
    show(undefined);
  };
  if (dialog?.kind === "projects") return <CommitProjectsDialog onClose={close} />;
  if (dialog?.kind === "all") return <CommitAllDialog onClose={close} />;
  if (dialog?.kind === "project") return <CommitProjectDialog key={dialog.name} project={dialog.name} onClose={close} />;
  return null;
}

/**
 * WPF's CommitProjectsWindow on the kit: a check-box tree of the projects with a folder here grouped by ".", each with
 * its changed-file count (cmd.commit.changes, read on open and again after a run), one message for all the picks, and
 * the run's output: cmd.commit.run commits and pushes them, each result a commitResult event. It doesn't close during a run.
 */
export function CommitProjectsDialog({ onClose }: { readonly onClose: () => void }) {
  const projects = onThisMachine(host.useHostState("projects")?.projects ?? []);
  const changes = host.useHostCall("cmd.commit.changes");
  const commitRun = host.useHostCall("cmd.commit.run");
  const [counts, setCounts] = useState<ChangedCounts>({});
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [expanded, setExpanded] = useState<ReadonlySet<string> | undefined>(undefined);
  const [message, setMessage] = useState("");
  const [run, setRun] = useState(() => commitRunStart());

  const readCounts = () => {
    void changes.call({}).then((list) => {
      if (list) setCounts(changedCounts(list));
    });
  };
  useEffect(() => {
    readCounts();
    // Read on open; a run reads them again itself.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  host.useHostEvent("commitResult", (result) => {
    setRun((r) => (r.busy ? commitRunReduce(r, { kind: "result", result }) : r));
  });

  const nodes = treeFromPaths(projects, (p) => p.name);
  const picks = pickedRepos(projects, checked);

  const commit = async () => {
    if (!canCommit(run.busy, picks.length, message)) return;
    setRun((r) => commitRunReduce(r, { kind: "started", count: picks.length }));
    const totals = await commitRun.call({ projects: picks.map((p) => p.name), message: message.trim() });
    setRun((r) =>
      commitRunReduce(totals ? r : commitRunReduce(r, { kind: "error", message: "The run didn't start; the log says why." }), {
        kind: "done",
        totals,
      }),
    );
    readCounts();
  };

  return (
    <Modal
      open
      title={COMMIT_PROJECTS_TITLE}
      size="lg"
      onClose={() => {
        if (run.busy) toast({ kind: "info", message: STILL_PUSHING });
        else onClose();
      }}
      footer={
        <>
          <Button title={PICK_CHANGED_TIP} disabled={run.busy || !canPickChanged(counts)} onClick={() => { setChecked(pickChanged(projects, counts)); }}>
            Pick changed
          </Button>
          <Button disabled={run.busy || checked.size === 0} onClick={() => { setChecked(clearPicks()); }}>
            Clear
          </Button>
          <Button
            variant="primary"
            title={COMMIT_PROJECTS_TIP}
            disabled={!canCommit(run.busy, picks.length, message)}
            onClick={() => void commit()}
          >
            {commitLabel(picks.length)}
          </Button>
        </>
      }
    >
      <div className="orch-commit" data-testid="commit-projects-dialog">
        <p className="orch-commit__header">{COMMIT_PROJECTS_HEADER}</p>
        <TreeView
          className="orch-commit__tree"
          label="Projects"
          nodes={nodes}
          checkboxes
          checkedKeys={checked}
          onCheckedChange={(keys) => {
            if (!run.busy) setChecked(new Set(keys));
          }}
          expandedKeys={expanded ?? groupKeys(nodes)}
          onExpandedChange={setExpanded}
          renderNode={(node) => (
            <span title={node.data ? projectTip(node.data) : undefined}>
              {node.children ? node.label : leafLabel(node.label, counts[node.key])}
            </span>
          )}
        />
        <TextArea
          aria-label="Commit message"
          placeholder="Commit message"
          rows={3}
          resize="none"
          disabled={run.busy}
          value={message}
          onValueChange={setMessage}
        />
        {run.busy ? <ProgressBar label="Committing and pushing" /> : null}
        <CommitLog lines={run.lines} />
      </div>
    </Modal>
  );
}
