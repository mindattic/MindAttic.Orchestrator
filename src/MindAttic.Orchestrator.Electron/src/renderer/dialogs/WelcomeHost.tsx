import { Button, Modal, openFile } from "@mindattic/electron-react";
import { useEffect, useRef, useState } from "react";
import { host } from "../host";
import { parseRoute } from "../../shared/deeplink";
import { BuildWorkspaceDialog } from "./BuildWorkspaceDialog";
import { WelcomeDialog, type WelcomeActions } from "./WelcomeDialog";
import {
  buildAnswer,
  buildPickerTitle,
  buildReduce,
  buildRefused,
  buildSettle,
  buildStart,
  STEP_RUNNING,
  usePickerTitle,
  welcomeOpens,
  workspaceChoiceBuild,
  workspaceChoiceTitle,
  workspaceChoiceUse,
  type BuildState,
} from "./welcome";

/**
 * The Welcome over Core's WelcomeModel (M.ORCH-T4294): WelcomeDialog at the first read of the welcome slice that says a new
 * user still has something to do, its steps as cmd.welcome.* (each sent only on the person's click), Build Workspace over the
 * welcome.build events once a folder is picked for MindAttic's workspace, and, once it is closed, a CLI in the repo it made
 * (WPF's App does this from WelcomeWindow.CreatedRepo). Mounted once as a status item; renders nothing until then.
 */
export function WelcomeHost() {
  const slice = host.useHostState("welcome");
  const logins = host.useHostState("logins")?.logins;
  const recheck = host.useHostCall("cmd.welcome.recheck");
  const installTools = host.useHostCall("cmd.welcome.tools.install");
  const connectGitHub = host.useHostCall("cmd.welcome.github.connect");
  const signIn = host.useHostCall("cmd.welcome.claude.signIn");
  const startEmpty = host.useHostCall("cmd.welcome.workspace.startEmpty");
  const pointAt = host.useHostCall("cmd.welcome.workspace.use");
  const createRepo = host.useHostCall("cmd.welcome.repo.create");
  const startBuild = host.useHostCall("cmd.welcome.build");
  const answerBuild = host.useHostCall("cmd.welcome.build.answer");
  const newCli = host.useHostCall("cmd.cli.new");

  const [open, setOpen] = useState<boolean | undefined>(undefined);
  const [closed, setClosed] = useState(false);
  const [choosing, setChoosing] = useState(false);
  const [build, setBuild] = useState<{ readonly folder: string; readonly state: BuildState } | undefined>(undefined);
  const started = useRef<string | undefined>(undefined);

  const shows = welcomeOpens(open, slice);
  if (open === undefined && shows !== undefined) setOpen(shows);

  host.useHostEvent("welcome.build", (event) => {
    setBuild((current) => current && { ...current, state: buildReduce(current.state, event) });
  });
  const stepRunning = slice?.busy ?? false;

  // The repo the Welcome made opens with a CLI in it once this window's Welcome is closed: on the login shown, else the first signed in.
  const createdRepo = slice?.createdRepo ?? undefined;
  const login = shownLogin() || (logins?.find((l) => l.signedIn)?.email ?? "");
  useEffect(() => {
    if (!closed || !createdRepo || !login || started.current === createdRepo) return;
    started.current = createdRepo;
    void newCli.call({ login, repo: createdRepo });
    // Only the Welcome closing, the repo or the login starts it; the call's own state changing doesn't.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [closed, createdRepo, login]);

  if (!slice || !shows) return null;

  const said = (ran: boolean | undefined): string => (ran === false ? STEP_RUNNING : "");
  const actions: WelcomeActions = {
    recheck: () => void recheck.call({}),
    installTools: async () => said(await installTools.call({})),
    signIn: async (email) => said(await signIn.call({ email })),
    connectGitHub: async () => said(await connectGitHub.call({})),
    startWorkspace: async (folder) => said(await startEmpty.call({ folder })),
    chooseWorkspace: () => {
      setChoosing(true);
      return Promise.resolve("");
    },
    createRepo: async ({ name, description, isPrivate }) => said(await createRepo.call({ name, isPrivate, description: description || null })),
  };

  const choose = async (building: boolean) => {
    setChoosing(false);
    const [folder] = await openFile({ title: building ? buildPickerTitle : usePickerTitle, directory: true });
    if (!folder) return;
    if (!building) {
      await pointAt.call({ folder });
      return;
    }
    setBuild({ folder, state: buildStart });
    if ((await startBuild.call({ folder })) !== true) setBuild((current) => current && { ...current, state: buildRefused(current.state) });
  };

  return (
    <>
      <WelcomeDialog status={slice.status} stepRunning={stepRunning} stepNote={slice.note} actions={actions} onClose={() => { setOpen(false); setClosed(true); }} />
      {choosing ? (
        <Modal
          open
          title={workspaceChoiceTitle}
          size="sm"
          onClose={() => { setChoosing(false); }}
          footer={
            <>
              <Button onClick={() => { setChoosing(false); }}>Cancel</Button>
              <Button onClick={() => void choose(false)}>One already here…</Button>
              <Button variant="primary" onClick={() => void choose(true)}>
                Build one…
              </Button>
            </>
          }
        >
          <p>{workspaceChoiceBuild}</p>
          <p>{workspaceChoiceUse}</p>
        </Modal>
      ) : null}
      {build ? (
        <BuildWorkspaceDialog
          folder={build.folder}
          state={buildSettle(build.state, stepRunning)}
          onAnswer={(yes) => {
            void answerBuild.call({ yes });
            setBuild((current) => current && { ...current, state: buildAnswer(current.state, yes) });
          }}
          onClose={() => { setBuild(undefined); }}
        />
      ) : null}
    </>
  );
}

/** The login the shell shows: the login route's email, else "". */
function shownLogin(): string {
  const route = parseRoute(window.location.hash);
  return route?.kind === "login" ? route.email : "";
}
