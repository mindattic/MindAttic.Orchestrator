import { Button, Checkbox, Chip, Combo, FormRow, Modal, Select, toast } from "@mindattic/electron-react";
import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from "react";
import { openRoute } from "../app/routes";
import "./dialogs.css";
import { host } from "../host";
import { listedShells } from "../hostInfo";
import { withPins } from "../sidebar/cliPrefs";
import {
  chatIdsOn,
  formProblem,
  isApiKey,
  isLite,
  liteProvider,
  loginChoices,
  loginProblem,
  modelsFor,
  newChatOn,
  newChatWaitMs,
  newCliParams,
  newTerminalsOn,
  newTerminalsWaitMs,
  opensMany,
  resolveForm,
  showsCliWindow,
  startRepos,
  terminalIdsOn,
  withoutRepo,
  withRepo,
  type CliPageKind,
  type NewCliPicks,
} from "./newCli";

/** The dialog while it's open: the login it opens on, when a login's page opened it (M.ORCH-T4985), and whether it's the
 * sidebar's Open CliLite (M.ORCH-T5497). */
interface Opening {
  readonly login?: string;
  readonly lite?: boolean;
}

let open: Opening | undefined;
const listeners = new Set<() => void>();
const setOpen = (value: Opening | undefined) => {
  open = value;
  for (const listener of listeners) listener();
};

/** Shows the New CLI dialog (Dashboard > New CLI…), on `login` when given (a login's page, M.ORCH-T4985). */
export const openNewCliDialog = (login?: string): void => {
  setOpen(typeof login === "string" && login ? { login } : {});
};

/** Shows the dialog as `login`'s Open CliLite (M.ORCH-T5497): only its repos or folders, one CliLite chat started on each. */
export const openCliLiteDialog = (login: string): void => {
  setOpen({ login, lite: true });
};

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

let started = 0;

/** A chat Start opened, waited for: which Start it was, its login and the chats open on that login before Start. */
interface PendingChat {
  readonly start: number;
  readonly login: string;
  readonly before: ReadonlySet<string>;
}

/** Terminal CLIs Start opened whose windows it opens as they dock (M.ORCH-T4985): which Start it was, their login, the terminal
 * tabs on that login before Start, and how many started. */
interface PendingTerminals {
  readonly start: number;
  readonly login: string;
  readonly before: ReadonlySet<string>;
  readonly count: number;
}

/**
 * Mounts the New CLI dialog while it's open; rendered once inside the shell (a status item, so it has the host's context). It
 * outlives the dialog, so it also waits for a chat Start opened and shows its page once listed (M.ORCH-T4699), and opens each
 * terminal CLI Start opened in its login's window once its tab docks (M.ORCH-T4985).
 */
export function NewCliDialogHost() {
  const opening = useSyncExternalStore(subscribe, () => open);
  const [pending, setPending] = useState<PendingChat>();
  const [terminals, setTerminals] = useState<PendingTerminals>();
  const done = useCallback(() => { setPending(undefined); }, []);
  const terminalsDone = useCallback(() => { setTerminals(undefined); }, []);
  return (
    <>
      {opening && (
        <NewCliDialog
          login={opening.login}
          lite={opening.lite === true}
          onClose={() => { setOpen(undefined); }}
          onChatStarted={setPending}
          onTerminalsStarted={setTerminals}
        />
      )}
      {pending && <NewChatOpener key={pending.start} pending={pending} onDone={done} />}
      {terminals && <TerminalWindowsOpener key={terminals.start} pending={terminals} onDone={terminalsDone} />}
    </>
  );
}

/** Opens the chat `pending` waits for once the chats slice lists it, or says it didn't show within newChatWaitMs. */
function NewChatOpener({ pending, onDone }: { readonly pending: PendingChat; readonly onDone: () => void }) {
  const chats = host.useHostState("chats")?.chats;
  const chat = chats ? newChatOn(chats, pending.login, pending.before) : undefined;

  useEffect(() => {
    if (!chat) return;
    openRoute({ kind: "cli", tabId: chat.chatId });
    onDone();
  }, [chat, onDone]);

  useEffect(() => {
    const timer = setTimeout(() => {
      toast({ kind: "warning", message: "The chat was started but didn't show up; ChatHost may still be opening it." });
      onDone();
    }, newChatWaitMs);
    return () => { clearTimeout(timer); };
  }, [onDone]);

  return null;
}

/**
 * Opens each terminal CLI `pending` waits for in its login's Windows Terminal window (cmd.cli.focus, which opens it as a tab
 * there when none is shown) as its tab docks, once each; done when all have, or after newTerminalsWaitMs.
 */
function TerminalWindowsOpener({ pending, onDone }: { readonly pending: PendingTerminals; readonly onDone: () => void }) {
  const logins = host.useHostState("tabs")?.logins;
  const focus = host.useHostCall("cmd.cli.focus");
  const opened = useRef(new Set<string>());
  const fresh = (logins ? newTerminalsOn(logins, pending.login, pending.before) : []).join("\n");

  useEffect(() => {
    for (const tabId of fresh ? fresh.split("\n") : []) {
      if (opened.current.has(tabId)) continue;
      opened.current.add(tabId);
      void focus.call(withPins({ tabId }));
    }
    if (opened.current.size >= pending.count) onDone();
    // The ids as one string: a new array comes with every tabs slice, and focus is the same call each render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [fresh, pending.count, onDone]);

  useEffect(() => {
    const timer = setTimeout(onDone, newTerminalsWaitMs);
    return () => { clearTimeout(timer); };
  }, [onDone]);

  return null;
}

const noPicks: NewCliPicks = { repo: "", kind: "terminal", elevated: false };

/** The repo the last CliLite started in, offered again next time. */
const LAST_LITE_REPO_KEY = "orch.cliLiteRepo";

/** Open CliLite's picks on `login`: provider Lite with its own default model, as a chat, the last repo it started in typed. */
const litePicks = (login: string | undefined): NewCliPicks => ({
  ...noPicks,
  ...(login ? { login } : {}),
  provider: liteProvider,
  model: "",
  kind: "chat",
  repo: localStorage.getItem(LAST_LITE_REPO_KEY) ?? "",
});

const errorText = (error: unknown): string => (error instanceof Error ? error.message : String(error));

const kindOptions: { value: CliPageKind; label: string; description: string }[] = [
  { value: "terminal", label: "Terminal", description: "A CLI under its own CliHost, as a tab of its login's window." },
  { value: "chat", label: "Chat", description: "A chat page here, on one repo." },
];

/**
 * WPF's NewCliWindow on the kit: a login (never the API key unless picked), a provider and its model from the Launcher's
 * list, one repo or folder or several (M.ORCH-T4985), terminal (the default) or chat, and elevation; Start runs cmd.cli.new once
 * per repo, which starts each CLI headless, and its tab docks once its host registers; a terminal one opens in its login's window
 * unless that's unticked. It always starts on this machine: a CLI runs on the machine whose UI starts it (owner, 2026-12-12,
 * M.ORCH-T4891), so there is no machine pick. Off Windows a CliHost shell can be picked in place of a provider (M.ORCH-T4663).
 * As Open CliLite (`lite`, M.ORCH-T5497) it asks only for repos or folders, starts a CliLite chat on each one after another,
 * says in one toast how many opened and which didn't and why, and shows the first that opens.
 */
export function NewCliDialog({
  login,
  lite = false,
  onClose,
  onChatStarted,
  onTerminalsStarted,
}: {
  readonly login?: string | undefined;
  readonly lite?: boolean;
  readonly onClose: () => void;
  readonly onChatStarted?: (pending: PendingChat) => void;
  readonly onTerminalsStarted?: (pending: PendingTerminals) => void;
}) {
  const logins = loginChoices(host.useHostState("logins")?.logins ?? []);
  const repos = host.useHostState("repos")?.repos ?? [];
  const chats = host.useHostState("chats")?.chats ?? [];
  const tabs = host.useHostState("tabs")?.logins ?? [];
  const preferences = host.useHostState("preferences");
  const shells = listedShells(host.useHostState("host.info"));
  const providersCall = host.useHostCall("cmd.cli.providers");
  const start = host.useHostCall("cmd.cli.new");
  const providers = providersCall.data ?? [];
  const [picks, setPicks] = useState<NewCliPicks>(() => (lite ? litePicks(login) : login ? { ...noPicks, login } : noPicks));
  const [openWindows, setOpenWindows] = useState(true);
  const [busy, setBusy] = useState(false);
  const form = resolveForm(picks, logins, providers);
  const targets = startRepos(form);
  const many = opensMany(form);

  useEffect(() => {
    void providersCall.call({});
    // Once per opening: the Launcher's providers don't change while the dialog is up.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const problem = formProblem(form, logins);
  const loginOptions = logins.map((l) => ({
        value: l.email,
        label: l.displayName === l.email ? l.email : `${l.displayName} (${l.email})`,
        disabled: loginProblem(l) !== undefined,
        description: loginProblem(l),
      }));
  const addRepo = (repo: string) => { setPicks((p) => ({ ...p, repos: withRepo(p.repos, repo), repo: "" })); };
  const submit = async () => {
    if (problem || busy) return;
    setBusy(true);
    try {
      if (form.kind === "chat" && targets.length <= 1) {
        const before = chatIdsOn(chats, form.login);
        const ok = await start.call(newCliParams(form, targets[0]));
        if (ok) {
          if (lite && targets[0]) localStorage.setItem(LAST_LITE_REPO_KEY, targets[0]);
          onChatStarted?.({ start: ++started, login: form.login, before });
          onClose();
        } else if (ok === false) toast({ kind: "warning", message: `${targets[0] ?? ""} didn't start; the log says why.` });
        return;
      }
      if (form.kind === "chat") {
        // One CliLite chat per repo, each started once the one before has answered (M.ORCH-T5497); only the first shown.
        const before = chatIdsOn(chats, form.login);
        const failed: { readonly repo: string; readonly why: string }[] = [];
        for (const repo of targets) {
          try {
            if ((await start.call(newCliParams(form, repo))) !== true) failed.push({ repo, why: "the log says why" });
          } catch (error) {
            failed.push({ repo, why: errorText(error) });
          }
        }
        const count = targets.length - failed.length;
        const what = isLite(form.provider) ? "CliLite" : form.provider;
        const first = targets.find((r) => !failed.some((f) => f.repo === r));
        if (lite && first) localStorage.setItem(LAST_LITE_REPO_KEY, first);
        if (count > 0) onChatStarted?.({ start: ++started, login: form.login, before });
        const opened = `Opened ${count.toLocaleString()} of ${targets.length.toLocaleString()} ${what} chats.`;
        toast({
          kind: failed.length === 0 ? "success" : count > 0 ? "warning" : "error",
          message:
            failed.length === 0
              ? `Opened ${count.toLocaleString()} ${what} chats; the first shows once it's up.`
              : `${opened} Not started: ${failed.map((f) => `${f.repo} (${f.why})`).join("; ")}.`,
        });
        if (failed.length === 0) onClose();
        else setPicks((p) => ({ ...p, repos: failed.map((f) => f.repo), repo: "" }));
        return;
      }
      // One cmd.cli.new kind terminal per repo, each its own CliHost CLI on the login (M.ORCH-T4985).
      const before = terminalIdsOn(tabs, form.login);
      const failed: string[] = [];
      for (const repo of targets) if (!(await start.call(newCliParams(form, repo)))) failed.push(repo);
      const count = targets.length - failed.length;
      const what = form.shell?.name ?? form.provider;
      // The login's Show CLI windows on opens each by itself (CliVisibility); else each opens here as its tab docks.
      if (count > 0 && openWindows && !form.shell && !showsCliWindow(preferences, form.login))
        onTerminalsStarted?.({ start: ++started, login: form.login, before, count });
      if (count > 0)
        toast({
          kind: "success",
          message:
            count === 1
              ? `Starting ${what} in ${targets.find((r) => !failed.includes(r)) ?? ""}; its tab opens once it's up.`
              : `Starting ${count.toLocaleString()} ${what} CLIs; each tab opens once it's up.`,
        });
      if (failed.length > 0) toast({ kind: "warning", message: `${failed.join(", ")} didn't start; the log says why.` });
      if (failed.length === 0) onClose();
      else setPicks((p) => ({ ...p, repos: failed, repo: "" }));
    } finally {
      setBusy(false);
    }
  };

  const models = modelsFor(providers, form.provider);
  const loginName = logins.find((l) => l.email === form.login)?.displayName ?? form.login;
  const typed = form.repo.trim();
  return (
    <Modal
      open
      title={lite ? `Open CliLite on ${loginName}` : "New CLI"}
      size="md"
      onClose={onClose}
      footer={
        <>
          <span className="orch-newcli__problem" role="status" data-testid="new-cli-problem">
            {start.error?.message ?? problem ?? ""}
          </span>
          <Button onClick={onClose}>Cancel</Button>
          <Button variant="primary" disabled={problem !== undefined || busy} onClick={() => void submit()}>
            {targets.length > 1 ? `Start ${targets.length.toLocaleString()}` : "Start"}
          </Button>
        </>
      }
    >
      <form className="orch-newcli" data-testid="new-cli-dialog" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
        {!lite && (
        <FormRow label="Login" hint={isApiKey(form.login) ? "Bills the API key's credits." : undefined}>
          <Select
            options={loginOptions}
            value={form.login || null}
            placeholder="No login signed in"
            onValueChange={(login) => { setPicks((p) => ({ ...p, login })); }}
          />
        </FormRow>
        )}
        {!lite && shells.length > 0 && (
          <FormRow label="Shell" hint={form.shell ? "Runs in the folder in place of a provider's CLI." : undefined}>
            <Select
              options={[{ value: "", label: "None: a provider's CLI" }, ...shells.map((s) => ({ value: s.name, label: s.name, description: s.command }))]}
              value={form.shell?.name ?? ""}
              onValueChange={(name) => { setPicks((p) => ({ ...p, shell: shells.find((s) => s.name === name) })); }}
            />
          </FormRow>
        )}
        {!lite && (
          <>
        <FormRow label="Provider">
          <Select
            options={providers.map((p) => ({ value: p.key, label: p.name }))}
            value={form.provider}
            disabled={form.shell !== undefined}
            onValueChange={(provider) => { setPicks((p) => ({ ...p, provider, model: undefined })); }}
          />
        </FormRow>
        <FormRow label="Model">
          <Select
            options={[{ value: "", label: "The provider's default" }, ...models.map((m) => ({ value: m, label: m }))]}
            value={form.model}
            disabled={form.shell !== undefined}
            onValueChange={(model) => { setPicks((p) => ({ ...p, model })); }}
          />
        </FormRow>
        <FormRow label="Opens as">
          <Select<CliPageKind>
            options={kindOptions}
            value={form.kind}
            disabled={form.shell !== undefined}
            onValueChange={(kind) => { setPicks((p) => ({ ...p, kind })); }}
          />
        </FormRow>
          </>
        )}
        <FormRow
          label="Repos or folders"
          hint={
            !many
              ? "A repo from the list, or a folder's full path."
              : lite
                ? "Pick several, or type folders' full paths, to open a CliLite on each."
                : "Pick several to start one CLI on each."
          }
        >
          <Combo
            options={repos.map((r) => ({ value: r.name, label: r.name, description: r.path }))}
            value={form.repo}
            filter
            placeholder="Repo name or C:\path\to\folder"
            onValueChange={(repo) => { setPicks((p) => ({ ...p, repo })); }}
            onSelectOption={(option) => {
              if (!many) setPicks((p) => ({ ...p, repo: option.value }));
              else addRepo(option.value);
            }}
          />
        </FormRow>
        {many && ((form.repos?.length ?? 0) > 0 || typed !== "") && (
          <div className="orch-newcli__repos" data-testid="new-cli-repos">
            {form.repos?.map((repo) => (
              <Chip key={repo} onRemove={() => { setPicks((p) => ({ ...p, repos: withoutRepo(p.repos, repo) })); }}>
                {repo}
              </Chip>
            ))}
            {typed !== "" && (
              <Button size="sm" onClick={() => { addRepo(typed); }}>
                Add {typed}
              </Button>
            )}
          </div>
        )}
        {form.kind === "terminal" && !form.shell && (
          <FormRow label="Window">
            <Checkbox checked={openWindows} onCheckedChange={setOpenWindows}>
              Open each in {`${loginName}'s`} window
            </Checkbox>
          </FormRow>
        )}
        {!lite && (
        <FormRow label="Elevation" hint={form.elevated ? (form.kind === "chat" ? "Windows asks for consent when its first message starts it." : "An elevated CLI opens as a terminal.") : undefined}>
          <Checkbox checked={form.elevated} disabled={form.shell !== undefined} onCheckedChange={(elevated) => { setPicks((p) => ({ ...p, elevated })); }}>
            Run as administrator
          </Checkbox>
        </FormRow>
        )}
      </form>
    </Modal>
  );
}
