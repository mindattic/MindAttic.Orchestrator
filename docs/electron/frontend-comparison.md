---
layer: design
status: draft
ticket: M.ORCH-T4272
---
# Frontend comparison: metrics and decision rule

Epic M.ORCH-T3575, feature M.ORCH-T3944 (stress harness), story M.ORCH-T4155 (Runs, soak and report). Owner direction
2026-12-07 (M.ORCH-T3807): three frontends on one .NET backend, all fully working, all tested, then compared. This is the
one results document; it replaces the `shell-comparison.md` that older ticket text names.

This document says what is measured, how, and how the numbers become a recommendation. The result tables are empty:
no run has been made. The rule in section 4 is a **draft until the owner confirms it**, and the choice between
frontends is the owner's, not the report's.

## 1. What is compared

| Frontend | Exe (setting `frontends[].exe`) | State | Reference |
|---|---|---|---|
| Electron | `MindAttic.Orchestrator.Electron.exe` | the shell and renderer are built | [frontends.md](frontends.md), [parity.md](parity.md) |
| Tauri | `MindAttic.Orchestrator.Tauri.exe` | the shell is built around the same renderer; `/term` and `/chat` relays are separate tickets (M.ORCH-T4170, M.ORCH-T4178) | [frontends.md](frontends.md) section 1 |
| WPF shell | `MindAttic.Orchestrator.WpfShell.exe` | the same renderer in WebView2 (M.ORCH-T4578): the WPF kit's `WebShellWindow`, registered as Platform `WPF`, so its routes are Electron's (M.ORCH-T4588); its `bridge`, `term` and `chat` streams relay to UiHost and ChatHost (M.ORCH-T4585, M.ORCH-T4719). Built: Open in own window, deep links, its own WebView2 user data folder, dropped paths, the tray. Not built: native application menus and global shortcuts (the kit reports them off) and a second launch's other arguments. The harness drives it as `wpf` with the `webview2` engine, like MAUI (M.ORCH-T4537) | [wpf-shell.md](wpf-shell.md), [frontends.md](frontends.md) sections 1 and 3 |
| MAUI | `MindAttic.Orchestrator.Maui.exe` | the same renderer in WinUI's WebView2 (M.ORCH-T4578) | [maui.md](maui.md) |

All four attach to the same UiHost and run the same renderer. None runs a CLI or holds dashboard logic, so a difference
between them is the cost of the shell, not of the work or the pages. A frontend that cannot yet show a load is not
comparable on that row until it can; the report marks that row "not comparable", not as a number.

## 2. How a run is made

The harness is `tools/frontend-stress` (`frontend-stress.dll`), run through `tools\frontend-stress.ps1`. It measures
each frontend from outside and changes none of them. Its CLIs are fake programs hosted by TermHost and its chats a fake
engine, so a run spends no Claude usage.

- Every count and threshold below is a setting in `tools/frontend-stress/stress.settings.json`, with the same default
  in `StressOptions.cs` and a command-line option (`frontend-stress --help`). This document names settings and does not
  copy their values; read the values from the settings file.
- Frontends run one at a time. A run is one frontend, one scenario and one CLI count: load starts, `settleSeconds` pass
  unmeasured, then `measureSeconds` are sampled every `sampleSeconds`. Each run is repeated `repeats` times.
- Scenarios (`scenarios`): `idle` (CLI count 0, no bytes) and `stream` (the run's `cliCounts`, each CLI writing
  `bytesPerSecondPerCli` bytes a second). A scenario may name its own counts and rate.
- The soak holds one load for `soakHours` per frontend.
- Results go to `<resultsRoot>\results\<utc>\<frontend>\`; `resultsRoot` empty means the workspace temp root's
  `frontend-stress` folder, never the repo.
- `frontend-stress plan` (or `tools\frontend-stress.ps1 -Plan`) prints the matrix and the total time and starts nothing.
- A stress run, a soak and a test-suite run are started only by the owner or a run the owner authorises.

## 3. Metrics

Each row says what is read, where, and the harness setting that bounds it. "Process tree" means the frontend's exe and
every child it started (the webview and renderer processes of Electron and Tauri, the .NET host and webview of MAUI);
UiHost, TermHost and the fake CLIs are not counted, because they are the same for every frontend.

| # | Metric | Definition | How it is measured | Setting |
|---|---|---|---|---|
| M1 | Installed size | bytes of the released frontend: the exe, plus every file it needs beside it | sum of file sizes of the release output that `frontends[].exe` points into, taken once per frontend before any run | none |
| M2 | Cold start | seconds from launching the exe to the first slice shown, with the machine's file cache not warmed for this exe | process start time to the frontend's first read of a slice from UiHost, UiHost already running | `repeats` |
| M3 | Warm start | the same, launched again right after closing, caches warm | as M2, second launch | `repeats` |
| M4 | Idle RAM | working set of the process tree, summed, with no CLI streaming | `idle` scenario, mean of the samples in the measure window | `settleSeconds`, `measureSeconds`, `sampleSeconds`, `repeats` |
| M5 | Idle CPU | CPU time of the process tree as a share of one core, no CLI streaming | `idle` scenario, CPU-time delta over the measure window | as M4 |
| M6 | Loaded RAM | working set of the process tree, summed, at each CLI count | `stream` scenario at each of `cliCounts`, mean over the measure window | as M4, plus `cliCounts`, `bytesPerSecondPerCli` |
| M7 | Loaded CPU | as M5 at each CLI count | `stream` scenario at each of `cliCounts` | as M6 |
| M8 | Frame stalls | the longest time the frontend goes without answering, and how many times it passes the stall limit | a probe to the frontend during the measure window; a stall is a gap longer than the limit | `thresholds.stallMs` |
| M9 | Tab switch time | milliseconds from selecting a CLI tab to its terminal showing current output | scripted tab switches across the streaming CLIs during the measure window; median and p95 | `cliCounts` |
| M10 | Input-to-echo | milliseconds from a keystroke sent through the frontend to the echoed bytes reaching its terminal | keystrokes into a fake CLI that echoes, p95 over the measure window | `thresholds.echoMs` |
| M11 | Slice latency across two nodes | milliseconds from a change on a mesh peer to the frontend showing it | the `mesh-latency` verb: a peer changes a slice, the frontend's read of it is timed | none |
| M12 | Soak growth | slope of the process tree's working set over the soak, in MB per hour | linear fit of the soak's samples, after the settle time | `soakHours`, `thresholds.leakMbPerHour` |
| M13 | Crash | whether the frontend process exits or fails to answer for the whole run | process watched for the length of every run and the soak | none |
| M14 | Test results | pass and fail counts of the frontend's own suites | the suites below, run by the owner | none |

Sampling reads the process tree from outside (the `sample` verb): a frontend is never instrumented, so the numbers are
what the operating system reports for it.

Test suites behind M14, each as the repo has it today:

| Frontend | Suite |
|---|---|
| Electron | `npm test` (`node --test test/*.test.ts`), `npm run typecheck`, `npm run test:e2e` (Playwright, `e2e`) in `src/MindAttic.Orchestrator.Electron` |
| Tauri | `npm run typecheck` in `src/MindAttic.Orchestrator.Tauri`; it has no test script yet |
| WPF shell | none of its own; it shows Electron's renderer, whose suites are above |
| MAUI + Blazor | `tests/MindAttic.Orchestrator.Blazor.Tests` (bUnit; the host-finding tests are written and not run, M.ORCH-T4287) |

A single script that runs every suite is M.ORCH-T4276.

### 3.1 What the harness can measure today

The harness has eight verbs: `plan`, `load`, `sample`, `measure`, `run`, `soak`, `mesh-latency` and `report`. In the
code four are built: `plan` (M.ORCH-T4180), `load` (fake CLIs in stress-N tabs, and with `chats` above 0 fake chats on a
fake ChatHost: M.ORCH-T4777), `sample` (M.ORCH-T4266) and `measure` (start times and install size, M.ORCH-T4268; stalls,
tab switches and input-to-echo while the stress-N tabs stream, M.ORCH-T4771 and M.ORCH-T4270). The other four (`run`,
`soak`, `mesh-latency`, `report`) print "not built yet" and exit with code 3. Nothing has been measured yet:

| Metric | Needs verb | State |
|---|---|---|
| M1, M2, M3 | `measure` | built, not run |
| M4 to M7 | `load`, `sample` | built, not run |
| M8, M9, M10 | `load`, `measure` | built, not run; M10 through a frontend is a best case (the first paint after the keystroke), the floor through UiHost's /term is exact |
| M12 | `soak` | not built |
| M11 | `mesh-latency` | not built; it also needs a second node |
| M13 | `run`, `soak` | not built |
| M14 | none | the suites are the frontends' own; the script that runs them is M.ORCH-T4276 |

The report that writes the tables from a results folder is the `report` verb (M.ORCH-T4275), also not built. Which
frontends can be measured is set by section 1: since M.ORCH-T4578 all four show the same renderer, and the harness
drives each through its Chromium debugging port (`electron`, `tauri`, `maui` and `wpf`).

## 4. Decision rule (draft)

The rule turns the tables into a recommendation, "keep one" or "keep several". Every limit is a harness setting; the
rule holds no number of its own.

**Step 1: a frontend is out if any of these is true.** A frontend that is out is not ranked.

1. It crashes in any run or in the soak (M13).
2. Its soak growth (M12) is past `thresholds.leakMbPerHour`.
3. At the highest count in `cliCounts` (32 in the settings file), its input-to-echo p95 (M10) is past
   `thresholds.echoMs`, or it stalls (M8) past `thresholds.stallMs`.

The harness already fails a single run on the second and third of these; the rule applies them to the highest count.

**Step 2: the rest are ranked** by loaded RAM (M6 at the highest count), then loaded CPU (M7), then cold start (M2). A
later key breaks a tie on an earlier one only when the earlier numbers are inside the tie margin (step 3).

**Step 3: how many are kept.**

- One frontend is kept when exactly one frontend is left, or when the top-ranked one is not tied with another inside the
  margin and no frontend left out of the pick serves a platform the top one cannot reach.
- More than one is kept only for a reason this document can name:
  - a platform another cannot reach. Today the one named case is that MAUI has no Linux desktop target
    ([maui.md](maui.md)), so a Linux node needs Electron or Tauri whatever the ranking says;
  - a tie: two frontends inside the stated margin on every ranking key.
- The tie margin is the setting `thresholds.tieMarginPercent` (`--tie-margin-percent`), added with the report generator
  (M.ORCH-T4275): `frontend-stress report [run folder] [measure folder]` writes report.md beside run.json with these tables
  and this rule's outcome.
- "Crash" has no setting; any exit of the frontend process that the harness did not cause counts.

**Step 4: the report prints the outcome and the reason**, naming the metric and the setting that decided each frontend
that is out, and the key that separated the ranked ones. It does not pick for the owner; it prints a recommendation, and
the owner confirms the rule and the pick.

## 5. Results

The tables between the markers are filled by the report generator (M.ORCH-T4275). The marker lines below are the
proposed names; the generator has not been written, so they change if it needs other ones. Nothing is entered by hand.
A cell is empty until a run fills it. No frontend has been measured; the WPF shell's rows are measurable through the
`webview2` engine (M.ORCH-T4537) and not measured.

### First quick pass, 2026-12-12 on SnowCrash (partial, M.ORCH-T4277)

`frontend-stress run --repeats 1` (v1455 installed, 16384 bytes a second a fake CLI), each frontend started by the harness on
a throwaway profile and sampled for 120 s after 30 s settling, its own process tree only. One repeat, so the numbers are
indicative, not settled. The 32-CLI step was stopped partway when Claude Code ended the run for low machine memory
(3.9 GB free), so it has no rows. The idle Electron row overlapped a build on the same machine.

| Scenario | CLIs | Frontend | Repeats | Private MB | Working set MB | CPU (cores) | Handles | Threads | Note |
|---|---:|---|---:|---:|---:|---:|---:|---:|---|
| idle | 0 | electron | 1 | 248.4 | 425.7 | 0.000 | 2524 | 148 |  |
| idle | 0 | maui | 1 | 390.2 | 584.6 | 0.332 | 4178 | 221 |  |
| idle | 0 | tauri | 1 | 298.4 | 424.4 | 0.308 | 3281 | 199 |  |
| idle | 0 | wpf | 1 | 353.8 | 530.3 | 0.299 | 3791 | 194 |  |
| stream | 4 | electron | 1 | 299.9 | 458.5 | 0.778 | 2546 | 150 |  |
| stream | 4 | maui | 1 | 426.9 | 609.5 | 0.292 | 4268 | 237 |  |
| stream | 4 | tauri | 1 | 331.1 | 446.3 | 0.277 | 3296 | 203 |  |
| stream | 4 | wpf | 1 | 375.5 | 553.9 | 0.292 | 3808 | 202 |  |
| stream | 16 | electron | 1 | 300.1 | 457.6 | 0.398 | 2542 | 150 |  |
| stream | 16 | maui | 1 | 431.5 | 616.7 | 0.415 | 4266 | 237 |  |
| stream | 16 | tauri | 1 | 331.0 | 447.6 | 0.409 | 3329 | 208 |  |
| stream | 16 | wpf | 1 | 378.5 | 559.7 | 0.386 | 3827 | 201 |  |

What it shows so far: Electron uses the least memory at every load (about 300 MB private at 4 and 16 CLIs, against Tauri
331, the WPF shell 378 and MAUI 431), and the three WebView2 frontends hold about 0.3 of a core even idle. CPU under load
is within 10% across all four. On the draft rule at 16 CLIs Electron ranks first and Tauri is tied with it inside the 10%
margin, so the draft recommendation is "keep Electron and Tauri". That needs the 32-CLI step, three repeats, startup and
responsiveness (measure) and a soak before it means anything.

### 5.1 Installed size and start (M1 to M3)

<!-- results:size-start:begin -->

| Frontend | Installed size (M1) | Cold start (M2) | Warm start (M3) |
|---|---|---|---|
| Electron | | | |
| Tauri | | | |
| WPF shell | | | |
| MAUI | | | |

<!-- results:size-start:end -->

### 5.2 Idle (M4, M5)

<!-- results:idle:begin -->

| Frontend | Idle RAM | Idle CPU |
|---|---|---|
| Electron | | |
| Tauri | | |
| WPF shell | | |
| MAUI | | |

<!-- results:idle:end -->

### 5.3 Loaded RAM and CPU (M6, M7)

One row per frontend and CLI count; the counts are the `cliCounts` setting.

<!-- results:loaded:begin -->

| Frontend | CLIs | Loaded RAM | Loaded CPU |
|---|---|---|---|
| Electron | 4 | | |
| Electron | 16 | | |
| Electron | 32 | | |
| Tauri | 4 | | |
| Tauri | 16 | | |
| Tauri | 32 | | |
| WPF shell | 4 | | |
| MAUI | 4 | | |
| WPF shell | 16 | | |
| MAUI | 16 | | |
| WPF shell | 32 | | |
| MAUI | 32 | | |

<!-- results:loaded:end -->

### 5.4 Responsiveness (M8 to M10)

<!-- results:responsiveness:begin -->

| Frontend | CLIs | Longest stall | Stalls past limit | Tab switch p95 | Input-to-echo p95 |
|---|---|---|---|---|---|
| Electron | 4 | | | | |
| Electron | 16 | | | | |
| Electron | 32 | | | | |
| Tauri | 4 | | | | |
| Tauri | 16 | | | | |
| Tauri | 32 | | | | |
| WPF shell | 4 | | | | |
| MAUI | 4 | | | | |
| WPF shell | 16 | | | | |
| MAUI | 16 | | | | |
| WPF shell | 32 | | | | |
| MAUI | 32 | | | | |

<!-- results:responsiveness:end -->

### 5.5 Mesh, soak, crashes and tests (M11 to M14)

<!-- results:soak-tests:begin -->

| Frontend | Slice latency across two nodes | Soak growth (MB per hour) | Crashes | Tests passed | Tests failed |
|---|---|---|---|---|---|
| Electron | | | | | |
| Tauri | | | | | |
| WPF shell | | | | | |
| MAUI | | | | | |

<!-- results:soak-tests:end -->

### 5.6 Outcome

<!-- results:outcome:begin -->

| Frontend | Out (step 1) and why | Rank (step 2) |
|---|---|---|
| Electron | | |
| Tauri | | |
| WPF shell | | |
| MAUI | | |

Recommendation (keep one or keep several, and why):

<!-- results:outcome:end -->

The owner's decision is recorded on the ticket that closes the comparison, not in this file.
