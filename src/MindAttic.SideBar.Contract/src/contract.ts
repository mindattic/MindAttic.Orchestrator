import { defineContract, t, type ObjectSchema, type Schema, type Shape } from '@mindattic/electron-bridge/contract';

// The Orchestrator UI contract (M.ORCH-T3644, docs/electron/protocol.md). Naming: dashboard actions are `cmd.<area>.<verb>`
// (declared in Core's DashboardCommands), chat methods `chat.*` (ChatHost, M.ORCH-T3654), state paths are the dashboard's
// slices (`host.info`, `tabs`, then `logins`, `sidebar`, ... each added by the task that publishes it; a Core model publishes
// its slice through IUiSliceSource, M.ORCH-T3646) and
// events go without the `event.` prefix. Framing, hello, tokens, snapshot/patch and resume are the kit's, not declared here.

/** No params: each command gets its own empty record. */
const none = () => t.object({});

const hostInstruction = t
  .object({
    kind: t.enum(['openFile', 'revealFile', 'openTicket', 'openTicketsApp', 'openRoadmap', 'showCommitProjects', 'showCommitAll']).named('HostInstructionKind'),
    target: t.string().describe('A path, a ticket id, a login or empty, by kind.'),
    launch: t.optional(
      t
        .object({ program: t.string(), arguments: t.array(t.string()) })
        .describe('Tickets Desktop and what it is started with, for the ticket kinds (Core knows where it is installed).')
        .named('HostLaunch'),
    ),
  })
  .describe('Something only the window process can do (open or reveal a file, open Tickets Desktop), carried out by Electron main.')
  .named('HostInstruction');

const done = t.boolean();

const cliKeysSent = t
  .object({
    outcome: t.enum(['sent', 'notSent', 'unknown']).named('CliKeysOutcome'),
    why: t.nullable(t.string().describe('Why it was not sent, or why that is not known; plain text.')),
  })
  .named('CliKeysSent');

const queueActed = t
  .object({ ok: t.boolean(), message: t.string() })
  .describe("What a queue row's Start or Release did: whether it did, and the queue line saying so.")
  .named('QueueActResult');

const meshJoinAnswer = t
  .object({ ok: t.boolean(), message: t.string().describe('The line saying how it went, as orchestrator mesh approve prints it.') })
  .describe("What a waiting join's Approve or Refuse did.")
  .named('MeshJoinAnswer');

function command<P extends ObjectSchema<Shape>, R extends Schema>(params: P, result: R, description: string) {
  return { params, result, description };
}

const chartTone = t.enum(['accent', 'good', 'warn', 'bad']).named('ChartTone');
// Declared once so every use is the one MemoryLevel enum, not a generated MemoryLevel2 (M.ORCH-T3986).
const memoryLevel = t.enum(['ok', 'tight', 'critical', 'emergency']).named('MemoryLevel');
// Declared once, as memoryLevel is, so the generator emits one UsageWindow and one UsageBand (M.ORCH-T5626).
const usageWindow = t.object({
  used: t.nullable(t.number().describe('Percent; null before any reading.')),
  resetAt: t.nullable(t.string().describe('ISO 8601 UTC time.')),
  bar: t.number().describe("The bar's fill: the used percent, never below 0."),
  band: t.enum(['low', 'mid', 'high']).named('UsageBand'),
}).named('UsageWindow');
// Declared once, as memoryLevel is, so the generator emits one PaceLimit and one WeeklyPaceLine (M.ORCH-T4796).
const paceLimit = t.enum(['fiveHour', 'weekly', 'both', 'none']).named('PaceLimit');
const weeklyPaceLine = t.object({
  linePercent: t.nullable(t.number().describe("Where the week's pace line is now; null with no week running.")),
  cutoffPercent: t.nullable(t.number().describe('The weekly cutoff the line ends at, at the reset; null with no week running.')),
  limit: paceLimit.describe('The window that governs the pace: none when nothing is paced.'),
  hold: t.nullable(t.string().describe("What the week's pace holds back now; null when it holds nothing.")),
  noFiveHourWindow: t.boolean().describe('The login has no 5-hour window (Ultra): only its week paces it.'),
  noFiveHourReading: t.boolean().describe('The login has a 5-hour window but no current reading of it (M.ORCH-T4803).'),
}).describe("The week's pace as the pacer worked it out, shown only (M.ORCH-T4796).").named('WeeklyPaceLine');

const chartPoint = t.object({
  atUtc: t.string().describe('ISO 8601 UTC time.'),
  percent: t.number(),
  tone: t.nullable(chartTone),
}).named('ChartPoint');

/** One Flow node's, edge's or login's grade and why (Core's FlowHealth). */
const flowHealthEntry = t
  .object({
    grade: t.string().describe('healthy, degraded or unhealthy (FlowHealth.ToWire).'),
    reason: t.string().describe('Why, the worst first; empty while healthy.'),
  })
  .named('FlowHealthEntry');

const chartSeries = t.object({
  startUtc: t.string().describe('ISO 8601 UTC time.'),
  endUtc: t.string().describe('ISO 8601 UTC time.'),
  points: t.array(chartPoint),
  endLabel: t.nullable(t.string()),
  projection: t.nullable(
    t.object({
      atUtc: t.string().describe('ISO 8601 UTC time.'),
      percent: t.number(),
      tone: t.nullable(chartTone),
      label: t.nullable(t.string()),
    }).named('ChartProjection'),
  ),
  referenceLines: t.nullable(
    t.array(
      t.object({
        path: t.array(chartPoint),
        tone: t.nullable(chartTone),
        dash: t.enum(['solid', 'dashed', 'dotted']).named('ChartDash'),
        thickness: t.number(),
        label: t.nullable(t.string()),
      }).named('ChartReferenceLine'),
    ),
  ),
}).named('ChartSeries');

const workTicket = t.object({
  id: t.string(),
  repo: t.string(),
  type: t.string(),
  summary: t.string(),
  priority: t.string().describe('Signed ("+2", "-1"), empty at 0.'),
  name: t.nullable(t.string()),
  sessionId: t.nullable(t.string()),
  assignee: t.nullable(t.string()),
  waiting: t.nullable(t.string()),
  status: t.string(),
}).named('WorkTicket');

export default defineContract({
  name: 'Orchestrator',
  namespace: 'MindAttic.SideBar.Ui.Contract',
  methods: {
    'cmd.tickets.open': command(t.object({ id: t.string() }), hostInstruction, 'Any ticket link: openTicket.'),
    'cmd.tickets.app': command(none(), hostInstruction, 'The Tickets button: openTicketsApp.'),
    'cmd.roadmap.show': command(
      t.object({ repo: t.optional(t.string().describe('The repo to open it at; none: where it was left.')) }),
      hostInstruction,
      "Dashboard menu > Roadmap, and the sidebar's Stories strip: openRoadmap.",
    ),
    'cmd.tickets.expand': command(
      t.object({ id: t.string().describe('A repo name or a ticket id.'), login: t.optional(t.string().describe('None: the global login.')) }),
      done,
      "The ticket tree's chevron; true when it wasn't expanded.",
    ),
    'cmd.tickets.collapse': command(
      t.object({ id: t.string().describe('A repo name or a ticket id.'), login: t.optional(t.string().describe('None: the global login.')) }),
      done,
      "The ticket tree's chevron; true when it was expanded.",
    ),
    'cmd.tickets.reveal': command(
      t.object({ id: t.string().describe('A ticket id.'), login: t.optional(t.string().describe('None: the global login.')) }),
      t.nullable(
        t
          .object({ repo: t.string(), ancestors: t.array(t.string()).describe('Its parent chain, the root first.') })
          .named('TicketReveal'),
      ),
      "tickets/{id} and find by ID: expands the ticket's repo and ancestors so the tree loads it; null when no such ticket.",
    ),
    'cmd.plans.toggle': command(none(), done, 'The menu bar Plans button; true when the list is now open.'),
    'cmd.plans.close': command(none(), done, 'The Plans list close button or Esc.'),
    'cmd.plans.open': command(t.object({ path: t.string() }), hostInstruction, 'A plan row title: openFile.'),
    'cmd.plans.reveal': command(t.object({ path: t.string() }), hostInstruction, 'A plan row folder button: revealFile.'),
    'cmd.sidebar.setExpanded': command(
      t.object({ machine: t.string(), login: t.optional(t.string()), expanded: t.boolean() }),
      done,
      'A sidebar node chevron.',
    ),
    'cmd.prompts.reorder': command(
      t.object({ sessionId: t.string(), itemId: t.string(), index: t.integer().describe('0 or more.') }),
      done,
      'Dragging a queued prompt; true when it moved.',
    ),
    'cmd.prompts.remove': command(t.object({ sessionId: t.string(), itemId: t.string() }), done, 'A queued prompt remove button.'),
    'cmd.prompts.edit': command(
      t.object({ sessionId: t.string(), itemId: t.string(), text: t.string().describe("The prompt's new text; not blank.") }),
      done,
      "A queued prompt's Edit, F2 or a double-click: its text replaced before it is sent; true when it changed, false when it is sending or gone or the text is the same.",
    ),
    'cmd.prompts.deliverNow': command(t.object({ sessionId: t.string(), itemId: t.string() }), done, 'A queued prompt send-next button.'),
    'cmd.prompts.image': command(
      t.object({ sessionId: t.string(), sha256: t.string(), ext: t.optional(t.string()) }),
      t.nullable(t.string()),
      "A queued image's thumbnail: a data URL of its bytes, or null when the queue doesn't hold it or it's over PromptImageMaxKB.",
    ),
    'cmd.prompts.queue': command(
      t.object({
        sessionIds: t.array(t.string()),
        text: t.string(),
        images: t.array(
          t.object({ name: t.string(), mime: t.string(), dataBase64: t.string() }).named('ComposedImage').describe('The k-th is named in the text by [Image #k].'),
        ),
      }),
      t
        .object({ queued: t.array(t.string()), problems: t.array(t.string()) })
        .describe('The terminal CLIs it was queued on, or why it was queued on none.')
        .named('PromptQueueResult'),
      "The compose box's Send: queues the prompt with its pasted images at the end of each terminal CLI's queue.",
    ),
    'cmd.notices.dismiss': command(t.object({ id: t.string(), text: t.string() }), done, 'The notices window Dismiss.'),
    'cmd.notifications.markRead': command(
      t.object({ ids: t.array(t.string()).describe('At least one.') }),
      done,
      'A toast dismiss or open; true when any was deleted.',
    ),
    'cmd.inbox.act': command(
      t.object({
        id: t.string(),
        action: t.enum(['approve', 'clear', 'release', 'delegate', 'workNow', 'approveAddition', 'declineAddition']).named('InboxAction'),
        assignee: t.optional(t.string()),
        by: t.optional(t.string()),
      }),
      t.object({ message: t.string(), changed: t.boolean(), release: t.optional(t.string()), start: t.optional(t.string()) }).named('InboxActResult'),
      'An inbox row button, as the row allows; release and start are left to the host.',
    ),
    'cmd.queue.start': command(
      t.object({ id: t.string(), login: t.optional(t.string().describe("The login it opens on; none: the ticket's assignee, else the one a new tab gets.")) }),
      queueActed,
      "A queue row's Start: opens a CLI on the ticket in its repo's own checkout on main; message says what happened.",
    ),
    'cmd.queue.release': command(
      t.object({ id: t.string() }),
      queueActed,
      "A queue row's Release: hands a claimed ticket back to the queue.",
    ),
    'cmd.sessions.quicksaveShown': command(t.object({ sessionId: t.optional(t.string()) }), done, 'Dashboard menu > Quicksave this CLI.'),
    'cmd.sessions.quickSaveAll': command(none(), done, 'Quick Save All.'),
    'cmd.sessions.quickLoadAll': command(none(), done, 'Quick Load All.'),
    'cmd.sessions.quicksaves': command(
      t.object({ limit: t.optional(t.integer().describe('At most this many, newest first; none: 10.')) }),
      t.array(
        t
          .object({
            code: t.string().describe('The handoff code /quickload takes.'),
            alias: t.optional(t.string().describe('Its /alias nickname, when it has one.')),
            repo: t.string().describe("The repo's name."),
            repoPath: t.string().describe("The repo's main checkout, where a CLI resuming it opens."),
            description: t.string().describe('What it is about: its own description, else its task, 255 characters or fewer.'),
            file: t.string().describe("The handoff file's absolute path, which a CLI with no /quickload reads instead."),
            updatedAt: t.string().describe('ISO 8601: when it was saved.'),
          })
          .named('QuicksaveHandoff'),
      ),
      "The sidebar's Quicksaves (M.ORCH-T5385): the newest pending /quicksave handoffs in this machine's registry, as /quicksaves lists them.",
    ),
    'cmd.sessions.deleteQuicksave': command(
      t.object({ code: t.string().describe('The pending handoff code to retire.') }),
      done,
      "A Quicksave's Delete (M.ORCH-T5394): files the pending handoff under the registry's consumed folder, as the shared runner does a loaded one; false when it isn't pending.",
    ),
    'cmd.sessions.page': command(
      t.object({
        path: t.string().describe('The route on screen, e.g. "/flow" or "/code/cli/abc".'),
        login: t.optional(t.string().describe("The login of the CLI on screen, so a CLI gone since lands on its login's page.")),
      }),
      done,
      "The main window's page, sent when it changes once the window has taken its start page: kept as this machine's page so every frontend opens on it.",
    ),
    'cmd.report.usage': command(none(), hostInstruction, 'Dashboard menu > Usage report: openFile.'),
    'cmd.users.addLogin': command(
      t.object({
        email: t.string(),
        displayName: t.optional(t.string()),
        machine: t.optional(t.string().describe("Another mesh machine's gateway name: the login's sign-in opens there.")),
      }),
      done,
      "Users > Add login. With another mesh machine, its browser sign-in opens on that machine through its gateway and its credentials never leave it.",
    ),
    'cmd.users.signIn': command(
      t.object({
        email: t.optional(t.string()),
        machine: t.optional(t.string().describe("Another mesh machine's gateway name: the login's sign-in opens there.")),
      }),
      done,
      "A login card Sign in; no email signs in all. With another mesh machine, the login's browser sign-in opens on that machine through its gateway (as cmd.mesh.startOnPeer reaches it) and its credentials never leave it.",
    ),
    'cmd.users.signOut': command(t.object({ email: t.string() }), done, 'A login card Log out.'),
    'cmd.users.rename': command(t.object({ email: t.string(), newName: t.string() }), done, 'User settings name.'),
    'cmd.users.lock': command(
      t.object({ email: t.string(), locked: t.boolean() }),
      done,
      'Users > Lock or Unlock: a locked login opens no CLI and takes no work. Never the API key.',
    ),
    'cmd.users.delete': command(
      t.object({ email: t.string() }),
      done,
      "Users > Delete: a per-CLI login's folder moves to a dated backup and it leaves the roster; refused while it runs CLIs.",
    ),
    'cmd.users.saveCredential': command(
      t.object({ email: t.string(), password: t.string() }),
      done,
      "User Management > a member's credential Save: kept in MindAttic Vault, never logged or handed back.",
    ),
    'cmd.users.deleteCredential': command(t.object({ email: t.string() }), done, "User Management > a member's credential Delete."),
    'cmd.orgs.limit': command(
      t.object({
        email: t.string(),
        weeklyPercent: t.optional(t.number().describe('0 to 100.')),
        fiveHourPercent: t.optional(t.number().describe('0 to 100.')),
        reset: t.optional(t.boolean()),
      }),
      done,
      'User settings limits, or Reset.',
    ),
    'cmd.orgs.allow': command(
      t.object({
        email: t.string(),
        until: t.optional(t.string().describe("ISO 8601 UTC time; none is the login's weekly reset.")),
      }),
      done,
      'Lets a login past its weekly target until its weekly reset (/org allow), only ever by this explicit call; never the API key; false when its reset is unknown or the time is past.',
    ),
    'cmd.orgs.disallow': command(t.object({ email: t.string() }), done, 'Takes the allowance back (/org disallow); false when it had none.'),
    'cmd.orgs.usageCredits': command(
      t.object({
        email: t.string(),
        on: t.boolean(),
        stopUsd: t.optional(t.number().describe('The most the login may spend of the usage credits, in dollars; 0 lifts the stop, none keeps the one it has.')),
      }),
      done,
      "Lets a login run into the Team's claude.ai usage credits past its cutoffs and plan limit, up to its dollar stop, or takes that back (/org limit <who> --usage-credits on|off, M.ORCH-T5368); only ever by the owner's explicit call; never the API key.",
    ),
    'cmd.orgs.switch': command(t.object({ orgId: t.string() }), done, 'The org switcher.'),
    'cmd.billing.set': command(t.object({ mode: t.enum(['team', 'api']).named('BillingMode') }), done, 'The billing switch; billing is only ever set by this explicit call.'),
    'cmd.mesh.startOnPeer': command(
      t.object({
        machine: t.string().describe("The mesh machine's name, as its gateway is paired here."),
        login: t.string(),
        repo: t.string(),
        prompt: t.optional(t.string().describe('The opening prompt.')),
      }),
      done,
      "Another mesh machine's + Add: starts a CLI there through its gateway; its answer stays under the login in the sidebar. True when started.",
    ),
    'cmd.mesh.stopOnPeer': command(
      t.object({ gateway: t.string().describe("The machine's gateway name."), sessionId: t.string() }),
      done,
      "Another mesh machine's CLI Stop: ends it there through its gateway; its answer stays under the login in the sidebar. True when stopped.",
    ),
    'cmd.mesh.openPeerTab': command(
      t.object({ gateway: t.string().describe("The machine's gateway name."), sessionId: t.string() }),
      done,
      "Another mesh machine's CLI row: opens that CLI as a tab here, under the login it runs on there. True when opened; false when the last mesh read doesn't list it or no gateway to its machine is paired here.",
    ),
    'cmd.mesh.invite': command(
      t.object({ found: t.optional(t.boolean().describe('Found a new mesh here when this machine holds no issuer or root yet (mesh invite --found).')) }),
      t
        .object({
          ok: t.boolean(),
          message: t.string().describe("How it went, or why this machine can't issue."),
          code: t.string().describe('The one-time join code (8 words), shown once; empty when not ok.'),
          expires: t.nullable(t.string().describe('ISO 8601 UTC time the code lapses.')),
          via: t.string().describe('This machine, which the new PC joins through.'),
          join: t.string().describe('What the new PC runs once set up: orchestrator mesh join <code> --via <machine>.'),
          setup: t.string().describe("The one line to paste into PowerShell on the new PC: its setup, then the join."),
        })
        .describe('A join code minted on this node (orchestrator mesh invite) with the lines the new PC runs.')
        .named('MeshInviteResult'),
      "Add machine: mints a one-time join code through the existing mesh invite (live MeshJoinCodeMinutes, burned after MeshJoinCodeAttempts wrong tries) and returns it with the new PC's setup line. Nothing joins until it is approved here.",
    ),
    'cmd.mesh.approve': command(
      t.object({ key: t.string().describe("The waiting join's key, as meshJoins lists it.") }),
      meshJoinAnswer,
      "A waiting join's Approve (orchestrator mesh approve <key>): signs its node certificate, which the new PC then collects. Not ok when this node can't issue or the join isn't waiting.",
    ),
    'cmd.mesh.refuse': command(
      t.object({ key: t.string().describe("The waiting join's key, as meshJoins lists it.") }),
      meshJoinAnswer,
      "A waiting join's Refuse (orchestrator mesh approve <key> --refuse). Not ok when the join isn't waiting.",
    ),
    'cmd.update.accept': command(
      t.object({ app: t.string(), version: t.string(), commit: t.string().describe('All 40 digits, as memberUpdates lists it.') }),
      t.nullable(t.string()),
      "An update prompt's Update now, on a member's own machine (M.ORCH-T5007): installs exactly this version and commit, checked against the owner's signed notice here and again right before it installs. null when it started, else why not; a newer version out since is a reason, and is shown to answer afresh.",
    ),
    'cmd.update.decline': command(
      t.object({ app: t.string(), version: t.string(), commit: t.string().describe('All 40 digits, as memberUpdates lists it.') }),
      t.nullable(t.string()),
      "An update prompt's Not now (M.ORCH-T5007): this version isn't offered again, a later one is; nothing else changes. null when kept, else why not.",
    ),
    'cmd.cli.new': command(
      t.object({
        login: t.string(),
        repo: t.string().describe("A roster repo's name, or a folder's full path."),
        machine: t.optional(t.string()),
        prompt: t.optional(t.string()),
        provider: t.optional(t.string().describe('A cmd.cli.providers key; none is Claude.')),
        model: t.optional(t.string()),
        kind: t.optional(t.enum(['terminal', 'chat']).named('CliPageKind').describe('chat only for Claude; none is chat for a local Claude CLI (no commandLine, not elevated), else terminal (M.ORCH-T4853).')),
        elevated: t.optional(t.boolean()),
        openWindow: t.optional(t.boolean().describe("Open the new CLI's own window and bring it forward once it starts; none starts it headless.")),
        commandLine: t.optional(
          t.string().describe('A raw Windows command line run in repo in place of a provider CLI, on no login: login is not read.'),
        ),
        title: t.optional(t.string().describe("A commandLine's tab title; none is the folder's name.")),
      }),
      done,
      'Dashboard menu > New CLI: started headless; its tab docks once its host registers.',
    ),
    'cmd.cli.providers': command(
      none(),
      t.array(
        t.object({ key: t.string(), name: t.string(), models: t.array(t.string()).describe('Its current model first, then the known ones.') }).named('CliProvider'),
      ),
      "The New CLI dialog's providers and models (the Launcher's).",
    ),
    'cmd.tab.close': command(t.object({ tabId: t.string() }), done, 'A CLI tab close button; true when closed.'),
    'cmd.tab.rename': command(t.object({ tabId: t.string(), title: t.string() }), done, 'A CLI tab Rename.'),
    'cmd.tab.restart': command(
      t.object({ tabId: t.string() }),
      done,
      'A terminal page Restart session: its CLI restarts on the same login and resumes the same session; true when asked.',
    ),
    'cmd.cli.allToChat': command(
      none(),
      t.string(),
      "Dashboard > Open every CLI as a chat: every idle local Claude terminal CLI turns into a chat on its session; says how many did and why the rest didn't.",
    ),
    'cmd.cli.toChat': command(
      t.object({ tabId: t.string() }),
      t.nullable(t.string()),
      "A terminal page's Open as chat: an idle Claude CLI's terminal closes and its session reopens as a chat; the chat's id, else null.",
    ),
    'cmd.term.pasteImage': command(
      t.object({ sessionId: t.string(), mediaType: t.string(), dataBase64: t.string() }),
      t.nullable(t.string()),
      "An image pasted or dropped on a CLI's bridge page (M.ORCH-T4900): saved for the CLI to read, its full path answered for the page to type; null when it isn't a png, jpeg, gif or webp image or couldn't be saved.",
    ),
    'cmd.cli.visible': command(
      t.object({ tabId: t.string(), visible: t.optional(t.boolean()) }),
      t.boolean(),
      "A CLI page's Show CLI toggle (M.ORCH-T4895): visible true opens the headless CLI in its own window, false closes it, none only asks; whether it is shown now.",
    ),
    'cmd.cli.focus': command(
      t.object({
        tabId: t.string(),
        pinned: t.optional(
          t
            .array(t.string())
            .describe(
              "The sidebar's pinned CLIs (M.ORCH-T5143): a window not on screen takes the place of an unpinned one in the last arrangement, never a pinned one's.",
            ),
        ),
      }),
      t.boolean(),
      "A sidebar CLI's click (M.ORCH-T4983): its own window comes forward, opened first when none is shown; whether it is shown now.",
    ),
    'cmd.cli.peek': command(
      t.object({ tabId: t.string() }),
      t.array(t.string()),
      "A sidebar CLI's hover preview (M.ORCH-T5127): its last non-blank screen lines, read once from its CliHost; none when it has no host here.",
    ),
    'cmd.cli.answer': command(
      t.object({
        tabId: t.string(),
        yes: t.boolean(),
        promptId: t.optional(t.nullable(t.string().describe("The askingId of the question the person saw; refused without it."))),
      }),
      cliKeysSent,
      "A sidebar CLI's Yes or No (M.ORCH-T5129): Enter takes its question's highlighted first choice, Escape declines; refused unless it still asks that question, which takes one answer (M.ORCH-T5571).",
    ),
    'cmd.cli.reply': command(
      t.object({
        tabId: t.string(),
        text: t.string().describe('One line; line breaks become spaces. At most 4000 characters.'),
        state: t.optional(t.nullable(t.string().describe('The status it was written for: idle or asking; refused without it.'))),
        promptId: t.optional(t.nullable(t.string().describe('The askingId it was written for, while asking.'))),
      }),
      cliKeysSent,
      "A sidebar CLI's quick reply (M.ORCH-T5129): the text typed then Enter, at once, into its input box; refused when its state is no longer the one it was written for (M.ORCH-T5571).",
    ),
    'cmd.cli.solo': command(
      t.object({ tabId: t.string(), others: t.array(t.string().describe("This machine's other CLI tabs, whose windows are minimised.")) }),
      t.boolean(),
      "Focus mode (M.ORCH-T5125): one CLI's window forward, the others minimised; whether it is shown now.",
    ),
    'cmd.cli.tile': command(
      t.object({
        tabIds: t.array(t.string()),
        cols: t.optional(t.number().describe('Columns of the grid (M.ORCH-T5118); none: picked from how many CLIs.')),
        rows: t.optional(t.number().describe('Rows of the grid (M.ORCH-T5118); none: picked from how many CLIs.')),
        pinned: t.optional(
          t
            .array(t.string())
            .describe(
              "The sidebar's pinned CLIs (M.ORCH-T5144): their windows stay where they are and the grid fills the largest part of the screen they leave free.",
            ),
        ),
      }),
      t.number(),
      "Tile CLIs (M.ORCH-T5115, M.ORCH-T5118): each CLI's own window, opened when none is, laid out in an even cols x rows grid computed from the screen's work area; how many were placed.",
    ),
    'cmd.cli.room': command(
      t.object({
        pinned: t.optional(t.array(t.string()).describe("The sidebar's pinned CLIs, whose windows the grid goes around.")),
      }),
      t.object({
        cols: t.integer().describe('The most columns.'),
        rows: t.integer().describe('The most rows.'),
      }).named('CliRoom'),
      'The largest grid Arrange may use now (M.ORCH-T5538): every window at least its smallest size (Vault), in the area a pinned sidebar and pinned CLIs leave.',
    ),
    'cmd.tab.undock': command(t.object({ tabId: t.string() }), done, "A CLI tab's Undock: its tab goes and its CLI runs on headless; true when marked."),
    'cmd.tab.dock': command(t.object({ tabId: t.string() }), done, "Dock sessions: an undocked CLI's tab comes back; true when marked."),
    'cmd.tab.undocked': command(
      none(),
      t.array(t.object({ tabId: t.string(), title: t.string() }).named('UndockedTab')),
      "This machine's undocked CLIs, oldest first, for the tab menu's Dock sessions.",
    ),
    'cmd.cli.pids': command(
      t.object({ tabId: t.string() }),
      t.object({
        pid: t.nullable(t.integer().describe("The CLI's Claude process id, the one other CLIs address it by; null when unknown.")),
        hostPid: t.nullable(t.integer().describe("Its CliHost's process id; null for a chat or another machine's tab.")),
      }).named('CliPidsResult'),
      "A CLI tab's Copy PID and Copy host PID: the tab's process ids, each null when it isn't known.",
    ),
    'cmd.tab.move': command(
      t.object({
        tabId: t.string(),
        toLogin: t.string(),
        toNode: t.optional(t.string().describe("The sidebar machine's nodeId when the login is another machine's; none: this one.")),
      }),
      done,
      'A CLI tab Move to, or a drop on a login; on another machine the CLI starts fresh there, then its tab here closes.',
    ),
    'cmd.tabs.reorder': command(
      t.object({
        tabId: t.string(),
        before: t.optional(t.string().describe('The tab of the same login it lands before.')),
        after: t.optional(t.string().describe('The tab of the same login it lands after; wins over before. Neither: last.')),
      }),
      done,
      "A CLI tab dragged along its login's strip: its new place among that login's tabs.",
    ),
    'cmd.logins.reorder': command(
      t.object({
        machine: t.optional(t.string().describe("The sidebar node id of the machine whose logins these are; none: this machine.")),
        login: t.string().describe("The login's email."),
        before: t.optional(t.string().describe('The login of the same machine it lands before.')),
        after: t.optional(t.string().describe('The login of the same machine it lands after; wins over before. Neither: last.')),
      }),
      done,
      "A sidebar login dragged among its machine's logins: its new place in the mesh's shared login order. False outside a mesh.",
    ),
    'cmd.daemon.restart': command(none(), done, 'Tray > Restart Daemon.'),
    'cmd.project.open': command(
      t.object({ login: t.string(), repo: t.optional(t.string()), kind: t.string() }),
      done,
      'Projects menu > Open Project; no repo opens the General Prompt.',
    ),
    'cmd.project.create': command(
      t.object({ login: t.string(), name: t.string(), kind: t.string() }),
      t.nullable(t.string()),
      "Open Project's New Repo (M.ORCH-T5239): makes the repo on GitHub (private, with a README), clones it into the workspace through clone-repo.ps1, adds it to the roster and opens a CLI in it; null when done, else what stopped it.",
    ),
    'cmd.sidebar.dock': command(
      t.object({ handle: t.string(), pinned: t.boolean(), width: t.number(), side: t.optional(t.string()) }),
      t.nullable(t.string()),
      "The sidebar's pin (M.ORCH-T5246): pinned, its window becomes an app bar `width` DIPs wide on the `side` edge (left, the default, or right, M.ORCH-T5301), which Windows takes out of the screen's work area; unpinned, the strip is given back. null when done, else why not.",
    ),
    'cmd.sidebar.redeploy': command(
      none(),
      t.nullable(t.string()),
      "The version label's Redeploy (M.ORCH-T5300): runs the repo's run.ps1 -Redeploy -RunRelease in its own window, outside UiHost's job, so the newest build replaces this one and starts. null when started, else why not.",
    ),
    'cmd.projects.refresh': command(t.object({ login: t.optional(t.string()) }), done, 'Refresh projects.'),
    'cmd.providers.list': command(
      none(),
      t
        .object({
          default: t.string().describe('The key of the provider General Prompt and projects open on.'),
          providers: t.array(
            t
              .object({
                key: t.string(),
                name: t.string(),
                model: t.optional(t.string().describe('None: the CLI’s default.')),
                models: t.array(t.string()).describe('The models to offer, its own first.'),
              })
              .named('ProviderChoice'),
          ),
        })
        .named('ProviderChoices'),
      'Settings > Provider and Model: the Launcher’s providers, each one’s model, and the default provider.',
    ),
    'cmd.providers.setModel': command(
      t.object({ provider: t.string(), model: t.optional(t.string().describe('None: the CLI’s default.')) }),
      done,
      'Settings > Model: writes the model into the provider’s Launcher run command; false when it couldn’t.',
    ),
    'cmd.providers.setDefault': command(
      t.object({ provider: t.string() }),
      done,
      'Settings > Provider: the provider General Prompt and projects open on; true when it changed.',
    ),
    'cmd.project.settings': command(
      t.object({ tabId: t.string() }),
      t
        .object({ opened: t.boolean(), reason: t.optional(t.string().describe('Why it didn’t open.')) })
        .named('ProjectSettingsAnswer'),
      'Settings > Project settings: opens the Launcher’s settings file for a CLI tab’s project on its roster.',
    ),
    'cmd.projects.discover': command(
      none(),
      t.array(t.object({ name: t.string(), path: t.string() }).named('DiscoveredRepo')),
      "A login's Discover projects…: the git repos under the workspace root not on the roster yet.",
    ),
    'cmd.projects.add': command(
      t.object({ paths: t.array(t.string()).describe("The picked repos' folders, as cmd.projects.discover listed them.") }),
      t.integer().describe('How many were added.'),
      "Discover Projects' Add: appends the picked repos to the roster, then reads the project list again; a folder discover doesn't list is skipped.",
    ),
    'cmd.commit.start': command(
      t.object({ all: t.optional(t.boolean()), login: t.optional(t.string()) }),
      hostInstruction,
      'Commit and push projects: showCommitProjects, or showCommitAll with all.',
    ),
    'cmd.commit.changes': command(
      none(),
      t.array(
        t
          .object({ name: t.string(), path: t.string(), changed: t.optional(t.integer().describe('Changed files; none: not a git checkout.')) })
          .named('ProjectChanges'),
      ),
      "Commit and push projects' list: each roster project on this machine with its changed-file count.",
    ),
    'cmd.commit.run': command(
      t.object({ projects: t.array(t.string()).describe("The picked projects' roster names."), message: t.string() }),
      t
        .object({
          pushed: t.integer(),
          nothingToDo: t.integer(),
          failed: t.integer(),
          error: t.optional(t.string().describe('A failure of the run itself, contained and counted in failed.')),
        })
        .named('CommitRunResult'),
      'Commits and pushes the picked projects under one message, each result a commitResult event as it lands; the totals.',
    ),
    'cmd.commit.all': command(
      t.object({ message: t.optional(t.string().describe('None: the default message.')) }),
      t.integer().describe('The exit code: 0 when none failed, 1 when one did, -1 when the run could not start.'),
      'Commit + push all dirty projects: each printed line a commitLine event.',
    ),
    'cmd.login.setColour': command(
      t.object({ login: t.string(), colour: t.optional(t.string().describe('#RRGGBB; none gives the email its own again.')) }),
      done,
      'A login Change Color.',
    ),
    'cmd.unattended.pauseAll': command(
      t.object({ lockLogins: t.optional(t.boolean().describe('Also lock every login by hand.')) }),
      done,
      'The Unattended page Pause all: the master /allocate switch off; true when anything changed.',
    ),
    'cmd.unattended.resumeAll': command(none(), done, 'The Unattended page Resume all: /allocate on and the pause-all locks lifted.'),
    'cmd.allocate.set': command(
      t.object({
        sessionIds: t.optional(t.array(t.string()).describe('The CLIs to change; with target others, the ones to leave.')),
        target: t.optional(t.enum(['others', 'all']).describe('Every CLI but sessionIds, or every one.')),
        on: t.boolean(),
      }),
      t.integer().describe('How many CLIs changed.'),
      'A CLI’s /allocate switch, as /allocate -target does: on works its own repo, off winds it down. Sent only by a person’s click.',
    ),
    'cmd.pacing.set': command(
      t.object({
        sessionIds: t.array(t.string()).describe("The CLIs to change, by tab or session id; a CLI opened by hand by its adopt-<pid> tab id."),
        on: t.boolean().describe('true paces them again; false is /pacing off in each.'),
      }),
      t.integer().describe('How many CLIs changed.'),
      "A CLI's own /pacing switch (M.ORCH-T5466): the sidebar's pace mark on its row. Sent only by a person's click.",
    ),
    'cmd.presence.report': command(
      t.object({
        shown: t.optional(t.string().describe("The CLI tab or chat on screen (a chat by its chatId); none when neither is shown.")),
        open: t.array(t.string()).describe('Every CLI tab and chat this window has open, a chat by its chatId.'),
        lastInputAt: t.string().describe("When the person last typed or clicked in the window (ISO 8601 UTC)."),
        window: t.optional(t.string().describe("This window's own id for its life, so each of a machine's windows (Electron, Tauri, MAUI, the WPF shell) counts on its own (M.ORCH-T4851).")),
      }),
      done,
      "What this window shows, for the other nodes' presence marks: published, or cleared once it's idle past PresenceIdleMinutes.",
    ),
    'cmd.desktop.pin': command(
      t.object({
        hwnd: t.string().describe("The window's native handle in decimal (Electron's getNativeWindowHandle())."),
        mode: t
          .enum(['setting', 'desktop1'])
          .named('DesktopPinMode')
          .describe('setting: to Desktop 1 only while Default to Desktop 1 is on; desktop1: to Desktop 1 regardless.'),
      }),
      done,
      "Keeps this window on Desktop 1 as WPF's DesktopPinWatcher does; true when it was moved.",
    ),
    'cmd.timelapse.due': command(
      none(),
      done,
      "The dashboard timelapse's check: stitches each finished 5-hour window into its GIF, then true when this window should capture a frame now.",
    ),
    'cmd.timelapse.frame': command(
      t.object({ png: t.string().describe("The window's capture as a PNG in base64.") }),
      done,
      "The dashboard timelapse's frame: saved in the frames folder under now's UTC time; true when saved.",
    ),
    'cmd.broadcast.pause': command(
      t.object({
        sessionId: t.optional(t.string().describe("The CLI's session id; omit with all.")),
        all: t.optional(t.boolean().describe('Every CLI on this machine.')),
        paused: t.boolean(),
      }),
      done,
      "The CLI banner's Pause broadcast (Ctrl+Shift+B) and Pause all: what remote viewers see paused or resumed; resuming one while all are paused resumes all.",
    ),
    'cmd.guard.reclaim': command(none(), done, "The memory guard panel's Reclaim now: the guard's reclaim pass at once."),
    'cmd.guard.setThresholds': command(
      t.object({
        startPercent: t.optional(t.number()),
        tightGb: t.optional(t.number()),
        criticalGb: t.optional(t.number()),
        emergencyGb: t.optional(t.number()),
        perSubagentGb: t.optional(t.number()),
        tightCommitPercent: t.optional(t.number()),
        criticalCommitPercent: t.optional(t.number()),
        emergencyCommitPercent: t.optional(t.number()),
        resumeMarginGb: t.optional(t.number()),
        resumeMarginCommit: t.optional(t.number()),
      }),
      done,
      "The memory guard panel's lines: each given one written to its MemoryGuard* setting inside its range; refused when none is given or one is out of range.",
    ),
    'cmd.guard.hold': command(
      t.object({ hold: t.boolean().describe('True holds new work, false releases it.') }),
      done,
      "The memory guard panel's Hold / Release new work: the master /allocate switch off or on; true when it changed.",
    ),
    'cmd.audit.run': command(
      none(),
      done,
      "The Dashboard window's Run audit: scans the workspace off the caller and publishes the audit slice; false while a run is going.",
    ),
    'cmd.layout.sidebarWidth': command(
      t.object({ width: t.integer().describe('Pixels, 120 to 1600.') }),
      done,
      "The sidebar's splitter: every mesh node's sidebar takes this width; true when it changed.",
    ),
    'cmd.layout.compact': command(
      t.object({ on: t.boolean() }),
      done,
      "Dashboard > Compact layout: every mesh node's window takes the phone layout at any width, or leaves it; true when it changed.",
    ),
    'cmd.wall.watch': command(
      t.object({ tabIds: t.array(t.string()).describe('The terminal tabs the wall shows now; none stops the feed.') }),
      done,
      'The team wall: only these tabs are read for the wall slice from now on; true when the set changed.',
    ),
    'cmd.login.setCliWindows': command(
      t.object({ login: t.string(), show: t.nullable(t.boolean()).describe('true shown, false headless, null follows the global setting.') }),
      done,
      "A login's own Show CLI windows choice (User Settings), which wins over the global one.",
    ),
    'cmd.settings.set': command(
      t.object({ setting: t.string(), value: t.optional(t.string()) }),
      done,
      'A scalar Vault setting by name, value as text, inside its own range and choices.',
    ),
    'cmd.settings.list': command(
      none(),
      t.array(
        t
          .object({
            name: t.string().describe('The Vault property name cmd.settings.set takes.'),
            label: t.string(),
            section: t.string().describe('The Vault group the row sits under; General when it names none.'),
            kind: t.string().describe('bool, int, number or text: the editor the value takes.'),
            value: t.nullable(t.string().describe('The value as text as the settings hold it now; null when empty.')),
            defaultValue: t.nullable(t.string().describe("A fresh install's value as text; null when empty.")),
            nullable: t.boolean().describe('Whether an empty value is allowed.'),
            min: t.nullable(t.number()),
            max: t.nullable(t.number()),
            choices: t.nullable(t.array(t.string()).describe('The only values a text setting takes.')),
            description: t.nullable(t.string().describe("The Vault row's help text.")),
            readOnly: t.boolean(),
          })
          .named('SettingInfo'),
      ),
      "The settings cog (M.ORCH-T5131): every Vault setting cmd.settings.set can set, in the Vault's group and order, with its value, default, range, choices and help.",
    ),
    'cmd.welcome.recheck': command(t.object({}), done, 'The Welcome reads every step again; false when a step is already running.'),
    'cmd.welcome.tools.install': command(t.object({}), done, 'Installs the missing tools in a window the person watches; false when a step is already running.'),
    'cmd.welcome.github.connect': command(t.object({}), done, 'Signs GitHub in through gh; false when a step is already running.'),
    'cmd.welcome.claude.signIn': command(t.object({ email: t.string() }), done, 'Signs a Claude account in; false when a step is already running.'),
    'cmd.welcome.workspace.startEmpty': command(t.object({ folder: t.string() }), done, 'Makes an empty folder the workspace; false when a step is already running.'),
    'cmd.welcome.workspace.use': command(t.object({ folder: t.string() }), done, 'Makes a folder that already holds repos the workspace; false when a step is already running.'),
    'cmd.welcome.repo.create': command(
      t.object({ name: t.string(), isPrivate: t.boolean(), description: t.nullable(t.string()) }),
      done,
      'Creates the first repo on GitHub and clones it into the workspace; false when a step is already running.',
    ),
    'cmd.welcome.build': command(
      t.object({ folder: t.string() }),
      done,
      "Starts building MindAttic's workspace in a folder, said as welcome.build events; false when a step is already running.",
    ),
    'cmd.welcome.build.answer': command(t.object({ yes: t.boolean() }), done, "Answers the build's apps question; false when it isn't asking."),
    'cmd.settings.openVault': command(
      t.object({ setting: t.optional(t.string().describe('A setting’s full name to scroll to.')) }),
      done,
      'The cog: MindAttic.Vault.Desktop at the Orchestrator tab; false when it isn’t installed and isn’t running.',
    ),
    'cmd.tab.setColour': command(
      t.object({ tabId: t.string(), colour: t.optional(t.string().describe('#RRGGBB; none follows its login again.')) }),
      done,
      'A CLI tab Change Color; true when it changed.',
    ),
    'cmd.term.key': command(
      t.object({
        sessionId: t.string().describe('A CLI tab this machine hosts.'),
        key: t.string().describe('Enter, Escape, ArrowUp, ArrowDown, ArrowLeft, ArrowRight, Tab or c, as KeyboardEvent.key names it.'),
        shift: t.optional(t.boolean().describe('With Tab only.')),
        ctrl: t.optional(t.boolean().describe('With c only: Ctrl+C.')),
      }),
      done,
      'The compose box with an empty draft: writes the key into that CLI’s terminal as a win32-input-mode keystroke; true when it was written.',
    ),
    'chat.launchEnv': command(
      t.object({
        login: t.optional(t.string().describe('The login email; none is the global login.')),
        cwd: t.string(),
        billing: t.optional(t.string().describe('api only when the person chose the API key for this chat; anything else bills the login.')),
        provider: t.optional(t.string().describe("The chat's provider (Codex, ...), whose Vault API key is added to env; none is Claude.")),
      }),
      t
        .object({
          claudeExe: t.string(),
          cwd: t.string(),
          env: t.record(t.nullable(t.string())).describe('Variables to set on top of the starting process environment; null removes one. Holds a credential: never log it.'),
          billing: t.string().describe('token, login or api: what the claude.exe bills.'),
          settingSources: t.array(t.string()),
        })
        .named('ChatLaunch'),
      'ChatHost only (any other role: 1006): claude.exe and its environment for a login, as a dashboard Claude pane gets them, with the API key of the chat’s provider.',
    ),
    'flow.report': command(
      t.object({
        chatsOpen: t.integer().describe('Chats open in ChatHost now.'),
        turnsRunning: t.integer().describe('Chats with a turn running now.'),
        heldMessages: t.integer().describe('Messages waiting for a turn to end before they go to Claude.'),
        waitingAsks: t.integer().describe('Permission requests and questions waiting for an answer.'),
        eventsTotal: t.integer().describe('Chat events ChatHost took from Claude since it started.'),
        messagesTotal: t.integer().describe('Messages ChatHost sent to Claude since it started.'),
        atUtc: t.string().describe('ISO 8601 UTC time of the counts.'),
      }),
      t
        .object({
          intervalMs: t.integer().describe('Milliseconds until ChatHost should report again (the ChatHostFlowReportMs setting).'),
          parkIdleMinutes: t.integer().describe("ParkIdleCliMinutes: a chat idle this long has its claude.exe ended, its next message resuming it; zero or less: never."),
          archiveIdleChatHours: t.integer().describe("ArchiveIdleChatHours: a chat idle this long since its transcript's last event is archived (closed, transcript kept, reopenable); zero or less: never."),
        })
        .named('FlowReported'),
      "ChatHost only (any other role: 1006): ChatHost's gauges and totals, so its flow shows in flow.metrics.",
    ),
  },
  state: {
    'host.info': t.object({
      machine: t.string(),
      nodeId: t.string(),
      appVersion: t.string().describe('vN, the whole-number Orchestrator version.'),
      build: t.enum(['Debug', 'Release']).named('BuildKind'),
      uptimeSeconds: t.integer(),
      capabilities: t.array(t.string()).describe('The Windows-only features this OS has (Platform.Capabilities): registry, virtualDesktops, desktopPin, timelapse, pagefile, windowHygiene.'),
      shells: t
        .array(
          t
            .object({
              name: t.string(),
              command: t.string().describe('What starts it: a bare program name on Windows, a whole path elsewhere.'),
            })
            .named('HostShell'),
        )
        .describe("The shells this machine's CliHost offers (Term's TermShells), its default first."),
    }).named('HostInfo'),
    'flow.topology': t
      .object({
        nodes: t.array(
          t.object({
            id: t.string().describe('m:<nodeId> a machine, p:<nodeId>:<process>[:<sub>] a process on one, x:<name> a service outside the mesh.'),
            kind: t.string().describe('machine, renderer, uihost, chathost, gateway, daemon, termhost, cli, viewers, claude, rendezvous, sql.'),
            machine: t.nullable(t.string()).describe("The id of the machine node it runs on; null for a machine and for a service outside the mesh."),
            label: t.string(),
          }).named('FlowNode'),
        ),
        edges: t.array(
          t.object({
            id: t.string().describe('<kind>:<from>><to>[:<sub>], the key of its row in flow.metrics.'),
            kind: t.string().describe('ui, term, term-pipe, viewer, cli, bus, mesh, mesh-channel, sql, rendezvous, chat, log.'),
            from: t.string().describe('A node id.'),
            to: t.string().describe('A node id.'),
            sub: t.nullable(t.string()).describe('What tells apart several edges of one pair: a session, a mesh channel, a path.'),
            path: t.nullable(t.string()).describe("A mesh link's path (lan, direct, punched, overlay, relay, relay-ws, tailscale); null for any other edge and while unknown."),
          }).named('FlowEdge'),
        ),
      })
      .describe("The Flow graph: machines, processes and the edges between them. Changes only when a node or an edge comes or goes (Core's FlowTopologyModel).")
      .named('FlowTopologySlice'),
    'flow.metrics': t
      .object({
        at: t.nullable(t.string()).describe('ISO 8601 UTC time of the sample; null before the first one.'),
        edges: t
          .record(
            t.object({
              bytesSentPerSecond: t.number(),
              bytesReceivedPerSecond: t.number(),
              messagesSentPerSecond: t.number(),
              messagesReceivedPerSecond: t.number(),
              queue: t.nullable(t.integer()).describe("What waits to be sent; null when the edge's owner reports none."),
              lastActivity: t.nullable(t.string()).describe('ISO 8601 UTC time of the last send or receive; null when there was none.'),
              errors: t.integer().describe('Since the edge was first counted.'),
              roundTripMs: t.nullable(t.number()).describe('The last round trip measured; null when none was.'),
            }).named('FlowEdgeMetrics'),
          )
          .describe('By edge id.'),
      })
      .describe("Each Flow edge's rates, queue, last activity, errors and round trip, sampled once per FlowSampleMs and only while a client is subscribed (Core's FlowMetricsModel).")
      .named('FlowMetricsSlice'),
    'flow.health': t
      .object({
        status: t.string().describe('The worst grade anywhere: healthy, degraded or unhealthy.'),
        nodes: t.record(flowHealthEntry).describe('By node id.'),
        edges: t.record(flowHealthEntry).describe('By edge id.'),
        logins: t.record(flowHealthEntry).describe('By login email.'),
      })
      .describe("Each Flow node's, edge's and login's health grade and why. Changes only when a grade or a reason changes (Core's FlowHealthModel).")
      .named('FlowHealthSlice'),
    dashboard: t
      .object({
        meshUiOffline: t.boolean().describe("True while the shared UI state's store can't be reached."),
      })
      .describe("The dashboard model's own state (Core's DashboardModel).")
      .named('DashboardSlice'),
    tabs: t
      .object({
        logins: t.array(
          t.object({
            login: t.string(),
            tabs: t.array(
              t.object({
                id: t.string(),
                kind: t.enum(['terminal', 'chat']).named('TabKind'),
                title: t.string(),
                status: t.enum(['idle', 'busy', 'asking', 'goal', 'locked', 'disabled']).named('TabState'),
                color: t.nullable(t.string().describe("#RRGGBB; null for its login's colour.")),
                order: t.string().describe('Its fractional order key; ties sort by id.'),
                node: t.nullable(t.string()),
                provider: t.nullable(t.string()),
                repo: t.nullable(t.string()),
                windowShown: t.optional(t.boolean().describe("Whether this machine's terminal CLI has its own window shown (M.ORCH-T4983).")),
                windowPid: t.optional(t.nullable(t.integer().describe("That window's process id; null when it wasn't opened here or isn't shown."))),
                askingText: t.optional(t.nullable(t.string().describe('What the CLI asks while its status is asking: one line, untrusted, plain text only (M.ORCH-T5008).'))),
                heldText: t.optional(t.nullable(t.string().describe('While its CLI is held by the pace gate: "Held by pace until 3:40 PM" (Core WallSession.PacedWord, M.ORCH-T5009); its status stays busy.'))),
                goal: t.optional(t.nullable(t.string().describe('The /goal its CLI works toward (M.ORCH-T5309); untrusted plain text, null when none.'))),
                askingId: t.optional(t.nullable(t.string().describe('Which question askingText is, sent back with an answer to it (M.ORCH-T5571).'))),
              }).named('TabEntry'),
            ),
          }).named('LoginTabs'),
        ),
        pendingMoves: t.array(
          t.object({
            sessionId: t.string(),
            fromLogin: t.nullable(t.string()),
            toLogin: t.nullable(t.string()),
            toName: t.string(),
            repo: t.string(),
            startedUtc: t.string().describe('ISO 8601 UTC time.'),
            tickets: t.array(t.string()),
          }).named('PendingTabMove'),
        ),
      })
      .describe("Every login's tabs in order and the moves between logins in flight (Core's TabsModel).")
      .named('TabsSlice'),
    hostStats: t
      .object({
        drives: t.array(
          t.object({
            root: t.string(),
            freeGb: t.number(),
            usedPercent: t.nullable(t.number().describe("Null when it can't be read.")),
          }).named('DriveStat'),
        ),
        ramUsedPercent: t.nullable(t.number()),
        ramFreeGb: t.nullable(t.number()),
        memory: t.nullable(
          t.object({
            level: memoryLevel,
            reading: t.object({
              freeGb: t.number(),
              commitPercent: t.number(),
              commitCounted: t.boolean(),
              simulated: t.boolean(),
              usedPercent: t.number(),
              commitGb: t.number(),
              commitLimitGb: t.number(),
              handles: t.integer(),
            }).named('MemoryReading'),
            why: t.string(),
            key: t.string().describe('The level in lower case.'),
            lines: t.object({
              tightGb: t.number(),
              criticalGb: t.number(),
              emergencyGb: t.number(),
              perSubagentGb: t.number(),
              tightCommitPercent: t.number(),
              criticalCommitPercent: t.number(),
              emergencyCommitPercent: t.number(),
              resumeMarginGb: t.number(),
              resumeMarginCommit: t.number(),
              startPercent: t.number(),
            }).named('MemoryLines'),
          }).describe("The memory guard's level, the reading it judged and its free-RAM lines.").named('MemoryState'),
        ),
        allocatePaused: t.boolean(),
        diskHold: t.nullable(
          t.object({
            drive: t.object({ root: t.string(), freeGb: t.number() }).named('DriveFree'),
            floorGb: t.number(),
            resumeGb: t.number(),
          }).describe("The disk floor's hold on new work.").named('DiskHold'),
        ),
        connectedMembers: t.array(t.string()),
        nodes: t.array(
          t.object({
            machine: t.string(),
            measuredUtc: t.string().describe('ISO 8601 UTC time.'),
            ageSeconds: t.integer(),
            ramTotal: t.integer().describe('Bytes.'),
            ramFree: t.integer().describe('Bytes.'),
            cpuPercent: t.nullable(t.number()),
            admissionLevel: t.nullable(memoryLevel),
            admissionFits: t.nullable(t.integer()),
            ramUsedPercent: t.nullable(t.number()),
            ramFreeGb: t.number(),
            ramTotalGb: t.number(),
          }).named('NodeHostStats'),
        ),
        daemonRunning: t.nullable(t.boolean().describe("Whether this machine's daemon is running (its mutex is held), read with each pass; null until a host reads it.")),
      })
      .describe("This machine's drives and RAM, the memory guard, the disk hold, the /allocate switch, connected members, every mesh node's RAM and CPU and whether the daemon is running (Core's HostStatsModel).")
      .named('HostStatsSlice'),
    sessions: t
      .object({
        saving: t.boolean(),
        loading: t.boolean(),
        shown: t.nullable(t.string()).describe('The CLI tab a window last had on screen, kept over a restart; null when none.'),
        chosen: t.record(t.string()).describe('By login email ("" the global login): the tab it last had on screen, when still open.'),
        page: t.optional(
          t
            .object({
              path: t.string(),
              login: t.optional(t.string()),
            })
            .named('SessionPage'),
        ).describe("The page this machine's main window last showed (cmd.sessions.page), kept over a restart; none until one reports it."),
      })
      .describe("Whether a Quick Save All or a Quick Load All is running, and the tabs kept from the last look: the one on screen and each login's chosen one (Core's SessionsModel).")
      .named('SessionsSlice'),
    plans: t
      .object({
        rows: t.array(
          t.object({
            key: t.string(),
            title: t.string(),
            repo: t.string(),
            status: t.string(),
            summary: t.string(),
            path: t.string(),
            where: t.string(),
            accessibleName: t.string(),
          }).named('PlanRow'),
        ),
        isOpen: t.boolean(),
        toolTip: t.string(),
        title: t.string(),
        emptyText: t.string(),
        roadmapFraction: t.nullable(t.number().describe('0 to 1; null until the Roadmap is read.')),
        roadmapLabel: t.string(),
      })
      .describe("Every saved plan newest first, whether the list is open and the Roadmap's done share (Core's PlansModel).")
      .named('PlansSlice'),
    meshJoins: t
      .object({
        joins: t.array(
          t.object({
            id: t.string().describe("The join's key: the first 8 characters of its NodeId, what approve and refuse take."),
            nodeId: t.string(),
            machine: t.string(),
            user: t.string().describe('The Windows user it joins as.'),
            os: t.string(),
            source: t.string().describe('The address it asked from.'),
            expires: t.string().describe('ISO 8601 UTC time it is refused unless answered.'),
            text: t.string().describe('The one line the approval prompt shows.'),
          }).named('PendingJoinRow'),
        ),
      })
      .describe("The machines waiting to join the mesh on this node's codes, soonest to lapse first (Core's MeshJoinsModel).")
      .named('MeshJoinsSlice'),
    memberUpdates: t
      .object({
        updates: t.array(
          t.object({
            app: t.string().describe('The repo, as accept and decline take it.'),
            name: t.string().describe('What people call it.'),
            version: t.string(),
            commit: t.string().describe('The full commit that gets installed.'),
            from: t.string().describe('The machine that signed the notice.'),
            installed: t.nullable(t.string().describe('The version here now.')),
            installing: t.boolean(),
            problem: t.nullable(t.string().describe('Why the last try at this version stopped.')),
          }).named('MemberUpdateRow'),
        ),
      })
      .describe("The updates waiting for this machine's keeper (Core's MemberUpdatesModel); always empty on the owner's own machines.")
      .named('MemberUpdatesSlice'),
    providerUsage: t
      .object({
        capPercent: t.nullable(t.number().describe("The ProviderCapPercent setting: the used percent these providers' CLIs hold at; null when nothing holds them.")),
        providers: t.array(
          t.object({
            provider: t.string().describe('As Core names it: Codex.'),
            fiveHour: usageWindow,
            weekly: usageWindow,
          }).named('ProviderUsageEntry'),
        ),
      })
      .describe("Each provider's own limits but Claude's, as its CLI on this machine last reported them (Core's ProviderUsageFeed, M.ORCH-T5626).")
      .named('ProviderUsageSlice'),
    foreman: t
      .object({
        mode: t.string().describe('off, watch or on: the ForemanMode setting as this machine holds it, which every mesh machine shares.'),
        daemonRunning: t.nullable(t.boolean().describe("Whether this machine's daemon, which the Foreman runs in, is running; null until a host reads it.")),
        looked: t.boolean().describe('Whether the Foreman has lately looked at the CLIs; false lists none.'),
        working: t.integer(),
        idle: t.integer(),
        leftAlone: t.integer().describe('Idle, and not to be handed work: reason says why.'),
        overLimit: t.integer().describe('Idle or left alone for longer than ForemanIdleLimitSeconds.'),
        clis: t.array(
          t.object({
            session: t.string().describe("Its CliHost session's id, which is its tab's."),
            state: t.string().describe('working, idle or left alone.'),
            idleSince: t.nullable(t.string().describe('ISO 8601 UTC time since when nothing of its has run; null while it works.')),
            overLimit: t.boolean(),
            reason: t.nullable(t.string().describe("Why it is left alone or gets nothing now, by the engine's name for it (NoApprovedWork, Asking...); null when neither.")),
            why: t.nullable(t.string().describe('The same in words; plain text.')),
            nextTicket: t.nullable(t.string().describe('The ticket it would be handed.')),
          }).named('ForemanCliRow'),
        ),
      })
      .describe("What the Foreman of this machine last decided about each CLI it hosts, the longest idle first (Core's ForemanFeed, M.ORCH-T5555).")
      .named('ForemanSlice'),
    stories: t
      .object({
        read: t.boolean().describe('Whether the tickets have been read; false holds no counts.'),
        done: t.integer().describe('Stories closed, over every repo.'),
        total: t.integer().describe("Every story that isn't wont-do."),
        openTickets: t.integer().describe('Open tickets of every level.'),
        repos: t.array(
          t.object({
            repo: t.string(),
            done: t.integer(),
            total: t.integer(),
            openTickets: t.integer(),
            milestone: t.nullable(t.string().describe('Its active milestone, else the one in acceptance, the next planned or the last reached; null without one.')),
            milestoneState: t.nullable(t.string().describe('planned, active, accepting or reached.')),
            milestoneDone: t.integer().describe("The milestone's tickets closed."),
            milestoneTotal: t.integer(),
            milestonesReached: t.integer(),
            milestones: t.integer().describe('Every milestone of the repo that was not dropped.'),
          }).named('StoriesRepo'),
        ),
      })
      .describe("How much of every repo's stories is done and where each unfinished repo stands on its milestone, by name (Core's StoriesFeed).")
      .named('StoriesSlice'),
    notices: t
      .object({
        notices: t.array(
          t.object({
            isError: t.boolean(),
            text: t.string(),
            detail: t.string(),
            id: t.string().describe("What its dismissal is kept under; empty when it can't be dismissed."),
          }).named('StatusNotice'),
        ),
        countText: t.string(),
        level: t.string().describe('error, warning or none.'),
        toolTip: t.string(),
      })
      .describe("Every red and orange status-bar message not dismissed, red first and capped (Core's NoticesModel).")
      .named('NoticesSlice'),
    notifications: t
      .object({
        toasts: t.array(
          t.object({
            id: t.string(),
            row: t.object({
              title: t.string(),
              text: t.string(),
              kind: t.string().describe('working, waiting, tickets, quiet, over or other.'),
              at: t.string().describe('ISO 8601 UTC time.'),
              lifetime: t.nullable(t.number().describe('Seconds; null is the default.')),
              repo: t.nullable(t.string()),
              ticket: t.nullable(t.string()),
              tab: t.nullable(t.string()),
              peer: t.nullable(t.string()),
            }).named('ToastRow'),
          }).named('ToastItem'),
        ),
        badge: t.string(),
        title: t.string(),
      })
      .describe("The shared toasts alive, newest first, with the menu bar's badge (Core's NoticesModel).")
      .named('NotificationsSlice'),
    inbox: t
      .object({
        rows: t.array(
          t.object({
            key: t.string(),
            rawKind: t.string(),
            kind: t.string(),
            id: t.string(),
            title: t.string(),
            ticketId: t.nullable(t.string()),
            where: t.string(),
            action: t.string(),
            milestoneId: t.nullable(t.string()),
            milestoneItem: t.nullable(t.string()),
            assignee: t.nullable(t.string()),
            isTicket: t.boolean(),
            accessibleName: t.string(),
            canApprove: t.boolean(),
            canClearWaiting: t.boolean(),
            canRelease: t.boolean(),
            canWorkNow: t.boolean(),
            canDelegate: t.boolean(),
            canAnswerAddition: t.boolean(),
          }).named('InboxRow'),
        ),
        badge: t.string(),
        toolTip: t.string(),
        title: t.string(),
      })
      .describe("Everything waiting on the owner, most pressing kind first (Core's NoticesModel).")
      .named('InboxSlice'),
    waiting: t
      .object({
        keys: t.array(t.string()),
        text: t.string(),
        toolTip: t.string(),
      })
      .describe("The CLIs waiting on the person, oldest wait first (Core's NoticesModel).")
      .named('WaitingSlice'),
    prompts: t
      .object({
        queues: t.array(
          t.object({
            sessionId: t.string(),
            items: t.array(
              t.object({
                id: t.string(),
                text: t.string(),
                order: t.string(),
                by: t.string(),
                at: t.string().describe('ISO 8601 UTC time.'),
                state: t.string().describe('queued or sending.'),
                isSending: t.boolean(),
                node: t.nullable(t.string()),
                images: t.array(
                  t.object({ sha256: t.string(), ext: t.string(), bytes: t.integer() }).named('QueuedImage'),
                ),
              }).named('QueuedPrompt'),
            ),
            countText: t.string(),
          }).named('PromptQueueState'),
        ),
      })
      .describe("Every CLI's queued prompts in delivery order, CLIs with none left out (Core's PromptsModel).")
      .named('PromptsSlice'),
    phases: t
      .object({
        phases: t.array(
          t.object({
            repo: t.string(),
            milestoneId: t.nullable(t.string()),
            milestone: t.nullable(t.string()),
            checksPassed: t.integer(),
            checksTotal: t.integer(),
            fraction: t.number().describe('0 to 1.'),
            openTasks: t.integer(),
            epics: t.array(
              t.object({
                id: t.string(),
                name: t.string(),
                level: t.string(),
                status: t.string(),
                who: t.nullable(t.string()),
                fraction: t.number().describe('0 to 1.'),
              }).named('PhaseEpic'),
            ),
          }).named('PhaseRow'),
        ),
        fraction: t.number().describe("The Roadmap's done share, 0 to 1."),
      })
      .describe("Every repo's phase on the Roadmap with its epics; empty until the Roadmap is read (Core's PlansModel).")
      .named('PhasesSlice'),
    activity: t
      .object({
        rows: t.array(
          t.object({
            sessionId: t.string(),
            repo: t.string(),
            summary: t.string(),
            startedUtc: t.string().describe('ISO 8601 UTC time.'),
          }).named('LiveActivityRow'),
        ),
      })
      .describe("Every running session with no ticket attributed (Core's LiveActivityModel).")
      .named('LiveActivitySlice'),
    billing: t
      .object({
        mode: t.nullable(t.string().describe('team or api; null before the daemon publishes.')),
        isOnApiKey: t.boolean(),
        headline: t.string(),
        detail: t.string(),
        clis: t.array(t.string()),
      })
      .describe("Who every CLI bills and what the last switch said (Core's BillingModel).")
      .named('BillingSlice'),
    logins: t
      .object({
        logins: t.array(
          t.object({
            email: t.string(),
            displayName: t.string(),
            color: t.nullable(t.string().describe('#RRGGBB.')),
            signedIn: t.boolean(),
            locked: t.boolean(),
            off: t.boolean(),
            fiveHour: usageWindow,
            weekly: usageWindow,
            billing: t.nullable(t.string()),
            org: t.nullable(t.string()),
            weeklyPace: weeklyPaceLine,
            apiSpend: t.nullable(
              t.string().describe("The API key's today's spend, \"$1.20 (2%)\" with a starting credit set; null on every other login."),
            ),
            teamCredit: t.nullable(
              t.string().describe("The Team plan's monthly API credit on the API key's card (M.ORCH-T5356): \"$260 credit · $12 spent · $248 left · next Jan 1\", or \"not linked / no Admin key\"; null on every other login."),
            ),
            usageCredits: t.optional(t.nullable(
              t.object({
                stopUsd: t.nullable(t.number().describe('Its dollar stop; null: up to the balance.')),
                spentUsd: t.number().describe('The estimate of usage credits it spent since it was turned on.'),
                running: t.boolean().describe('It is past its plan cutoff and running into the credits now (under its stop), so its card is not off.'),
              }).named('LoginUsageCredits').describe("The owner let this login run into the Team's usage credits (M.ORCH-T5368); null: it stays within its plan."),
            )),
          }).named('LoginCard'),
        ),
      })
      .describe("Every login's card: its 5-hour and weekly bars, lock and off state, billing and org (Core's LoginCardsModel).")
      .named('LoginsSlice'),
    charts: t
      .object({
        charts: t.array(
          t.object({
            email: t.string(),
            fiveHour: t.nullable(chartSeries),
            weekly: t.nullable(chartSeries),
            fiveHourCutoffPercent: t.integer(),
            weeklyCutoffPercent: t.integer(),
          }).named('LoginChart'),
        ),
      })
      .describe("Every login's usage charts with its own cutoffs (Core's LoginCardsModel).")
      .named('ChartsSlice'),
    presence: t
      .object({
        viewers: t.record(
          t.array(
            t.object({
              machine: t.string(),
              name: t.string(),
              colour: t.nullable(t.string().describe('#RRGGBB.')),
            }).named('PresenceMarkInfo'),
          ),
        ).describe('By CLI session id or chatId: every other node showing it.'),
      })
      .describe("Which other nodes have each CLI or chat on screen, by tab id or chatId; empty outside a mesh (Core's PresenceModel).")
      .named('PresenceSlice'),
    sidebar: t
      .object({
        machines: t.array(
          t.object({
            name: t.string(),
            nodeId: t.string(),
            isThis: t.boolean(),
            online: t.boolean(),
            logins: t.array(
              t.object({
                email: t.string(),
                name: t.string(),
                signedInThere: t.boolean(),
                showBars: t.boolean(),
                canAdd: t.boolean(),
                addDimmed: t.boolean(),
                locked: t.boolean(),
                off: t.boolean(),
                expanded: t.boolean(),
                clis: t.array(
                  t.object({
                    tabId: t.string(),
                    title: t.string(),
                    status: t.nullable(t.enum(['idle', 'busy', 'asking', 'goal', 'locked', 'disabled']).named('TabState')),
                    kind: t.enum(['terminal', 'chat']).named('TabKind'),
                    askingText: t.optional(t.nullable(t.string().describe('What the CLI asks while its status is asking: one line, untrusted, plain text only (M.ORCH-T5008).'))),
                    heldText: t.optional(t.nullable(t.string().describe('While its CLI is held by the pace gate: "Held by pace until 3:40 PM" (Core WallSession.PacedWord, M.ORCH-T5009); its status stays busy.'))),
                    askingId: t.optional(t.nullable(t.string().describe('Which question askingText is, sent back with an answer to it (M.ORCH-T5571).'))),
                    provider: t.optional(t.nullable(t.string().describe('The engine it runs (Codex, Gemini or Kimi, or Shell for a raw command line); null or absent for Claude (M.ORCH-T5620).'))),
                  }).named('SidebarCli'),
                ),
                statusWord: t.string(),
                said: t.nullable(t.string()),
                plan: t.optional(t.nullable(t.string().describe('The plan its sign-in names ("Team · Max", "Max 20x"): this node\'s card billing, another node\'s published mesh_logins plan (M.ORCH-T5329).'))),
              }).named('SidebarLogin'),
            ),
            problem: t.nullable(t.string()),
            note: t.nullable(t.string()),
            colour: t.nullable(t.string()),
            expanded: t.boolean(),
            mirror: t.nullable(t.string()),
            link: t.optional(t.nullable(t.string().describe('"Slow link to Omni: 412 ms (over 300 ms)", or on this machine that the VPN lowered the packet size (M.ORCH-T5206).'))),
            linkFix: t.optional(t.nullable(t.string().describe('The admin command that fixes link, offered with a copy button.'))),
            linked: t.optional(t.boolean().describe('Another machine only: its mesh link has come up since UiHost started, so its section shows, greyed while online is false (M.ORCH-T5478).')),
            keeper: t.optional(t.nullable(t.string().describe("A member's own machine: the email of the member who keeps it; null or absent for the owner's (M.ORCH-T5006)."))),
            lending: t.optional(t.nullable(t.boolean().describe('With keeper: whether they lend the org a login on it.'))),
          }).named('SidebarMachine'),
        ),
      })
      .describe("The machines > logins > CLIs tree, this node first, with each node's expansion and each login's lock (Core's SidebarModel).")
      .named('SidebarSlice'),
    assigned: t
      .object({
        people: t.array(
          t.object({
            email: t.nullable(t.string().describe('Null for Unassigned.')),
            name: t.string(),
            trailing: t.string(),
            outOfRoom: t.nullable(t.string()),
            room: t.enum(['notSignedIn', 'outOfRoom', 'hasRoom']).named('PersonRoom'),
            roomLabel: t.string(),
          }).named('PersonEntry'),
        ),
        logins: t.array(
          t.object({
            login: t.string(),
            assigned: t.array(workTicket),
            unassigned: t.array(workTicket),
            active: t.array(workTicket),
            pending: t.array(workTicket),
            closed: t.array(workTicket),
            wontDo: t.array(workTicket),
          }).named('LoginAssigned'),
        ),
      })
      .describe("The Assigned to picker's people and each login's assigned work and Queue tabs (Core's WorkModel).")
      .named('AssignedSlice'),
    agents: t
      .object({
        logins: t.array(
          t.object({
            login: t.string(),
            agents: t.array(
              t.object({
                id: t.string(),
                role: t.string(),
                state: t.string(),
                unit: t.string(),
                heartbeat: t.string(),
                isRunning: t.boolean(),
                line: t.string(),
                tip: t.string(),
                key: t.string(),
              }).named('AgentEntry'),
            ),
          }).named('LoginAgents'),
        ),
      })
      .describe("Each login's agents not retired, running first, each group newest first (Core's WorkModel).")
      .named('AgentsSlice'),
    repos: t
      .object({
        repos: t.array(
          t.object({
            name: t.string(),
            path: t.string(),
            state: t.enum(['dormant', 'waiting', 'working']).named('RepoState'),
            openTickets: t.integer(),
            tokensToday: t.integer(),
            tokensText: t.string(),
            stateLabel: t.string(),
            subtitle: t.string(),
            headline: t.string(),
            uncommitted: t.optional(t.nullable(t.integer().describe('Its changed files not committed yet (git status, M.ORCH-T5309); null before the first read.'))),
          }).named('RepoTileEntry'),
        ),
        queue: t.array(
          t.object({
            id: t.string(),
            repo: t.string(),
            rank: t.integer(),
            isAssigned: t.boolean(),
            isNext: t.boolean(),
            reason: t.string(),
            status: t.string(),
          }).named('QueueRowEntry'),
        ),
      })
      .describe("Every repo's card and the cross-repo queue in rank order (Core's WorkModel).")
      .named('ReposSlice'),
    users: t
      .object({
        users: t.array(
          t.object({
            email: t.string(),
            title: t.string(),
            signedIn: t.boolean(),
            locked: t.boolean(),
            runningClis: t.array(t.string()),
            plan: t.optional(t.nullable(t.string().describe('The plan as its sign-in names it ("Ultra", "Team · Max"); null when signed out or not known yet.'))),
          }).named('UserRow'),
        ),
        credentials: t.array(
          t.object({
            email: t.string(),
            name: t.string(),
            hasCredential: t.boolean(),
            message: t.string(),
          }).describe('Never the password.').named('UserCredentialRow'),
        ),
        signIn: t.optional(t.nullable(
          t.object({
            email: t.string(),
            text: t.string().describe('What the person does next, or why it ended without signing in. Never a token or a code.'),
            waiting: t.boolean().describe('It is open: the person has still to finish it.'),
            cliId: t.nullable(t.string().describe("Its CLI's tab, for cmd.cli.focus; null once it ended.")),
          }).named('UserSignIn').describe('The sign-in open on this machine, or the last one that failed (M.ORCH-T5057); null once one worked.'),
        )),
      })
      .describe("Every login's Users row and each roster member's credential state, read when User Management opens (Core's UsersModel).")
      .named('UsersSlice'),
    orgs: t
      .object({
        orgs: t.array(
          t.object({
            id: t.string(),
            name: t.string(),
            summary: t.string(),
            waiting: t.integer(),
            badge: t.string().describe('The waiting count, empty at none.'),
            tip: t.string(),
          }).named('OrgRow'),
        ),
        selectedId: t.string(),
        hasOrgs: t.boolean(),
        usageCredits: t.nullable(
          t.string().describe("The Team's claude.ai usage credits on the Organizations header (M.ORCH-T5367): \"Usage credits $49.66 · expires Oct 23, 2027\", from Settings; null until the first publish."),
        ),
      })
      .describe("Every org's pill, the default first, and the org shown (Core's OrgsModel).")
      .named('OrgsSlice'),
    ticketTree: t
      .object({
        repos: t.array(
          t.object({
            repo: t.string(),
            open: t.integer(),
            leaves: t.integer(),
            leavesDone: t.integer(),
            progress: t.number().describe('0 to 1.'),
            roots: t.integer(),
          }).named('TicketTreeRepo'),
        ),
        nodes: t.array(
          t.object({
            id: t.string(),
            repo: t.string(),
            parentId: t.nullable(t.string().describe("Null for a repo's root.")),
            title: t.string(),
            level: t.nullable(t.string().describe('epic, feature, story or task.')),
            status: t.string(),
            approval: t.string(),
            priority: t.integer(),
            estimate: t.nullable(t.integer().describe('Tokens.')),
            blocked: t.boolean().describe('A ticket it requires is still open.'),
            blockedBy: t.array(t.string()),
            leaves: t.integer(),
            leavesDone: t.integer(),
            progress: t.number().describe('0 to 1, rolled up from the leaves.'),
            childCount: t.integer(),
            expandable: t.boolean(),
            working: t.nullable(
              t.object({ login: t.nullable(t.string()), session: t.nullable(t.string()), node: t.nullable(t.string()) }).named('TicketWorker'),
            ),
          }).named('TicketTreeNode'),
        ),
        expanded: t.record(t.array(t.string())).describe('By login email ("" the global login): its expanded repos and tickets.'),
      })
      .describe("Every repo and, in tree order, the children of whatever a login expanded, each naming its parent (Core's TicketTreeModel).")
      .named('TicketTreeSlice'),
    unattended: t
      .object({
        allocateOn: t.boolean().describe('The master /allocate switch.'),
        pacing: t.boolean().describe('Whether pacing is on (the Pacing setting).'),
        memory: t.nullable(memoryLevel),
        logins: t.array(
          t.object({
            email: t.string(),
            name: t.string(),
            state: t.enum(['locked', 'off', 'weeklyCutoff', 'waitingReset', 'memoryHold', 'working', 'idle']).named('UnattendedState'),
            line: t.string(),
            until: t.nullable(t.string().describe('ISO 8601 UTC time the state lifts; null when nothing times it.')),
            fiveHourUsed: t.nullable(t.number()),
            fiveHourCutoffPercent: t.integer(),
            weeklyUsed: t.nullable(t.number()),
            weeklyCutoffPercent: t.integer(),
            allowedPastWeek: t.boolean(),
            working: t.array(t.string()),
            queued: t.array(t.string()),
            clis: t.array(
              t.object({
              sessionId: t.string(),
              pid: t.integer(),
              repo: t.string(),
              login: t.nullable(t.string()),
              allocate: t.boolean(),
              allocateRepos: t.array(t.string()),
              idle: t.boolean(),
              node: t.nullable(t.string().describe('The mesh machine it runs on; null on this one.')),
              unthrottled: t.boolean().describe("Its own /pacing is off (the unthrottled mark)."),
            }).named('UnattendedCli'),
            ),
            weeklyPace: weeklyPaceLine,
          }).named('UnattendedLogin'),
        ),
        unplaced: t.array(
          t.object({
            sessionId: t.string(),
            pid: t.integer(),
            repo: t.string(),
            login: t.nullable(t.string()),
            allocate: t.boolean(),
            allocateRepos: t.array(t.string()),
            idle: t.boolean(),
            node: t.nullable(t.string().describe('The mesh machine it runs on; null on this one.')),
            unthrottled: t.boolean().describe("Its own /pacing is off (the unthrottled mark)."),
          }).named('UnattendedCli'),
        ),
      })
      .describe("Each login's unattended state with its cutoffs, work, queue and CLIs, the other mesh machines' among them; the API key is never listed (Core's UnattendedModel).")
      .named('UnattendedSlice'),
    guard: t
      .object({
        enabled: t.boolean(),
        level: t.nullable(memoryLevel),
        reading: t.nullable(
          t.object({
            freeGb: t.number(),
            commitPercent: t.number(),
            commitCounted: t.boolean(),
            simulated: t.boolean(),
            usedPercent: t.number(),
            commitGb: t.number(),
            commitLimitGb: t.number(),
            handles: t.integer(),
          }).named('MemoryReading'),
        ),
        why: t.string(),
        dormant: t.boolean().describe('RAM in use is under the start line: no level, no cap.'),
        lines: t.object({
          tightGb: t.number(),
          criticalGb: t.number(),
          emergencyGb: t.number(),
          perSubagentGb: t.number(),
          tightCommitPercent: t.number(),
          criticalCommitPercent: t.number(),
          emergencyCommitPercent: t.number(),
          resumeMarginGb: t.number(),
          resumeMarginCommit: t.number(),
          startPercent: t.number(),
        }).named('MemoryLines'),
        fits: t.nullable(t.integer().describe('How many more subagents fit; null with no reading.')),
        held: t.array(t.string()),
        heldByHand: t.boolean().describe('The master /allocate switch is off.'),
        actions: t.array(
          t.object({
            atUtc: t.string().describe('ISO 8601 UTC.'),
            kind: t.string().describe('reclaim, thresholds, hold, release or shed.'),
            text: t.string(),
            ticketId: t.nullable(t.string()),
          }).named('GuardAction'),
        ),
      })
      .describe("The memory guard: its level, reading, lines, what it holds back and its last actions in this process (Core's GuardModel).")
      .named('GuardSlice'),
    broadcast: t
      .object({
        pauseAll: t.boolean().describe("Every CLI's broadcast is paused."),
        paused: t.array(t.string()).describe('Session ids paused on their own, lower case.'),
      })
      .describe("What remote viewers see of this machine's CLIs, paused or not (Core's BroadcastPause).")
      .named('BroadcastSlice'),
    projects: t
      .object({
        projects: t.array(
          t.object({
            name: t.string(),
            path: t.string(),
            notCloned: t.boolean().describe('Tagged on GitHub with no folder here yet.'),
          }).named('ProjectEntry'),
        ),
        loaded: t.boolean().describe('False until the first roster read is done.'),
        emptyReason: t.nullable(t.string().describe('Why the roster is empty, in the picker’s words; null when it isn’t.')),
      })
      .describe("The project roster the Open Project picker lists, by name (Core's ProjectsModel, read again by cmd.projects.refresh).")
      .named('ProjectsSlice'),
    layout: t
      .object({
        sidebarWidth: t.nullable(t.integer().describe('Pixels; null until a node sets one.')),
        compact: t.boolean().describe('Compact layout, the phone layout at any width; false until a node turns it on.'),
      })
      .describe("The window layout every mesh node shares (Core's LayoutModel, the shared UI state's sidebar/width and sidebar/compact rows).")
      .named('LayoutSlice'),
    preferences: t
      .object({
        theme: t.string().describe('Light or Dark.'),
        font: t.string(),
        symbolTabLabels: t.boolean().describe("The login bars' labels: Σ and λ when true (the default), wk and 5h when false (SymbolTabLabels)."),
        showCliWindows: t.boolean().describe('Whether a CLI started on this machine also opens its own window (ShowCliWindows); off runs it headless.'),
        cliWindowsByLogin: t
          .array(t.object({ login: t.string(), show: t.boolean() }).named('LoginCliWindows'))
          .describe("Each login's own Show CLI windows choice, which wins over showCliWindows; a login not listed follows it."),
        tooltipDelayMs: t.number().describe('Milliseconds a hover waits before a tooltip opens; 0 (the default) opens it at once (CliTooltipDelayMs, M.ORCH-T5236).'),
        pollSeconds: t.number().describe('Seconds between two passes of anything the page polls (SideBarPollSeconds, M.ORCH-T5539).'),
      })
      .describe("The dashboard's theme, font, bar labels, Show CLI windows, tooltip delay and poll interval as the settings hold them on this machine (Core's PreferencesModel).")
      .named('PreferencesSlice'),
    welcome: t
      .object({
        status: t.object({
          missingTools: t.array(t.string()).describe("The missing tools' names."),
          claudeMissing: t.boolean(),
          gitHubSignedIn: t.boolean(),
          workspaceRoot: t.string(),
          workspaceEmpty: t.boolean(),
          claudeSignedIn: t.boolean(),
          firstRepo: t.nullable(t.string().describe("The first repo's folder.")),
          needed: t.boolean(),
        }).named('WelcomeStatus'),
        needed: t.boolean().describe('Whether a new user still has something to do: no workspace yet, or no Claude account signed in.'),
        note: t.string().describe('What the last step said.'),
        busy: t.boolean().describe('Whether a step or the build is running.'),
        createdRepo: t.nullable(t.string().describe('The repo the Welcome created, to open a CLI in.')),
      })
      .describe("The Welcome's status, note and running step (Core's WelcomeModel).")
      .named('WelcomeSlice'),
    wall: t
      .object({
        tiles: t.array(
          t.object({
            tabId: t.string(),
            lines: t.array(t.string()).describe('The visible screen rows top to bottom, trailing blanks trimmed.'),
            asking: t.boolean().describe('Its CLI is waiting on an answer.'),
            at: t.string().describe('ISO 8601 UTC time its text or asking last changed.'),
          }).named('WallTile'),
        ),
      })
      .describe("The screen text of the terminal tabs cmd.wall.watch named, one tile each once read (Core's WallModel); a tile changes only when its screen did.")
      .named('WallSlice'),
    audit: t
      .object({
        ranUtc: t.nullable(t.string().describe('ISO 8601 UTC time; null when no audit has run.')),
        tookMs: t.integer(),
        reposScanned: t.integer(),
        filesScanned: t.integer(),
        running: t.boolean().describe('A run started by cmd.audit.run is going; the findings are the last run’s until it ends.'),
        error: t.nullable(t.string().describe('Why the last run failed or couldn’t be saved; null when it did.')),
        drift: t.array(
          t.object({
            file: t.string(),
            repo: t.string(),
            path: t.string(),
            canonicalPath: t.string(),
            canonicalCount: t.integer().describe('How many repos hold the most common copy.'),
            total: t.integer(),
            variants: t.integer(),
            similarity: t.number().describe('0 to 1, against the most common copy.'),
            custom: t.boolean().describe('So unlike the shared file that it is a different file, not a stale copy.'),
          }).named('AuditDrift'),
        ),
        missing: t.array(
          t.object({
            file: t.string(),
            repo: t.string(),
            haveIt: t.integer(),
            eligible: t.integer(),
            examplePath: t.string(),
          }).named('AuditMissing'),
        ),
        duplicates: t.array(
          t.object({
            files: t.array(t.object({ repo: t.string(), path: t.string(), lines: t.integer() }).named('AuditDuplicateFile')),
            identical: t.boolean(),
            similarity: t.number(),
            sharedLines: t.integer(),
            suggestedHome: t.string(),
            widespread: t.boolean().describe('Held by so many files that it is likely shared boilerplate.'),
            repoCount: t.integer(),
          }).named('AuditDuplicate'),
        ),
      })
      .describe("The last workspace audit: copies of shared agent files that drifted, shared files a repo lacks and the same code in more than one repo (Core's AuditRunModel, run again by cmd.audit.run).")
      .named('AuditSlice'),
    chats: t
      .object({
        available: t.boolean().describe('Whether ChatHost answers; while it does not, every chat is the last one seen, marked unavailable.'),
        chats: t.array(
          t.object({
            chatId: t.string(),
            login: t.string().describe('The login email; "" is the global login.'),
            cwd: t.string(),
            title: t.string(),
            status: t
              .enum(['busy', 'asking', 'idle', 'unavailable'])
              .describe('busy: a turn runs; asking: a permission or question waits for an answer; unavailable: ChatHost is down.')
              .named('ChatStatus'),
            model: t.nullable(t.string()),
            permissionMode: t.nullable(t.string()),
            node: t.nullable(t.string().describe('The mesh machine it runs on; null on this one.')),
            sdkSessionId: t.nullable(t.string()),
            lastActivityAt: t.nullable(t.string().describe('ISO 8601 UTC time of its last event; null when none was seen.')),
            provider: t.optional(t.nullable(t.string().describe('The engine it runs (Codex, Gemini or Kimi); null or absent for Claude.'))),
          }).named('ChatRow'),
        ),
      })
      .describe("Every open chat in ChatHost as an Orchestrator session of kind chat (UiHost's ChatHostLink).")
      .named('ChatsSlice'),
  },
  events: {
    toast: t.object({
      id: t.string(),
      title: t.string(),
      text: t.string(),
      kind: t.string().describe('working, waiting, tickets, quiet, over or other.'),
      at: t.string().describe('ISO 8601 UTC time.'),
      lifetime: t.optional(t.number().describe('Seconds; none is the default.')),
      repo: t.optional(t.string()),
      ticket: t.optional(t.string()),
      tab: t.optional(t.string()),
      peer: t.optional(t.string()),
    }),
    notify: t.object({ title: t.string(), text: t.string() }),
    focusTab: t.object({ tabId: t.string() }),
    sound: t.object({ name: t.string() }),
    commitResult: t.object({
      project: t.string(),
      outcome: t.string().describe('Pushed, NothingToDo or Failed.'),
      detail: t.string().describe('What happened, naming the ticket the commit used or created.'),
      ticketId: t.optional(t.string()),
      ticketCreated: t.boolean(),
    }),
    commitLine: t.object({ line: t.string() }),
    'welcome.build': t
      .object({
        kind: t.enum(['line', 'cloned', 'askApps', 'appsDone', 'error']).named('WelcomeBuildKind'),
        text: t.optional(t.string()),
        cloned: t.integer(),
        alreadyThere: t.integer(),
        failed: t.optional(t.array(t.string())),
        retries: t.optional(t.array(t.string()).describe('One git clone line per repo that failed.')),
        apps: t.optional(t.array(t.string())),
        message: t.optional(t.string()),
      })
      .describe("One thing the workspace build says (Core's WelcomeBuildEvent).")
      .named('WelcomeBuildEvent'),
  },
});
