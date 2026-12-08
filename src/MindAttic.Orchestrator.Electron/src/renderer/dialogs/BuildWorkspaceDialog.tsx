import { Button, Modal, ProgressBar } from "@mindattic/electron-react";
import { useEffect, useRef } from "react";
import "./dialogs.css";
import { askAppsTitle, buildHeader, buildTitle, type BuildState } from "./welcome";

/**
 * WPF's BuildWorkspaceWindow on the kit: "Cloning into {folder}", a bar that runs until the build is done, the log (no
 * wrapping, kept scrolled to its end), the apps question as a modal over it (Esc or close answer no), and the button that
 * reads Working… until it's done, then Open the dashboard (or Close after a failure). `state` comes from buildReduce over
 * the build's events (Core sends them once it runs the build, M.ORCH-T4058).
 */
export function BuildWorkspaceDialog({
  folder,
  state,
  onAnswer,
  onClose,
}: {
  readonly folder: string;
  readonly state: BuildState;
  readonly onAnswer: (yes: boolean) => void;
  readonly onClose: (succeeded: boolean) => void;
}) {
  const log = useRef<HTMLPreElement>(null);
  useEffect(() => {
    const element = log.current;
    if (element) element.scrollTop = element.scrollHeight;
  }, [state.lines]);

  const close = () => {
    if (state.askApps) onAnswer(false);
    if (!state.working) onClose(state.succeeded);
  };

  return (
    <>
      <Modal
        open
        title={buildTitle}
        size="lg"
        onClose={close}
        footer={
          <Button variant="primary" disabled={state.working} onClick={() => { onClose(state.succeeded); }}>
            {state.button}
          </Button>
        }
      >
        <div className="orch-build" data-testid="build-workspace-dialog">
          <p className="orch-build__header">{buildHeader(folder)}</p>
          <ProgressBar label="Building the workspace" value={state.working ? undefined : 100} />
          <pre className="orch-build__log" ref={log}>
            {state.lines.join("\n")}
          </pre>
        </div>
      </Modal>
      {state.askApps ? (
        <Modal
          open
          title={askAppsTitle(state.askApps)}
          size="sm"
          onClose={() => { onAnswer(false); }}
          footer={
            <>
              <Button onClick={() => { onAnswer(false); }}>No</Button>
              <Button variant="primary" onClick={() => { onAnswer(true); }}>
                Yes
              </Button>
            </>
          }
        >
          <p>{state.askApps.join(", ")}</p>
        </Modal>
      ) : null}
    </>
  );
}
