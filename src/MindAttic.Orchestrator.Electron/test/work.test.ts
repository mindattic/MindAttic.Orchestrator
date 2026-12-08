// Assigned work, agents, repo tiles and the queue over fixture slices (M.ORCH-T3737). Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  agentsSummary,
  filterRepos,
  listLabel,
  openText,
  queueInOrder,
  repoTone,
  roomKind,
  shownLogin,
  ticketLine,
  ticketNote,
  workLists,
  workOf,
  type AgentEntry,
  type AgentsSlice,
  type AssignedSlice,
  type QueueRowEntry,
  type RepoTileEntry,
  type WorkTicket,
} from "../src/renderer/work/work.ts";

const ticket = (id: string, extra: Partial<WorkTicket> = {}): WorkTicket => ({
  id,
  repo: "MindAttic.Orchestrator",
  type: "feature",
  summary: `Summary of ${id}`,
  priority: "",
  name: null,
  sessionId: null,
  assignee: null,
  waiting: null,
  status: "open",
  ...extra,
});

const assigned: AssignedSlice = {
  people: [
    { email: null, name: "Unassigned", trailing: "", outOfRoom: null, room: "hasRoom", roomLabel: "" },
    { email: "someone@example.com", name: "Someone", trailing: "2 assigned", outOfRoom: "At the weekly cutoff", room: "outOfRoom", roomLabel: "Out of room" },
  ],
  logins: [
    { login: "someone@example.com", assigned: [ticket("M.ORCH-T1", { priority: "+2", name: "Short name" })], unassigned: [], active: [], pending: [], closed: [], wontDo: [] },
    { login: "other@example.com", assigned: [], unassigned: [ticket("M.ORCH-T2")], active: [], pending: [], closed: [], wontDo: [] },
  ],
};

const agent = (id: string, isRunning: boolean): AgentEntry => ({
  id,
  role: "implementer",
  state: isRunning ? "running" : "idle",
  unit: "",
  heartbeat: "1m ago",
  isRunning,
  line: "Working M.ORCH-T1",
  tip: "",
  key: id,
});

const tile = (name: string, state: RepoTileEntry["state"], openTickets: number, headline = ""): RepoTileEntry => ({
  name,
  path: `D:\\Projects\\${name}`,
  state,
  openTickets,
  tokensToday: 0,
  tokensText: "",
  stateLabel: state,
  subtitle: "",
  headline,
});

const row = (id: string, rank: number, isNext = false): QueueRowEntry => ({ id, repo: "MindAttic.Orchestrator", rank, isAssigned: false, isNext, reason: "", status: "" });

void test("the work lists are WPF's six, in order, with counts", () => {
  assert.deepEqual(workLists.map((list) => list.label), ["Assigned", "Unassigned", "Active", "Pending", "Closed", "Won't do"]);
  assert.equal(listLabel("Assigned", 3), "Assigned (3)");
});

void test("the panel shows the wanted login while the slice has it, else the first", () => {
  assert.equal(shownLogin(assigned, "OTHER@example.com"), "other@example.com");
  assert.equal(shownLogin(assigned, "gone@example.com"), "someone@example.com");
  assert.equal(shownLogin(undefined, undefined), undefined);
  assert.equal(workOf(assigned, "other@example.com")?.unassigned[0]?.id, "M.ORCH-T2");
});

void test("a ticket row reads its priority, type and name, then who, what it waits on and its status", () => {
  assert.equal(ticketLine(ticket("A", { priority: "+2", name: "Short name" })), "+2 · feature · Short name");
  assert.equal(ticketLine(ticket("A")), "feature · Summary of A");
  assert.equal(ticketNote(ticket("A", { assignee: "Someone", waiting: "M.ORCH-T9" })), "Someone · M.ORCH-T9 · open");
});

void test("a person's room is a badge kind", () => {
  assert.equal(roomKind("hasRoom"), "good");
  assert.equal(roomKind("outOfRoom"), "warn");
  assert.equal(roomKind("notSignedIn"), "neutral");
});

void test("the agents summary counts every login's agents and the running ones", () => {
  const slice: AgentsSlice = { logins: [{ login: "a", agents: [agent("1", true), agent("2", false)] }, { login: "b", agents: [agent("3", false)] }] };
  assert.equal(agentsSummary(slice), "3 agents, 1 running");
  assert.equal(agentsSummary({ logins: [{ login: "a", agents: [agent("1", false)] }] }), "1 agent, 0 running");
  assert.equal(agentsSummary(undefined), "0 agents, 0 running");
});

void test("repo tiles tone by state and search by name or headline", () => {
  assert.equal(repoTone(tile("A", "working", 0)), "good");
  assert.equal(repoTone(tile("A", "waiting", 0)), "warn");
  assert.equal(repoTone(tile("A", "dormant", 2)), "accent");
  assert.equal(repoTone(tile("A", "dormant", 0)), "neutral");
  assert.equal(openText(0), "");
  assert.equal(openText(3), "3 open");
  const repos = [tile("MindAttic.Orchestrator", "working", 1, "Building the sidebar"), tile("MindAttic.Tickets", "dormant", 0)];
  assert.deepEqual(filterRepos(repos, " tickets ").map((r) => r.name), ["MindAttic.Tickets"]);
  assert.deepEqual(filterRepos(repos, "SIDEBAR").map((r) => r.name), ["MindAttic.Orchestrator"]);
  assert.equal(filterRepos(repos, "").length, 2);
});

void test("the queue runs in rank order, the next first among equals", () => {
  assert.deepEqual(queueInOrder([row("C", 3), row("A", 1), row("B", 1, true)]).map((r) => r.id), ["B", "A", "C"]);
});
