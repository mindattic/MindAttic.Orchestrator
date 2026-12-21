import type { ParamsOf, StateOf } from "@mindattic/electron-bridge/contract";
import type { TreeNode } from "@mindattic/electron-react";
import type contract from "@mindattic/orchestrator-contract";
import { liteProvider, loginProblem, type LoginCard } from "./newCli";

/** A project on the roster (the projects slice, Core's ProjectsModel). */
export type ProjectEntry = StateOf<typeof contract, "projects">["projects"][number];

/** cmd.project.open's params. */
export type OpenProjectParams = ParamsOf<typeof contract, "cmd.project.open">;

/** The provider Open Project starts until Settings > Provider's default is known (OpenProjectWindow.ProviderKey's own default). */
export const OPEN_PROJECT_PROVIDER = "Claude";

/** How the picker marks a roster repo with no folder here yet (ProjectRoster.NotClonedNote). */
export const NOT_CLONED_NOTE = "not on this machine yet";

/** The General Prompt root's key: checkable like a project, never one itself. */
export const generalPromptKey = "general-prompt";

const dividerKey = "general-prompt-divider";

/** What General Prompt opens (OpenGeneralPromptAsync). */
export const GENERAL_PROMPT_TIP = "A CLI at the workspace root, not in any one project";

/** What Refresh projects does (RefreshProjectListAsync). */
export const REFRESH_TIP = "Read the project roster from GitHub again";

/** What Discover projects does (DiscoverProjectsAsync, M.ORCH-T4054). */
export const DISCOVER_TIP = "Find git repos under the workspace root that aren't on the roster yet, and add the ones you pick";

/** What Discover projects says when every repo is on the roster already. */
export const NOTHING_TO_DISCOVER = "No git repos under the workspace root are missing from the roster.";

/** A filter narrows the list from this many characters (OpenProjectWindow.FillProjects). */
/** Narrowing starts from the first character typed (owner, M.ORCH-T5148; it was 3). */
export const FILTER_MIN = 1;

/** The repos `filter` keeps: 3+ characters is a case-insensitive Contains on the name; fewer keeps them all. */
export function filterRepos<T extends { readonly name: string }>(repos: readonly T[], filter: string): readonly T[] {
  const text = filter.trim().toLowerCase();
  return text.length >= FILTER_MIN ? repos.filter((r) => r.name.toLowerCase().includes(text)) : repos;
}

/** The tree's roots: General Prompt, a divider, then `projects` (the repos grouped by ".", MaTreeNode.GroupByDelimiter). */
export const openProjectNodes = <T>(projects: readonly TreeNode<T>[]): TreeNode<T>[] => [
  { key: generalPromptKey, label: "General Prompt" },
  { key: dividerKey, label: "", divider: true },
  ...projects,
];

/** Every group's key, so the tree opens fully expanded as WPF's does. */
export function groupKeys<T>(nodes: readonly TreeNode<T>[]): Set<string> {
  const keys = new Set<string>();
  const walk = (list: readonly TreeNode<T>[]) => {
    for (const node of list) {
      if (node.children) {
        keys.add(node.key);
        walk(node.children);
      }
    }
  };
  walk(nodes);
  return keys;
}

/** The ticked repos in the roster's order; a tick on a repo the filter hides still counts. */
export const pickedRepos = <T extends { readonly name: string }>(repos: readonly T[], checked: ReadonlySet<string>): T[] =>
  repos.filter((r) => checked.has(r.name));

/** Why Open Project can't open on `login`, or undefined when it can (OpenProjectMenuItem: signed in and not locked). */
export const openProblem = (login: LoginCard | undefined): string | undefined =>
  login ? loginProblem(login) : "No login is signed in on this machine.";

/** cmd.project.open's params for each pick on `login`, the General Prompt first when ticked, on provider `kind` (Settings > Provider's default). */
export const openProjectCalls = (login: string, repos: readonly { readonly name: string }[], generalPrompt: boolean, kind: string = OPEN_PROJECT_PROVIDER): OpenProjectParams[] => [
  ...(generalPrompt ? [{ login, kind }] : []),
  ...repos.map((r) => ({ login, repo: r.name, kind })),
];

/** A project's tip: its folder, and that it isn't cloned here yet. */
export const projectTip = (project: ProjectEntry): string =>
  project.notCloned ? `${project.path} (${NOT_CLONED_NOTE})` : project.path;

/** A project row's right-click menu, as WPF's OnTreeRightClick: Commit… on a leaf whose repo is cloned here, nothing otherwise. */
export const projectMenu = (project: ProjectEntry | undefined, leaf: boolean): readonly { id: "commit"; label: string }[] =>
  leaf && project && !project.notCloned ? [{ id: "commit", label: "Commit…" }] : [];

/** The window's hint (OpenProjectWindow), naming the login when known. */
export const openProjectHint = (name?: string): string => `Tick what to open for ${name ?? "this login"}, then Add.`;

/** What the list says when it shows nothing (ProjectRoster.EmptyReason, else the filter's miss); still loading says so. */
export const emptyText = (all: number, reason?: string | null, loaded = true): string =>
  !loaded ? "Reading the project roster…" : all === 0 ? (reason ?? "No repos are known yet.") : "No repo matches that filter";

/** A discovered repo (ProjectDiscovery's DiscoveredRepo). */
export interface DiscoveredRepo {
  readonly name: string;
  readonly path: string;
}

/** Discover Projects' header (DiscoverProjectsWindow). */
export const discoverHeader = (count: number): string =>
  `${String(count)} git repo${count === 1 ? "" : "s"} under the workspace root aren't on the roster yet. Pick which to add.`;

/** Discover Projects' Add label: "Add", or "Add N project(s)". */
export const discoverAddLabel = (picked: number): string =>
  picked === 0 ? "Add" : `Add ${String(picked)} project${picked === 1 ? "" : "s"}`;

/** Open Project as Open CliLite (M.ORCH-T5509): the same tree and filter, without General Prompt (a CliLite opens in a repo). */
export const liteProjectNodes = <T>(projects: readonly TreeNode<T>[]): TreeNode<T>[] => {
  return [...projects];
};

/** cmd.cli.new's params for each pick on `login` as a CliLite: provider Lite, as a chat (useNewCliLite's call). */
export const cliLiteCalls = (login: string, repos: readonly { readonly name: string }[]): { login: string; repo: string; provider: string; kind: "chat" }[] => {
  return repos.map((r) => ({ login, repo: r.name, provider: liteProvider, kind: "chat" as const }));
};

/** Open CliLite's hint, naming the login when known. */
export const liteHint = (name?: string): string => {
  return `Tick the repos to open a CliLite in for ${name ?? "this login"}, then Add.`;
};
