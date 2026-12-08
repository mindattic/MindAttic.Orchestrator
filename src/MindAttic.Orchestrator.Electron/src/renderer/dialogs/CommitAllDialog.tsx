import { Button, Modal, ProgressBar, TextArea } from "@mindattic/electron-react";
import { useEffect, useRef, useState } from "react";
import "./dialogs.css";
import { host } from "../host";
import {
  canCommitAll,
  COMMIT_ALL_PROMPT,
  COMMIT_ALL_TITLE,
  commitAllLabel,
  commitAllMessage,
  commitAllReduce,
  commitAllStart,
} from "./commit";

/** A commit run's output: read-only, no wrapping, kept scrolled to its end. */
export function CommitLog({ lines }: { readonly lines: readonly string[] }) {
  const log = useRef<HTMLPreElement>(null);
  useEffect(() => {
    const element = log.current;
    if (element) element.scrollTop = element.scrollHeight;
  }, [lines]);
  return (
    <pre className="orch-commit__log" ref={log} data-testid="commit-log">
      {lines.join("\n")}
    </pre>
  );
}

/**
 * WPF's CommitAllWindow on the kit: one message (blank is the default one) for every project with changes, run through
 * cmd.commit.all with each printed line a commitLine event; the button reads Close once the run is over, and the dialog
 * doesn't close during one.
 */
export function CommitAllDialog({ onClose }: { readonly onClose: () => void }) {
  const all = host.useHostCall("cmd.commit.all");
  const [message, setMessage] = useState("");
  const [run, setRun] = useState(commitAllStart);

  host.useHostEvent("commitLine", ({ line }) => {
    setRun((r) => (r.running ? commitAllReduce(r, { kind: "line", line }) : r));
  });

  const commit = async () => {
    if (run.finished) {
      onClose();
      return;
    }
    if (!canCommitAll(run)) return;
    const text = commitAllMessage(message);
    setRun((r) => commitAllReduce(r, { kind: "started", message: text }));
    const exitCode = await all.call(text === null ? {} : { message: text });
    setRun((r) =>
      commitAllReduce(exitCode === undefined ? commitAllReduce(r, { kind: "error", message: "The run didn't start; the log says why." }) : r, {
        kind: "done",
        exitCode: exitCode ?? 1,
      }),
    );
  };

  return (
    <Modal
      open
      title={COMMIT_ALL_TITLE}
      size="lg"
      onClose={() => {
        if (!run.running) onClose();
      }}
      footer={
        <>
          <Button disabled={run.running} onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" disabled={!canCommitAll(run)} onClick={() => void commit()}>
            {commitAllLabel(run)}
          </Button>
        </>
      }
    >
      <div className="orch-commit" data-testid="commit-all-dialog">
        <p className="orch-commit__header">{COMMIT_ALL_PROMPT}</p>
        <TextArea
          aria-label="Commit message"
          rows={3}
          resize="none"
          disabled={run.running || run.finished}
          value={message}
          onValueChange={setMessage}
        />
        {run.running ? <ProgressBar label="Committing and pushing" /> : null}
        <CommitLog lines={run.lines} />
      </div>
    </Modal>
  );
}
