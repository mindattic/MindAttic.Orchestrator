# Soak runs and node admission

How a node decides whether one more CLI or subagent may start, every setting that decision reads, how to run
`orchestrator soak`, and how to read `orchestrator health --week` afterwards (M.ORCH-T3161, under M.ORCH-T3121).

## How admission decides

There is one admission check, `NodeAdmission` (src/MindAttic.SideBar.Core/Activity/NodeAdmission.cs,
M.ORCH-T3155). Everything that starts work asks it: `next --claim`, /allocate, the dashboard, CLI starts, branch builds
and milestones (M.ORCH-T3156), so none of them disagree.

One `GetPerformanceInfo` call reads free RAM, RAM in use, commit charge and limit, and kernel handles together. Each
resource is judged against three lines, tight, critical and emergency, and the node's level is the worst of them:

| Resource | When it is judged | Lines (tight / critical / emergency) |
|---|---|---|
| Free RAM | only once RAM in use reaches `MemoryGuardStartPercent` (the guard is "dormant" below it) | `MemoryTightGb` / `MemoryCriticalGb` / `MemoryEmergencyGb` |
| Free RAM, percent kept free | always, dormant or not (M.ORCH-T5722) | `MemoryReservePercent` of all RAM / none / none |
| Commit, fixed pagefile | only while awake, and only when the pagefile has a fixed size | `MemoryTightCommitPercent` / `MemoryCriticalCommitPercent` / `MemoryEmergencyCommitPercent` |
| Commit, always | always, dormant or not, any pagefile (commit ran out on 2026-12-04 while the guard slept) | `AdmissionCommitTightPercent` / `AdmissionCommitCriticalPercent` / `AdmissionCommitEmergencyPercent` |
| Kernel handles | always | `AdmissionHandleTightCount` / `AdmissionHandleCriticalCount` / `AdmissionHandleEmergencyCount` |

A start is admitted only at level **Ok** and only when at least one more fits. How many fit is the least of three counts:

- **RAM:** free GB above the higher of the percent kept free and, once awake, `MemoryTightGb`, divided by the per-subagent RAM cost.
- **Commit:** room under the commit hold line in force, divided by the per-subagent commit cost.
- **Handles:** room under `AdmissionHandleTightCount`, divided by the per-subagent handle cost.

The per-subagent costs are learned per machine (`AgentCostLearning`, M.ORCH-T3159) and held between their min and max
settings, or taken as configured when learning is off.

Levels go up at once and come down one step at a time. Coming down needs the reading to clear the line by the resume
margins (`MemoryResumeMarginGb`, `MemoryResumeMarginCommit`, `AdmissionResumeMarginHandles`), so a node at the edge
doesn't flap. Every line is a hard cutoff near real exhaustion, not a throttle while there's room: heavy load is the goal.

## Every setting it reads

All are Vault settings with their own LampSettingsTests case. Defaults as shipped:

| Setting | Default | Meaning |
|---|---|---|
| `MemoryGuard` | true | the guard is on |
| `MemoryGuardStartPercent` | 98 | RAM in use (%) at which free RAM and fixed-pagefile commit start being judged |
| `MemoryReservePercent` / `MemoryReserveResumePercent` | 15 / 2 | percent of all RAM kept free, under which nothing new starts, and the points past it to start again |
| `MemoryTightGb` / `MemoryCriticalGb` / `MemoryEmergencyGb` | 4 / 2 / 1 | free RAM lines (GB) |
| `MemoryTightCommitPercent` / `MemoryCriticalCommitPercent` / `MemoryEmergencyCommitPercent` | 80 / 88 / 94 | commit lines with a fixed pagefile |
| `AdmissionCommitTightPercent` / `AdmissionCommitCriticalPercent` / `AdmissionCommitEmergencyPercent` | 95 / 97 / 99 | commit lines judged always |
| `AdmissionHandleTightCount` / `AdmissionHandleCriticalCount` / `AdmissionHandleEmergencyCount` | 2,000,000 / 2,500,000 / 3,000,000 | kernel handle lines |
| `MemoryResumeMarginGb` / `MemoryResumeMarginCommit` / `AdmissionResumeMarginHandles` | 2 / 5 / 100,000 | how far past a line a reading must be to step down |
| `MemoryPerSubagentGb` | 1 | RAM per subagent when not learned |
| `AdmissionPerSubagentCommitGb` | 1.5 | commit per subagent when not learned |
| `AdmissionPerSubagentHandles` | 20,000 | handles per subagent when not learned |
| `AgentCostLearn` / `AgentCostLearnWeight` | true / 0.2 | learn the per-subagent cost on this machine, and how fast |
| `MemoryPerSubagentMinGb` / `MemoryPerSubagentMaxGb` | 0.25 / 4 | bounds on the learned RAM cost |
| `AdmissionPerSubagentCommitMinGb` / `AdmissionPerSubagentCommitMaxGb` | 0.5 / 6 | bounds on the learned commit cost |
| `AdmissionPerSubagentHandlesMin` / `AdmissionPerSubagentHandlesMax` | 2,000 / 100,000 | bounds on the learned handle cost |
| `LeakGrowthMbPerDay` / `LeakGrowthHandlesPerDay` | 200 / 5000 | growth per day that `health --week` and the soak verdict flag as a leak |

## Running a soak

`orchestrator soak` (M.ORCH-T3152) keeps N fake agents running for H hours and samples the node every minute. A fake
agent is this CLI's hidden `soak-stub` under its own unlisted CliHost: it holds M MB, writes a line every 2 seconds and
exits after about `--agent-minutes`, then its slot is started again. Each start goes through `NodeAdmission`, so a soak
also shows admission holding back. **It spends no LLM usage.**

```
orchestrator soak --agents 8 --hours 72 --mb-per-agent 300
```

| Option | Default | Meaning |
|---|---|---|
| `--agents N` | 4 | fake agents kept running (1-500) |
| `--hours H` | 1 | how long it runs (at most 336) |
| `--mb-per-agent M` | 200 | MB each fake agent allocates and holds |
| `--agent-minutes MIN` | 3 | about how long each lives before it's restarted |
| `--sample-seconds S` | 60 | seconds between health samples (at least 5) |
| `--long-running-minutes MIN` | 60 | least minutes a process must be sampled before it's judged for a leak |
| `--csv PATH` | soak-&lt;time&gt;.csv | where the samples go |
| `--verdict CSV` | | judge an earlier run's CSV and exit 0 or 2, running nothing |

Each sample row holds the node's admission level, free RAM, commit and handles, plus private MB and handles for the
dashboard, daemon, gateway, other CliHosts and the soak process itself. Reaching the emergency line ends every stub and
stops the run. Ctrl+C ends it early and still judges what was sampled.

**Exit codes.** 0 passed; 2 when any sample hit the emergency line, or a process sampled for at least
`--long-running-minutes` grew faster than `LeakGrowthMbPerDay` or `LeakGrowthHandlesPerDay` (a short soak uses the
minimum-span overload of `LeakTrend.SlopePerDay`, since the daily one needs a full day of samples); 1 for a missing CSV.

## Reading `health --week`

`orchestrator health --week` (M.ORCH-T3189) prints, for the Daemon, Dashboard, Gateway and CliHost groups, the largest
process's private MB/day and handles/day over the week's samples. A figure at or past `LeakGrowthMbPerDay` /
`LeakGrowthHandlesPerDay` is marked **LEAK**. Under a day of samples shows "-" with no flag; no samples with the growth
properties shows "no source". Read it after a multi-day soak: a group that the soak's verdict passed but `health --week`
flags grew outside the soak's processes.

## The two-node placement tests

`TwoNodePlacementTests` (M.ORCH-T3160) checks admission across two fake nodes sharing one lease table: 40 tickets are all
placed with none placed twice and neither node past its lines, and a node held after claiming releases its unstarted
claims after the 300-second grace so the other node takes them. These run in the suite; they don't replace a real soak.

## Results

| Date | Node | Run | Result |
|---|---|---|---|
| 2026-12-06 | SnowCrash | 15-minute smoke soak: `--agents 4 --hours 0.25 --mb-per-agent 200 --sample-seconds 30 --long-running-minutes 10` (M.ORCH-T3448) | **Mechanics pass, verdict exit 2.** 21 stub starts, none held by admission, none failed; the node stayed at level Ok (4.6-4.9 GB free at the end) and no sample reached the emergency line. The two leak flags are slope noise from judging over 10 minutes: the Daemon's private MB wandered 366-443 with no trend (read as +2,012 MB/day), and the soak process itself went 30 to 36 MB while warming up (+676 MB/day). Leak verdicts need the default `--long-running-minutes 60` and a run of hours. |

The multi-day runs on SnowCrash and Omni are the owner's: start them with the command above on each node, then record
the verdict line and the `health --week` table here.
