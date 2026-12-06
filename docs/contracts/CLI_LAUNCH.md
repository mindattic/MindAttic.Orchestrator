# CLI launch contract (M.ORCH-T3316)

Everything needed to start a vanilla CLI (claude.exe, or another provider's) for a login in a repo, and what each field
becomes on its command line. The record is `CliLaunchSpec` in
`src/MindAttic.Orchestrator.Core/Sessions/CliLaunchSpec.cs`; this page is its contract.

Consumers: Claude panes launching claude.exe (M.ORCH-T3321), other providers, clone-on-open (M.ORCH-T3345) and
start-on-a-peer (M.ORCH-T2868, `POST /sessions`).

## Precondition

The checkout is ensured before launch: `WorkingDirectory` is the repo's own checkout on main, already cloned and current
(clone-on-open does that, M.ORCH-T3345). Launching never clones or pulls.

## One path: TermHost

A CLI never starts on its own. `CliLaunchSpec.ToTermLaunchSpec()` makes the `TermLaunchSpec` that `TermLauncher.Start`
already takes, so every CLI runs under its own TermHost (ConPTY, replay, the session pipe, the mesh mirror) the way every
hosted pane does today:

```
MindAttic.Orchestrator.TermHost --launch --id <id> --cwd <WorkingDirectory> --title <Title> --login <LoginEmail>
    --repo <RepoFullName> [--input-handoff <s>] -- "<ExePath> [<ProviderArguments>] [--resume <id>] [--model <id>] [<SeedPrompt>]"
```

The CLI's variables (`CLAUDE_CONFIG_DIR`, the agent id, a provider's Vault key) are set on the launching process's
environment, which the host and its CLI inherit, never on a command line, so nothing secret shows in a process list.
A host the gateway starts under a member's own Windows account takes the same variables as
`--env KEY=VALUE` instead, with `%VARIABLES%` expanded from that account (`GatewayMemberHosts.CommandLine`).

## Fields

| Field | Becomes | Notes |
| --- | --- | --- |
| `Provider` | which CLI and which variables | `Claude` (default), `Codex`, `Gemini` or `Kimi`. Codex and Gemini get their Vault key's variable (`ProviderCredentials.EnvironmentFor`). |
| `ExePath` | the command after `--` | A full path, or a name on PATH (`claude`, `codex`, `agy`, `kimi`). |
| `ProviderArguments` | the CLI's first arguments | The flags the provider always runs with, from `ProviderCommands` (M.ORCH-T3322): Codex `--dangerously-bypass-approvals-and-sandbox`, Gemini (`agy`) `--dangerously-skip-permissions`, Kimi `--yolo`; empty for Claude. Held by the Orchestrator, not read from the Launcher's `AgentProviderRegistry`. |
| `WorkingDirectory` | host `--cwd` | The CLI's current directory: the repo's checkout. |
| `RepoFullName` | host `--repo` | The registry record's repo ("MindAttic.Orchestrator"); also the title when `Title` is null. |
| `LoginEmail` | host `--login` | The registry record's login; null for the global login. |
| `ConfigDir` | `CLAUDE_CONFIG_DIR` on the environment | Claude only: the login's own folder (`%USERPROFILE%\.claude-accounts\<email>`). Null runs on the global login. |
| `ResumeSession` | `--resume <id>` | Claude only. A resumed CLI gets no seed prompt. |
| `SeedPrompt` | the CLI's last argument | The first prompt; quotes become `'` and newlines spaces (`SessionControl.SafePrompt`). Null starts the CLI idle. |
| `Model` | `--model <id>` | Null keeps the CLI's own default. |
| `AgentId` | `MINDATTIC_AGENT_ID` on the environment | The agent it runs as (M.ORCH-T1743); the host stamps it on the session's record. |
| `Title` | host `--title` | Until the CLI sets its own; defaults to `RepoFullName`. |
| `HostMode` | the viewer, not the command line | See below. |

A `ConfigDir` or `ResumeSession` on any provider other than Claude is refused (`InvalidOperationException`): they have no
equivalent.

## Host mode

From the CLI hosting decision (M.ORCH-T3310). The TermHost and its command line are the same in every mode; only what shows
the session differs:

- `Window` (default): its own top-level TermViewer window (`--own`, M.ORCH-T3329), while the machine's CliWindows setting
  is on (M.ORCH-T3331). The dashboard holds a headless tap on it for exit and usage (M.ORCH-T3330).
- `Tab`: a tab of its login's Terminals panel: CliWindows off, the phone/RDP layout, or a host that can't serve several viewers.
- `Headless`: no viewer; it runs undocked (M.ORCH-T1448) until docked.

## Example

```
Provider=Claude, ExePath=claude, WorkingDirectory=D:\Projects\MindAttic\MindAttic.Orchestrator,
RepoFullName=MindAttic.Orchestrator, LoginEmail=someone@example.com,
ConfigDir=C:\Users\someone\.claude-accounts\someone@example.com, Model=claude-opus-5-5, SeedPrompt=Work on M.ORCH-T1
```

starts, with `CLAUDE_CONFIG_DIR` on its environment:

```
TermHost --launch --id <id> --cwd D:\Projects\MindAttic\MindAttic.Orchestrator --title MindAttic.Orchestrator
    --login someone@example.com --repo MindAttic.Orchestrator -- "claude --model claude-opus-5-5 \"Work on M.ORCH-T1\""
```
