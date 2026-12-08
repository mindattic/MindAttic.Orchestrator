import { Badge, Button, Card, Checkbox, Modal, Textbox, openFile } from "@mindattic/electron-react";
import { useState } from "react";
import "./dialogs.css";
import {
  isRepoName,
  welcomeCloseLabel,
  welcomeHeading,
  welcomeIntro,
  welcomeSteps,
  workspacePickerTitle,
  type WelcomeStatus,
  type WelcomeStepId,
} from "./welcome";

/** What each step's button does; a step without one shows disabled. Each resolves a note of its own to show, or "" for the slice's. */
export interface WelcomeActions {
  readonly recheck?: () => void;
  readonly installTools?: () => Promise<string>;
  readonly signIn?: (email: string) => Promise<string>;
  readonly connectGitHub?: () => Promise<string>;
  /** Start an empty one: the folder picked in the native picker. */
  readonly startWorkspace?: (folder: string) => Promise<string>;
  /** MindAttic's, or one already here…: clone MindAttic's workspace or point at an existing one. */
  readonly chooseWorkspace?: () => Promise<string>;
  readonly createRepo?: (repo: { name: string; description: string; isPrivate: boolean }) => Promise<string>;
}

/**
 * WPF's WelcomeWindow on the kit: a new user's first run, its five steps as cards (a done or to-do light, what it means
 * now and the one button that does it), Recheck, and Open the dashboard or Skip for now. The steps run through `actions`,
 * each only on the person's click; `stepRunning` and `stepNote` are the welcome slice's busy and note (M.ORCH-T4294).
 */
export function WelcomeDialog({
  status,
  stepRunning = false,
  stepNote = "",
  actions = {},
  onClose,
}: {
  readonly status: WelcomeStatus;
  readonly stepRunning?: boolean;
  readonly stepNote?: string;
  readonly actions?: WelcomeActions;
  readonly onClose: () => void;
}) {
  const [running, setRunning] = useState(false);
  const [note, setNote] = useState("");
  const busy = running || stepRunning;
  const [email, setEmail] = useState("");
  const [repoName, setRepoName] = useState("");
  const [repoDescription, setRepoDescription] = useState("");
  const [repoPrivate, setRepoPrivate] = useState(true);

  const run = async (work: (() => Promise<string>) | undefined) => {
    if (busy || !work) return;
    setRunning(true);
    try {
      setNote(await work());
    } catch (error) {
      setNote(`That didn't finish: ${error instanceof Error ? error.message : String(error)}`);
    } finally {
      setRunning(false);
    }
  };

  const signIn = actions.signIn;
  const startWorkspace = actions.startWorkspace;
  const createRepo = actions.createRepo;
  const runs: Record<WelcomeStepId, (() => Promise<string>) | undefined> = {
    tools: actions.installTools,
    claude: signIn && (() => (email.includes("@") ? signIn(email.trim()) : Promise.resolve("Type your Claude account's whole email first."))),
    github: actions.connectGitHub,
    workspace:
      startWorkspace &&
      (async () => {
        const [folder] = await openFile({ title: workspacePickerTitle, directory: true });
        return folder ? startWorkspace(folder) : "";
      }),
    firstRepo:
      createRepo &&
      (() =>
        isRepoName(repoName.trim())
          ? createRepo({ name: repoName.trim(), description: repoDescription.trim(), isPrivate: repoPrivate })
          : Promise.resolve("A repo name is letters, digits, '.', '-' or '_' (no spaces).")),
  };

  return (
    <Modal
      open
      title="Welcome to MindAttic Orchestrator"
      size="lg"
      onClose={onClose}
      footer={
        <>
          <Button disabled={!actions.recheck || busy} onClick={() => actions.recheck?.()}>
            Recheck
          </Button>
          <Button variant="primary" onClick={onClose}>
            {welcomeCloseLabel(status)}
          </Button>
        </>
      }
    >
      <div className="orch-welcome" data-testid="welcome-dialog">
        <h2 className="orch-welcome__heading">{welcomeHeading}</h2>
        <p className="orch-welcome__muted">{welcomeIntro}</p>
        {welcomeSteps(status, busy).map((step) => {
          const work = runs[step.id];
          return (
            <Card key={step.id} title={step.title} icon={<Badge kind={step.done ? "good" : "warn"} dot label={`${step.title}: ${step.done ? "done" : "to do"}`} />}>
              <p className="orch-welcome__muted">{step.detail}</p>
              {step.done ? null : (
                <div className="orch-welcome__extra">
                  {step.id === "claude" ? <Textbox aria-label="Your Claude account's email" placeholder="you@company.com" value={email} onValueChange={setEmail} /> : null}
                  {step.id === "firstRepo" ? (
                    <>
                      <Textbox aria-label="Your first repo's name" placeholder="Name" value={repoName} onValueChange={setRepoName} />
                      <Checkbox checked={repoPrivate} onCheckedChange={setRepoPrivate}>
                        Private
                      </Checkbox>
                      <Textbox aria-label="Your first repo's description (optional)" placeholder="Description (optional)" value={repoDescription} onValueChange={setRepoDescription} />
                    </>
                  ) : null}
                  <Button variant="primary" disabled={!step.enabled || !work} onClick={() => void run(work)}>
                    {step.action}
                  </Button>
                  {step.id === "workspace" ? (
                    <Button disabled={busy || !actions.chooseWorkspace} onClick={() => void run(actions.chooseWorkspace)}>
                      {"MindAttic's, or one already here…"}
                    </Button>
                  ) : null}
                </div>
              )}
            </Card>
          );
        })}
        <p className="orch-welcome__muted" role="status">
          {note || stepNote}
        </p>
      </div>
    </Modal>
  );
}
