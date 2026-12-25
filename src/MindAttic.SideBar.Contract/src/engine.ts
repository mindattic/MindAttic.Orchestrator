import { defineContract, t, type ObjectSchema, type Schema, type Shape } from '@mindattic/electron-bridge/contract';

// The Engine API (M.ORCH-T5042, docs/SERVICES.md): the one way into the engine, served by the daemon
// (MindAttic.Orchestrator.Daemon) on the kit's loopback host at /engine, found through
// %LOCALAPPDATA%\MindAttic\Orchestrator.Engine\uihost.json and its user-only uihost.token, as UiHost's /ui is.
// Methods are `engine.<area>.<verb>`. Bump `version` when a method's shape changes; engine.ping answers it.

function method<P extends ObjectSchema<Shape>, R extends Schema>(params: P, result: R, description: string) {
  return { params, result, description };
}

export default defineContract({
  name: 'Engine',
  namespace: 'MindAttic.SideBar.Engine.Contract',
  methods: {
    'engine.ping': method(
      t.object({}),
      t
        .object({
          apiVersion: t.integer().describe('The Engine API version this daemon serves.'),
          version: t.string().describe("The daemon build's version."),
          pid: t.integer(),
          startedAt: t.string().describe('ISO 8601 UTC time the daemon started.'),
          machine: t.string(),
        })
        .named('EnginePing'),
      'Whether the daemon answers, and which build it is.',
    ),
    'engine.logins.list': method(
      t.object({}),
      t
        .object({
          logins: t.array(
            t
              .object({
                email: t.string(),
                alias: t.string().describe("The login's alias, as its window and tab name it."),
                initials: t.string(),
                tabColor: t.string(),
                plan: t.nullable(t.string().describe('The plan as its sign-in names it ("Ultra", "Team · Max"); null when signed out or unnamed.')),
                planKind: t.enum(['ultra', 'team', 'other', 'none']).named('EnginePlanKind'),
                signedIn: t.boolean().describe('A Claude login is signed in here as this member (not borrowed from another).'),
                locked: t.boolean(),
              })
              .named('EngineLogin'),
          ),
        })
        .named('EngineLogins'),
      "This machine's logins under .claude-accounts, by email.",
    ),
    'engine.logins.signIn': method(
      t.object({ email: t.string().describe('The login to sign in.') }),
      t
        .object({
          ok: t.boolean(),
          id: t.nullable(t.string().describe("The sign-in's CliHost session id.")),
          message: t.string().describe('What the person does next, or why it was not opened.'),
        })
        .named('EngineSignInStarted'),
      "Opens a login's browser sign-in (claude auth login on that login's own config folder) in a CliHost of its own; one at a time. Never the API key.",
    ),
    'engine.logins.signInState': method(
      t.object({ id: t.string().describe("engine.logins.signIn's id.") }),
      t
        .object({
          state: t.enum(['waiting', 'signedIn', 'failed']).named('EngineSignInPhase'),
          message: t.string().describe('What the person does next, or how it ended. Never a token or a code.'),
          plan: t.nullable(t.string().describe('The plan as the sign-in names it, once signed in.')),
        })
        .named('EngineSignInState'),
      'How a sign-in stands.',
    ),
    'engine.projects.list': method(
      t.object({}),
      t
        .object({
          projects: t.array(
            t
              .object({
                name: t.string(),
                path: t.string().describe('Its checkout on this machine.'),
                repoUrl: t.nullable(t.string()),
                cloned: t.boolean(),
              })
              .named('EngineProject'),
          ),
        })
        .named('EngineProjects'),
      "The workspace's repos (the project roster).",
    ),
    'engine.cli.start': method(
      t.object({
        login: t.string().describe('The login (an email) it runs on; empty for the global login. Not read for a commandLine.'),
        project: t.string().describe("A roster repo's name, or a folder's full path."),
        mode: t.enum(['terminal', 'chat']).named('EngineCliMode').describe('terminal: its own CliHost; chat: a ChatHost chat.'),
        provider: t.optional(t.string().describe('A Launcher provider key; none is Claude.')),
        model: t.optional(t.string()),
        prompt: t.optional(t.string().describe('Its first prompt.')),
        elevated: t.optional(t.boolean()),
        commandLine: t.optional(t.string().describe('A raw Windows command line run in the project in place of a provider CLI, on no login.')),
        title: t.optional(t.string().describe("The commandLine's tab title.")),
        pane: t.optional(
          t.string().describe("A whole tab request (PaneBroker's JSON), started exactly as given: a restored tab's. login and project are then only for the log."),
        ),
      }),
      t
        .object({
          ok: t.boolean(),
          id: t.nullable(t.string().describe("The CliHost session id (pipe mindattic-term-<user>-<id>), or a chat's id.")),
          message: t.string().describe('What happened, or why it was not started.'),
        })
        .named('EngineCliStarted'),
      'Starts one CLI: the daemon is the only parent of its CliHost, with that login\'s environment.',
    ),
    'engine.cli.stop': method(
      t.object({ id: t.string().describe('A CliHost session id.') }),
      t.object({ ok: t.boolean(), message: t.string() }).named('EngineCliStopped'),
      'Ends one CLI and its CliHost.',
    ),
    'engine.cli.list': method(
      t.object({}),
      t
        .object({
          clis: t.array(
            t
              .object({
                id: t.string(),
                pipe: t.string(),
                hostPid: t.integer(),
                title: t.nullable(t.string()),
                login: t.nullable(t.string()),
                repo: t.nullable(t.string()),
                cwd: t.nullable(t.string()),
                state: t.string().describe('running or exited.'),
                startedUtc: t.string().describe('ISO 8601 UTC time.'),
                isMenu: t.boolean(),
                pane: t.nullable(t.string().describe("Its tab request (PaneBroker's JSON) when it has one.")),
              })
              .named('EngineCli'),
          ),
        })
        .named('EngineClis'),
      "Every CLI's CliHost on this machine, from the CliHosts' registry.",
    ),
  },
  state: {},
  events: {},
});
