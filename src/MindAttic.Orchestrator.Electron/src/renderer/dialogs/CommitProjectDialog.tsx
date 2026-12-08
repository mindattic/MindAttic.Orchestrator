import { Button, Modal, TextArea } from "@mindattic/electron-react";
import { useEffect, useState } from "react";
import "./dialogs.css";
import { host } from "../host";
import {
  canSave,
  changedCounts,
  COMMIT_PROJECT_TIP,
  commitProjectPrompt,
  commitProjectReduce,
  commitProjectStart,
  commitProjectTitle,
  FAILED,
  messageLocked,
  saveLabel,
} from "./commit";

/**
 * WPF's CommitProjectWindow on the kit: one project's commit message, its changed-file count read on open
 * (cmd.commit.changes), and Save committing and pushing it through cmd.commit.run, its result the commitResult event.
 * Enter saves; Shift+Enter or Ctrl+Enter is a new line. It doesn't close during a run, and Save reads Close once the
 * commit landed.
 */
export function CommitProjectDialog({ project, onClose }: { readonly project: string; readonly onClose: () => void }) {
  const changes = host.useHostCall("cmd.commit.changes");
  const run = host.useHostCall("cmd.commit.run");
  const [message, setMessage] = useState("");
  const [state, setState] = useState(commitProjectStart);

  useEffect(() => {
    void changes.call({}).then((list) => {
      if (list) setState((s) => commitProjectReduce(s, { kind: "changes", count: changedCounts(list)[project] ?? null }));
    });
    // Read once, on open.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  host.useHostEvent("commitResult", (result) => {
    if (result.project === project) setState((s) => (s.running ? commitProjectReduce(s, { kind: "result", result }) : s));
  });

  const save = async () => {
    if (state.finished) {
      onClose();
      return;
    }
    if (!canSave(state, message)) return;
    setState((s) => commitProjectReduce(s, { kind: "started" }));
    const totals = await run.call({ projects: [project], message: message.trim() });
    // No result was heard: the run itself failed.
    const detail = totals?.error ?? "The commit didn't run; the log says why.";
    setState((s) =>
      s.running ? commitProjectReduce(s, { kind: "result", result: { project, outcome: FAILED, detail, ticketCreated: false } }) : s,
    );
  };

  return (
    <Modal
      open
      title={commitProjectTitle(project)}
      size="md"
      onClose={() => {
        if (!state.running) onClose();
      }}
      footer={
        <>
          <Button disabled={messageLocked(state)} onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" title={COMMIT_PROJECT_TIP} disabled={!canSave(state, message)} onClick={() => void save()}>
            {saveLabel(state)}
          </Button>
        </>
      }
    >
      <div className="orch-commit" data-testid="commit-project-dialog">
        <p className="orch-commit__header">{commitProjectPrompt(project)}</p>
        <TextArea
          aria-label="Commit message"
          rows={5}
          resize="none"
          autoFocus
          disabled={messageLocked(state)}
          value={message}
          onValueChange={setMessage}
          onKeyDown={(event) => {
            if (event.key !== "Enter" || event.nativeEvent.isComposing) return;
            if (event.shiftKey) return;
            event.preventDefault();
            if (event.ctrlKey || event.metaKey) {
              const area = event.currentTarget;
              area.setRangeText("\n", area.selectionStart, area.selectionEnd, "end");
              setMessage(area.value);
            } else void save();
          }}
        />
        <span className="orch-commit__status" role="status" data-testid="commit-project-status">
          {state.status}
        </span>
      </div>
    </Modal>
  );
}
