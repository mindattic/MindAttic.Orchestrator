import type { ParamsOf, ResultOf, StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";
import type { HostShell } from "../hostInfo";

export type LoginCard = StateOf<typeof contract, "logins">["logins"][number];
export type RepoTile = StateOf<typeof contract, "repos">["repos"][number];
export type CliProvider = ResultOf<typeof contract, "cmd.cli.providers">[number];
export type NewCliParams = ParamsOf<typeof contract, "cmd.cli.new">;
export type CliPageKind = NonNullable<NewCliParams["kind"]>;
export type MeshMachine = StateOf<typeof contract, "sidebar">["machines"][number];
export type PeerLogin = MeshMachine["logins"][number];
export type ChatRow = StateOf<typeof contract, "chats">["chats"][number];
export type LoginTabs = StateOf<typeof contract, "tabs">["logins"][number];
export type Preferences = StateOf<typeof contract, "preferences">;

/** The API key's person (Core's ApiKeyPerson.Email): offered, never picked for anyone. */
export const apiKeyEmail = "api-key@mindattic.vault";

export const isApiKey = (email: string): boolean => email.toLowerCase() === apiKeyEmail;

/** The provider a CLI runs when none is picked. */
export const claude = "Claude";

/** A CliLite (M.ORCH-T5344, M.ORCH-T5490): a lean ChatHost chat on any login, offered as Open CliLite. */
export const liteProvider = "Lite";

export const isLite = (provider: string | null | undefined): boolean => provider?.toLowerCase() === liteProvider.toLowerCase();

/** The providers ChatHost runs headless as chats (M.ORCH-T4853, T4883, T4887, T4888, T5344), as Core's NewCli.ChatProviders. */
export const chatProviders: readonly string[] = [claude, "Codex", "Gemini", "Kimi", liteProvider];

export const supportsChat = (provider: string): boolean => chatProviders.some((p) => p.toLowerCase() === provider.toLowerCase());

/** What the dialog holds; `model` "" is the provider's own default. */
export interface NewCliForm {
  readonly login: string;
  readonly provider: string;
  readonly model: string;
  readonly repo: string;
  /** The repos picked so far (M.ORCH-T4985): with `repo`'s text, one CLI starts on each; absent when none is. */
  readonly repos?: readonly string[];
  readonly kind: CliPageKind;
  readonly elevated: boolean;
  /** Another mesh machine's node id to start it on (its gateway starts it, M.ORCH-T4038); absent for this machine. */
  readonly machine?: string;
  /** A CliHost shell started in place of a provider (M.ORCH-T4663): this machine only, on no login. */
  readonly shell?: HostShell;
}

/** The repos Start starts a CLI on, one each (M.ORCH-T4985): the picked ones, then the text in the box, each once whatever its
 * casing, blanks left out. */
export function startRepos(form: Pick<NewCliForm, "repo" | "repos">): string[] {
  const out: string[] = [];
  for (const repo of [...(form.repos ?? []), form.repo]) {
    const name = repo.trim();
    if (name && !out.some((r) => r.toLowerCase() === name.toLowerCase())) out.push(name);
  }
  return out;
}

/** `repos` with `repo` added once (M.ORCH-T4985); unchanged for a blank or one already there. */
export const withRepo = (repos: readonly string[] | undefined, repo: string): readonly string[] =>
  startRepos({ repos, repo });

/** `repos` without `repo`. */
export const withoutRepo = (repos: readonly string[] | undefined, repo: string): readonly string[] =>
  (repos ?? []).filter((r) => r.toLowerCase() !== repo.toLowerCase());

/** The other mesh machines a CLI can start on: the sidebar's online ones that aren't this machine. */
export const peerMachines = (machines: readonly MeshMachine[]): MeshMachine[] =>
  machines.filter((m) => !m.isThis && m.online);

/** Why a peer's login can't start a CLI there, or undefined when it can. */
export function peerLoginProblem(login: PeerLogin, machine: MeshMachine): string | undefined {
  if (!login.signedInThere) return `${login.name} isn't signed in on ${machine.name}.`;
  if (login.locked) return `${login.name} is locked.`;
  return undefined;
}

/** The login a peer starts on: `preferred` when it can start one there, else its first person who can. Never the API key. */
export function defaultPeerLogin(machine: MeshMachine, preferred?: string): string {
  const usable = machine.logins.filter((l) => !isApiKey(l.email) && peerLoginProblem(l, machine) === undefined);
  const wanted = preferred ? usable.find((l) => l.email.toLowerCase() === preferred.toLowerCase()) : undefined;
  return (wanted ?? usable[0])?.email ?? "";
}

/** Why Start can't run on peer `machine` with these picks, else undefined: the peer's own Core checks its guards again. */
export function peerFormProblem(form: NewCliForm, machine: MeshMachine): string | undefined {
  const login = machine.logins.find((l) => l.email === form.login);
  if (!login) return `Pick a login signed in on ${machine.name}.`;
  const why = peerLoginProblem(login, machine);
  if (why) return why;
  if (form.kind === "chat") return "A chat opens on this machine only.";
  if (startRepos(form).length === 0) return "Pick a repo, or type a folder's full path.";
  return undefined;
}

/** Why a login can't start a CLI, or undefined when it can (NewCliViewModel.From's Why). */
export function loginProblem(login: LoginCard): string | undefined {
  if (!login.signedIn) return `${login.displayName} isn't signed in on this machine.`;
  if (login.locked) return `${login.displayName} is locked.`;
  return undefined;
}

/** The logins to offer: the people first in the slice's order, the API key last. */
export const loginChoices = (logins: readonly LoginCard[]): LoginCard[] => [
  ...logins.filter((l) => !isApiKey(l.email)),
  ...logins.filter((l) => isApiKey(l.email)),
];

/** The login the dialog starts on: `preferred` when it can start one and isn't the API key, else the first person who can. Never the API key: billing is a person's choice. */
export function defaultLogin(logins: readonly LoginCard[], preferred?: string): string {
  const usable = logins.filter((l) => !isApiKey(l.email) && loginProblem(l) === undefined);
  const wanted = preferred ? usable.find((l) => l.email.toLowerCase() === preferred.toLowerCase()) : undefined;
  return (wanted ?? usable[0])?.email ?? "";
}

/** The models to offer for `provider`: its current one first, then the known ones. */
export const modelsFor = (providers: readonly CliProvider[], provider: string): readonly string[] =>
  providers.find((p) => p.key.toLowerCase() === provider.toLowerCase())?.models ?? [];

/** What the person has picked so far; anything not picked yet resolves to its default (resolveForm). */
export interface NewCliPicks {
  readonly login?: string;
  readonly provider?: string;
  readonly model?: string;
  readonly repo: string;
  readonly repos?: readonly string[];
  readonly kind: CliPageKind;
  readonly elevated: boolean;
  readonly machine?: string;
  readonly shell?: HostShell;
}

/**
 * The form for `picks`: the default login, Claude (else the first provider), the provider's first model, and the kind picked
 * (terminal unless chat is, M.ORCH-T4985), terminal for one that can't open as a chat. A shell opens as a terminal, unelevated,
 * on this machine.
 */
export function resolveForm(
  picks: NewCliPicks,
  logins: readonly LoginCard[],
  providers: readonly CliProvider[],
): NewCliForm {
  const provider = picks.provider ?? (providers.some((p) => p.key === claude) ? claude : (providers[0]?.key ?? claude));
  return {
    login: picks.login ?? defaultLogin(logins),
    provider,
    model: picks.model ?? modelsFor(providers, provider)[0] ?? "",
    repo: picks.repo,
    ...(picks.repos?.length ? { repos: picks.repos } : {}),
    // Terminal by default, each in its login's window (M.ORCH-T4985); chat when picked and it can open as one: an elevated Claude
    // one too (M.ORCH-T4886); a shell, another machine or an elevated start of another provider stays a terminal.
    kind:
      picks.kind === "chat" && supportsChat(provider) && !picks.shell && !picks.machine && (!picks.elevated || provider === claude)
        ? "chat"
        : "terminal",
    elevated: picks.elevated && !picks.shell,
    ...(picks.shell ? { shell: picks.shell } : picks.machine ? { machine: picks.machine } : {}),
  };
}

/** Whether Start opens one per repo picked: a terminal CLI, or a CliLite chat (M.ORCH-T5497); any other chat opens on one repo. */
export const opensMany = (form: Pick<NewCliForm, "kind" | "provider">): boolean => form.kind === "terminal" || isLite(form.provider);

/** Why Start can't run with these picks, else undefined: a shell needs only a repo. */
export function formProblem(form: NewCliForm, logins: readonly LoginCard[]): string | undefined {
  const repos = startRepos(form).length;
  if (form.shell) return repos > 0 ? undefined : "Pick a repo, or type a folder's full path.";
  if (logins.length === 0) return "No login is signed in on this machine.";
  const login = logins.find((l) => l.email === form.login);
  if (!login) return "Pick a login.";
  const why = loginProblem(login);
  if (why) return why;
  if (!form.provider) return "Pick a provider.";
  if (form.kind === "chat" && !supportsChat(form.provider)) return `Only ${chatProviders.join(", ")} open as chats.`;
  if (repos === 0) return "Pick a repo, or type a folder's full path.";
  if (form.kind === "chat" && repos > 1 && !opensMany(form))
    return "A chat opens on one repo; pick Terminal to start one on each.";
  return undefined;
}

/** cmd.cli.new's params for the form on `repo` (the box's text when none is given): only what differs from the defaults is
 * sent, but always the kind, since none is chat for a local Claude CLI (M.ORCH-T4985); a shell sends its command and name. */
export function newCliParams(form: NewCliForm, repo: string = form.repo): NewCliParams {
  if (form.shell)
    return { login: form.login, repo: repo.trim(), commandLine: form.shell.command, title: form.shell.name };
  const params: { -readonly [K in keyof NewCliParams]: NewCliParams[K] } = {
    login: form.login,
    repo: repo.trim(),
    provider: form.provider,
  };
  if (form.model) params.model = form.model;
  params.kind = form.kind;
  if (form.elevated) params.elevated = true;
  if (form.machine) params.machine = form.machine;
  return params;
}

/** How long a chat New CLI waits for its chat to show in the chats slice before saying it didn't (M.ORCH-T4699). */
export const newChatWaitMs = 15_000;

/** The login a chat opened for `login` is listed under: its email, the API key's included, which opens on its own login since
 * M.ORCH-T4880 (M.ORCH-T4059). */
const chatLoginOf = (login: string): string => login.toLowerCase();

/** The chats open on `login`, in the chats slice's order. */
export const chatsOn = (chats: readonly ChatRow[], login: string): ChatRow[] =>
  chats.filter((c) => c.login.toLowerCase() === chatLoginOf(login));

/** The ids of the chats open on `login` now: taken before Start, so the one Start opens is the id not among them. */
export const chatIdsOn = (chats: readonly ChatRow[], login: string): ReadonlySet<string> =>
  new Set(chatsOn(chats, login).map((c) => c.chatId));

/** The chat Start opened on `login`: the first on that login whose id wasn't in `before`, else undefined while none is listed yet. */
export const newChatOn = (chats: readonly ChatRow[], login: string, before: ReadonlySet<string>): ChatRow | undefined =>
  chats.find((c) => c.login.toLowerCase() === chatLoginOf(login) && !before.has(c.chatId));

/** Whether a CLI started on `login` opens its own window by itself: the login's own Show CLI windows choice, else the global one
 * (Core's ShowsCliWindow). */
export function showsCliWindow(preferences: Preferences | undefined, login: string): boolean {
  const own = preferences?.cliWindowsByLogin.find((l) => l.login.toLowerCase() === login.toLowerCase());
  return own?.show ?? preferences?.showCliWindows ?? false;
}

/** The ids of the terminal tabs open on `login` now: taken before Start, so the ones Start opens are the ids not among them. */
export const terminalIdsOn = (logins: readonly LoginTabs[], login: string): ReadonlySet<string> =>
  new Set(
    logins
      .filter((l) => l.login.toLowerCase() === login.toLowerCase())
      .flatMap((l) => l.tabs.filter((t) => t.kind === "terminal" && t.node === null).map((t) => t.id)),
  );

/** The terminal tabs on `login` of this machine whose ids weren't in `before`: the ones Start opened, as they dock. */
export const newTerminalsOn = (logins: readonly LoginTabs[], login: string, before: ReadonlySet<string>): string[] =>
  [...terminalIdsOn(logins, login)].filter((id) => !before.has(id));

/** How long Start waits for its terminal CLIs' tabs to dock before giving up opening their windows (M.ORCH-T4985). */
export const newTerminalsWaitMs = 60_000;
