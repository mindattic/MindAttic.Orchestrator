import { Button, ContextMenu, Modal, Textbox, TreeView, toast, treeFromPaths } from "@mindattic/electron-react";
import { useEffect, useState, useSyncExternalStore } from "react";
import "./dialogs.css";
import { parseRoute } from "../../shared/deeplink";
import { providerChoices } from "../app/providers";
import { host } from "../host";
import { openCommitProjectDialog } from "./CommitProjectsDialog";
import { DiscoverProjectsDialog } from "./DiscoverProjectsDialog";
import { orchestratorNative } from "../native";
import { matchNewLiteChats, type PendingLite } from "../sidebar/liteWindows";
import { defaultLogin } from "./newCli";
import {
  cliLiteCalls,
  emptyText,
  liteHint,
  liteProjectNodes,
  filterRepos,
  GENERAL_PROMPT_TIP,
  generalPromptKey,
  groupKeys,
  openProblem,
  OPEN_PROJECT_PROVIDER,
  openProjectCalls,
  openProjectHint,
  openProjectNodes,
  pickedRepos,
  projectMenu,
  projectTip,
  NOTHING_TO_DISCOVER,
  type DiscoveredRepo,
} from "./openProject";

/** The login Open Project is open for: an email, "" for the login shown (or the first that can open one), undefined when shut. */
let openFor: string | undefined;
/** Whether it is open as Open CliLite (M.ORCH-T5509): the same picker, each ticked repo opened as a CliLite. */
let openLite = false;
const listeners = new Set<() => void>();
const setOpenFor = (email: string | undefined, lite = false) => {
  openFor = email;
  openLite = email !== undefined && lite;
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

/** Shows Open Project as `email`'s Open CliLite (M.ORCH-T5509): Open Claude's tree and filter, a CliLite per ticked repo. */
export const openCliLiteProjectDialog = (email: string): void => {
  setOpenFor(email, true);
};

/** The CliLites Open CliLite asked for whose windows aren't open yet (M.ORCH-T5510). */
let pendingLite: readonly PendingLite[] = [];

/** How many times a login menu's Discover projects… was chosen; the host lists the repos (cmd.projects.discover) on each. */
let discoverAsked = 0;

/** A login menu's Discover projects…: lists the git repos under the workspace root not on the roster, then shows them to add. */
export const openDiscoverProjects = (): void => {
  discoverAsked++;
  for (const listener of listeners) listener();
};

/** How many times the Git menu's Refresh projects was chosen; the host sends cmd.projects.refresh on each. */
let refreshAsked = 0;

/** The Git menu's Refresh projects: reads the roster again (cmd.projects.refresh), for the login shown. */
export const refreshProjects = (): void => {
  refreshAsked++;
  for (const listener of listeners) listener();
};

/** Mounts Open Project while it's open, and sends the Git menu's Refresh projects; rendered once inside the shell so it has the
 * host's context. */
export function OpenProjectDialogHost() {
  const email = useSyncExternalStore(subscribe, () => openFor);
  const lite = useSyncExternalStore(subscribe, () => openLite);
  const asked = useSyncExternalStore(subscribe, () => refreshAsked);
  const refresh = host.useHostCall("cmd.projects.refresh");
  const discoverWanted = useSyncExternalStore(subscribe, () => discoverAsked);
  const discover = host.useHostCall("cmd.projects.discover");
  const addProjects = host.useHostCall("cmd.projects.add");
  const [discovered, setDiscovered] = useState<readonly DiscoveredRepo[] | undefined>(undefined);
  // M.ORCH-T5510: a CliLite's window opens as soon as its chat appears, as Open Claude's CLI window does. The chats already
  // there when an ask is made are never taken for it.
  const chats = host.useHostState("chats")?.chats;
  const [known] = useState(() => new Set<string>());
  useEffect(() => {
    if (!chats) return;
    if (pendingLite.length > 0) {
      const { open, waiting } = matchNewLiteChats(pendingLite, chats, known, Date.now());
      pendingLite = waiting;
      if (open.length > 0) void orchestratorNative()?.openChatWindow?.(open);
    }
    for (const chat of chats) known.add(chat.chatId);
  }, [chats, known]);
  useEffect(() => {
    if (discoverWanted === 0) return;
    void discover.call({}).then((repos) => {
      if (!repos) return;
      if (repos.length === 0) toast({ kind: "info", message: NOTHING_TO_DISCOVER });
      else setDiscovered(repos);
    });
    // Only a new ask lists; the call's own state changing doesn't.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [discoverWanted]);
  const add = async (picked: readonly DiscoveredRepo[]) => {
    const added = await addProjects.call({ paths: picked.map((r) => r.path) });
    if (added === undefined) return false;
    toast({ kind: "success", message: `Added ${String(added)} project${added === 1 ? "" : "s"} to the roster.` });
    return true;
  };
  useEffect(() => {
    if (asked === 0) return;
    const shown = shownLogin();
    void refresh.call(shown ? { login: shown } : {});
    // Only a new ask sends; the call's own state changing doesn't.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [asked]);
  return (
    <>
      {email === undefined ? null : (
        <OpenProjectDialog
          email={email}
          lite={lite}
          onClose={() => {
            setOpenFor(undefined);
          }}
        />
      )}
      {discovered ? (
        <DiscoverProjectsDialog
          repos={discovered}
          onAdd={add}
          onClose={() => {
            setDiscovered(undefined);
          }}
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

/**
 * WPF's OpenProjectWindow on the kit: a filter (narrows by name from the first character), then a check-box tree of General Prompt, a
 * divider and the roster (the projects slice) grouped by "."; Add opens General Prompt and every ticked repo on this login through
 * cmd.project.open (on Settings > Provider's default), and the roster reads itself again through cmd.projects.refresh as it opens and every 10 seconds (M.ORCH-T5263, M.ORCH-T5391). A right click on a
 * project cloned here offers Commit…, which shows Commit project for it without ticking it.
 */
/** How often an open Open Project reads the roster again (M.ORCH-T5263). */
const OPEN_PROJECT_REREAD_MS = 10_000;

export function OpenProjectDialog({ email, lite = false, onClose }: { readonly email: string; readonly lite?: boolean; readonly onClose: () => void }) {
  const logins = host.useHostState("logins")?.logins ?? [];
  const roster = host.useHostState("projects");
  const repos = roster?.projects ?? [];
  const start = host.useHostCall("cmd.project.open");
  const startLite = host.useHostCall("cmd.cli.new");
  const refresh = host.useHostCall("cmd.projects.refresh");
  const create = host.useHostCall("cmd.project.create");
  // New Repo (M.ORCH-T5239): a name is all it asks; the host makes it on GitHub, clones it and opens a CLI in it.
  const [newRepo, setNewRepo] = useState<string | undefined>(undefined);
  const [createProblem, setCreateProblem] = useState<string | undefined>(undefined);
  const [filter, setFilter] = useState("");
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [expanded, setExpanded] = useState<ReadonlySet<string> | undefined>(undefined);
  // M.ORCH-T5263: no Refresh button. The list reads itself again as it opens and every 10 seconds while open (a repo tagged or
  // untagged on GitHub), and the host re-reads it the moment a repo folder appears or goes; it changes only when the list does.
  const { call: reread } = refresh;
  useEffect(() => {
    void reread({});
    const every = setInterval(() => void reread({}), OPEN_PROJECT_REREAD_MS);
    return () => {
      clearInterval(every);
    };
  }, [reread]);

  const wanted = email || shownLogin();
  const login =
    logins.find((l) => l.email.toLowerCase() === wanted.toLowerCase()) ??
    logins.find((l) => l.email === defaultLogin(logins));
  const shown = filterRepos(repos, filter);
  const tree = treeFromPaths(shown, (r) => r.name);
  const nodes = lite ? liteProjectNodes(tree) : openProjectNodes(tree);
  const allGroups = groupKeys(nodes);
  const picks = pickedRepos(repos, checked);
  const general = !lite && checked.has(generalPromptKey);
  const problem = openProblem(login) ?? (picks.length === 0 && !general ? "Tick a repo to open." : undefined);

  const add = async () => {
    if (problem || !login || start.loading || startLite.loading) return;
    onClose();
    if (lite) {
      for (const params of cliLiteCalls(login.email, picks)) {
        pendingLite = [...pendingLite, { login: params.login, repo: params.repo, askedAt: Date.now() }];
        const started = await startLite.call(params);
        if (started !== true) toast({ kind: "warning", title: "CliLite not started", message: `${params.repo} didn't open as a CliLite; the log says why.` });
      }
      return;
    }
    for (const params of openProjectCalls(login.email, picks, general, providerChoices()?.default)) {
      const started = await start.call(params);
      if (started === false)
        toast({ kind: "warning", message: `${params.repo ?? "General Prompt"} didn't start; the log says why.` });
    }
  };

  const createRepo = async () => {
    const name = newRepo?.trim() ?? "";
    if (!login || !name || create.loading) return;
    setCreateProblem(undefined);
    const why = await create.call({
      login: login.email,
      name,
      kind: providerChoices()?.default ?? OPEN_PROJECT_PROVIDER,
    });
    if (why === null) {
      toast({
        kind: "success",
        title: "New Repo",
        message: `${name} is on GitHub and in the workspace; its CLI is opening.`,
      });
      onClose();
    } else setCreateProblem(why ?? "It couldn't be made; the log says why.");
  };

  return (
    <Modal
      open
      title={lite ? `Open CliLite on ${login?.displayName ?? "this login"}` : "Open Project"}
      size="md"
      onClose={onClose}
      footer={
        <>
          <span className="orch-newcli__problem" role="status" data-testid="open-project-problem">
            {create.loading ? "Making it on GitHub…" : (createProblem ?? start.error?.message ?? startLite.error?.message ?? problem ?? "")}
          </span>
          {!lite && (
            <Button
              title="Make a new private repo on GitHub, clone it into the workspace and open a CLI in it"
              disabled={!login}
              onClick={() => {
                setNewRepo((open) => (open === undefined ? "" : undefined));
                setCreateProblem(undefined);
              }}
            >
              New Repo
            </Button>
          )}
          <Button variant="primary" disabled={problem !== undefined || start.loading || startLite.loading} onClick={() => void add()}>
            Add
          </Button>
        </>
      }
    >
      <div className="orch-open-project" data-testid="open-project-dialog">
        {!lite && newRepo !== undefined && (
          <form
            className="orch-open-project__new"
            onSubmit={(event) => {
              event.preventDefault();
              void createRepo();
            }}
          >
            <Textbox
              aria-label="New repo name"
              placeholder="New repo name"
              title="Letters, digits, '.', '-' or '_'; it's made private on GitHub"
              autoFocus
              value={newRepo}
              disabled={create.loading}
              onValueChange={setNewRepo}
            />
            <Button type="submit" variant="primary" disabled={!newRepo.trim() || create.loading}>
              {create.loading ? "Creating…" : "Create"}
            </Button>
          </form>
        )}
        <div className="orch-open-project__header">
          <span className="orch-open-project__hint">{lite ? liteHint(login?.displayName) : openProjectHint(login?.displayName)}</span>
          <Textbox
            aria-label="Filter"
            placeholder="Filter…"
            title="Narrows the list to repos whose name contains what you type (case-insensitive)"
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
          groupCheckboxes={false}
          checkedKeys={checked}
          onCheckedChange={(keys) => {
            setChecked(new Set(keys));
          }}
          expandedKeys={expanded ?? allGroups}
          onExpandedChange={setExpanded}
          renderNode={(node) => {
            const project = node.data;
            const menu = projectMenu(project, !node.children?.length);
            if (!project || menu.length === 0)
              return (
                <span
                  title={node.key === generalPromptKey ? GENERAL_PROMPT_TIP : project ? projectTip(project) : undefined}
                >
                  {node.label}
                </span>
              );
            return (
              <ContextMenu
                label={project.name}
                title={projectTip(project)}
                items={menu.map((entry) => ({
                  ...entry,
                  onSelect: () => {
                    openCommitProjectDialog(project.name);
                  },
                }))}
              >
                {node.label}
              </ContextMenu>
            );
          }}
        />
        {shown.length === 0 ? (
          <p className="orch-open-project__empty">
            {emptyText(repos.length, roster?.emptyReason, roster?.loaded ?? false)}
          </p>
        ) : null}
      </div>
    </Modal>
  );
}
