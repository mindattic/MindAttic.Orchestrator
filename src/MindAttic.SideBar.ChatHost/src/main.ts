import path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { query } from "@anthropic-ai/claude-agent-sdk";
import { BridgeError } from "@mindattic/electron-bridge";
import { createNodeHost, listenNodeHost, type NodeHostListener } from "@mindattic/electron-bridge/node";
import type { z } from "zod";
import { createFakeQuery, fakeDataDir, fakeEnvVar, fakeFlag, fakeLaunchEnv, fakePacing, fakeRequested, fakeTitle } from "./fakeEngine.js";
import { FlowReporter } from "./flow.js";
import { acquire } from "./instance.js";
import { createLogger } from "./log.js";
import { CallerRoles } from "./roles.js";
import { chatsDir, dataDir, discoveryFileName, lockFile, promptImagesDir } from "./paths.js";
import { chatEventName } from "./protocol/chat-events.js";
import {
  chatCloseParams,
  chatCreateParams,
  chatDequeueParams,
  chatHistoryParams,
  chatHostDrainParams,
  chatIdParams,
  chatPermissionRespondParams,
  chatQuestionRespondParams,
  chatRenameParams,
  chatReopenParams,
  chatSearchFilesParams,
  chatSendParams,
  chatSetModeParams,
  chatSetModelParams,
  chatSubscribeParams,
  chatUnsubscribeParams,
  type ChatHostDrained,
  type FlowReported,
} from "./protocol/chat-rpc.js";
import { SessionManager } from "./sessions/SessionManager.js";
import { ChatIndex } from "./store/ChatIndex.js";
import { TranscriptStore } from "./store/TranscriptStore.js";
import { UiHostClient } from "./uihost/UiHostClient.js";
import { acpQuery, antigravity, kimi } from "./engines/acp.js";
import { codexProvider, codexQuery } from "./engines/codex.js";
import { liteProvider, liteQuery } from "./engines/lite.js";
import { cliLiteQuery } from "./engines/cliLite.js";

// The stress harness's fake engine (M.ORCH-T4265): on only with --fake or MINDATTIC_CHATHOST_FAKE=1, never by a setting. A fake
// ChatHost keeps its own lock, discovery file, token and chats in the stress folder, so it runs beside the real one and neither
// refuses nor stops the other (M.ORCH-T4775); UiHost stays the one in the real data folder.
const fake = fakeRequested();
const uiHostDir = dataDir();
const dir = fake ? fakeDataDir(uiHostDir) : uiHostDir;
const log = createLogger();

const taken = acquire(lockFile(dir));
if ("heldBy" in taken) {
  log.info("ChatHost is already running; this start exits", { heldBy: taken.heldBy });
  process.exit(0);
}
const lock = taken;

log.info("ChatHost started", { pid: process.pid, node: process.version });

if (fake) {
  log.info("ChatHost started in fake mode: chats stream scripted markdown, start no Claude process and report no usage", {
    switch: process.argv.includes(fakeFlag) ? fakeFlag : fakeEnvVar,
    ...fakePacing(),
  });
}
const chatsRoot = chatsDir(dir);

let listener: NodeHostListener | undefined;
let stopping = false;
function stop(reason: string, code = 0): void {
  if (stopping) return;
  stopping = true;
  log.info("ChatHost stopping", { reason });
  flow.stop();
  const written = chats.closeAll();
  uiHost.close();
  host.shutdown(reason);
  void Promise.allSettled([written, listener?.stop()]).finally(() => {
    lock.release();
    process.exit(code);
  });
}

const roles = new CallerRoles(log);
const host = roles.guard(createNodeHost({
  name: "MindAttic.Orchestrator.ChatHost",
  onShutdown: (reason) => {
    stop(reason);
  },
}));

const uiHost = new UiHostClient(uiHostDir);
const chats = new SessionManager({
  queryFn: fake ? createFakeQuery() : query,
  // Other CLIs run headless behind the same chat protocol (M.ORCH-T4883, feature M.ORCH-T4879).
  engines: fake ? {} : { [codexProvider]: codexQuery(), [antigravity.provider]: acpQuery(antigravity), [kimi.provider]: acpQuery(kimi), [liteProvider]: cliLiteQuery(liteQuery(path.join(chatsRoot, "lite")), query) },
  launchEnv: fake ? fakeLaunchEnv : (login, cwd) => uiHost.launchEnv(login, cwd),
  log,
  imagesDir: promptImagesDir(),
  transcripts: new TranscriptStore(chatsRoot, log),
  index: new ChatIndex(path.join(chatsRoot, "chats.json"), log),
  emit: (event) => {
    host.emit(chatEventName, event);
  },
});

function takeFlowAnswer(answer: FlowReported): void {
  if (typeof answer.parkIdleMinutes === "number") chats.parkIdleAfter(answer.parkIdleMinutes);
  if (typeof answer.archiveIdleChatHours === "number") chats.archiveIdleAfter(answer.archiveIdleChatHours);
}

const flow = new FlowReporter({
  counts: () => chats.flow(),
  report: (report) => uiHost.reportFlow(report),
  answered: takeFlowAnswer,
  log,
});

/** How long ChatHost waits on UiHost's first answer before restoring chats without it. */
const firstAnswerWaitMs = 3000;

/**
 * Reports the empty flow once before the chats are restored, so UiHost's answer carries ArchiveIdleChatHours in time for
 * restore to archive a chat already past it instead of reviving it (M.ORCH-T5106). Without an answer in time, every chat is
 * restored and the regular reports' first answer archives the idle ones.
 */
async function takeFirstAnswer(): Promise<void> {
  if (fake) return;
  const answer = await Promise.race([
    uiHost.reportFlow({ ...chats.flow(), atUtc: new Date().toISOString() }),
    delay(firstAnswerWaitMs, undefined, { ref: false }),
  ]).catch(() => undefined);
  if (answer !== undefined) takeFlowAnswer(answer);
}

function parse<S extends z.ZodType>(schema: S, params: unknown): z.infer<S> {
  const parsed = schema.safeParse(params);
  if (!parsed.success) throw new BridgeError("invalidParams", parsed.error.issues.map((i) => `${i.path.join(".")}: ${i.message}`).join("; "));
  return parsed.data;
}

// Once chathost.drain has found no turn running it refuses anything that would start one (M.ORCH-T4739): the check and the
// refusal share Node's one thread, so no chat.send can slip in between the drained answer and the shutdown on the next tick.
let draining = false;
function refuseWhileDraining(): void {
  if (draining || stopping) throw new BridgeError("refused", "ChatHost is restarting for an update; send again in a moment.");
}

host.mapMethod("chat.create", (params) => {
  refuseWhileDraining();
  const create = parse(chatCreateParams, params);
  return chats.create(fake ? { ...create, title: fakeTitle(create.title, create.cwd) } : create);
});
host.mapMethod("chat.send", (params) => {
  refuseWhileDraining();
  return chats.send(parse(chatSendParams, params));
});
host.mapMethod("chat.dequeue", (params) => {
  chats.dequeue(parse(chatDequeueParams, params));
  return {};
});
host.mapMethod("chat.interrupt", async (params) => {
  await chats.interrupt(parse(chatIdParams, params));
  return {};
});
host.mapMethod("chat.setMode", (params) => chats.setMode(parse(chatSetModeParams, params)));
host.mapMethod("chat.setModel", async (params) => {
  await chats.setModel(parse(chatSetModelParams, params));
  return {};
});
host.mapMethod("chat.models", (params) => chats.models(parse(chatIdParams, params)));
host.mapMethod("chat.statusLine", (params) => chats.statusLine(parse(chatIdParams, params)));
host.mapMethod("chat.commands", (params) => chats.commands(parse(chatIdParams, params)));
for (const name of ["chat.permission.respond", "chat.respond"]) {
  host.mapMethod(name, (params) => {
    chats.respond(parse(chatPermissionRespondParams, params));
    return {};
  });
}
host.mapMethod("chat.question.respond", (params) => {
  chats.answer(parse(chatQuestionRespondParams, params));
  return {};
});
// A fake ChatHost marks each chat it lists, so the stress harness tells it from a real one by more than the stress- title.
host.mapMethod("chat.list", () => (fake ? chats.list().map((chat) => ({ ...chat, fake: true as const })) : chats.list()));
host.mapMethod("chat.subscribe", (params, { sessionId }) => chats.subscribe(parse(chatSubscribeParams, params), sessionId));
host.mapMethod("chat.unsubscribe", (params, { sessionId }) => {
  chats.unsubscribe(parse(chatUnsubscribeParams, params), sessionId);
  return {};
});
host.mapMethod("chat.history", (params) => chats.history(parse(chatHistoryParams, params)));
host.mapMethod("chat.searchFiles", (params) => chats.searchFiles(parse(chatSearchFilesParams, params)));
host.mapMethod("chat.rename", (params) => {
  chats.rename(parse(chatRenameParams, params));
  return {};
});
host.mapMethod("chat.reopen", async (params) => {
  refuseWhileDraining();
  await chats.reopen(parse(chatReopenParams, params));
  return {};
});
host.mapMethod("chat.close", (params) => {
  chats.close(parse(chatCloseParams, params));
  return {};
});

// A redeploy asks before it replaces ChatHost (M.ORCH-T3714): once no turn is running and no message is held, ChatHost answers
// drained and stops, and the new one restores the open chats, each resuming its Claude session. Still busy at the timeout, it
// answers what is busy and keeps running.
const drainPollMs = 500;
host.mapMethod("chathost.drain", async (params, { signal }): Promise<ChatHostDrained> => {
  const deadline = Date.now() + parse(chatHostDrainParams, params).timeoutMs;
  for (;;) {
    if (stopping || draining) return { drained: true };
    const { turnsRunning, heldMessages } = chats.flow();
    if (turnsRunning === 0 && heldMessages === 0) {
      draining = true;
      log.info("ChatHost drained for a redeploy");
      setImmediate(() => {
        stop("drained");
      });
      return { drained: true };
    }
    if (signal.aborted || Date.now() >= deadline) return { drained: false, turnsRunning, heldMessages };
    await delay(Math.min(drainPollMs, Math.max(0, deadline - Date.now())), undefined, { signal }).catch(() => undefined);
  }
});

process.on("SIGINT", () => {
  stop("SIGINT");
});
process.on("SIGTERM", () => {
  stop("SIGTERM");
});
process.on("SIGBREAK", () => {
  stop("SIGBREAK");
});
process.on("uncaughtException", (err) => {
  log.error("Unhandled exception", { error: err });
  stop("uncaughtException", 1);
});
process.on("unhandledRejection", (reason) => {
  log.error("Unhandled rejection", { reason });
});

takeFirstAnswer()
  .then(() => chats.restore())
  .catch((err: unknown) => {
    log.error("The chats left open could not be restored", { error: err });
  })
  .then(() => listenNodeHost(host, { folder: dir, fileName: discoveryFileName }))
  .then(
  (listening) => {
    if (stopping) {
      void listening.stop();
      return;
    }
    listener = listening;
    // A fake ChatHost's counts would overwrite the real one's in UiHost, which decides redeploys by them.
    if (!fake) flow.start();
    log.info("ChatHost listening", { port: listening.port, path: listening.path, discoveryFile: listening.discoveryFile });
  },
  (err: unknown) => {
    log.error("ChatHost could not listen", { error: err });
    stop("listen failed", 1);
  },
);
