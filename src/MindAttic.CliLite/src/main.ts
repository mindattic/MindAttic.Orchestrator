import { existsSync, statSync } from "node:fs";
import path from "node:path";
import readline from "node:readline";
import { ChatHostClient, ClientError } from "./chatHost.js";
import { pickLogin } from "./logins.js";
import { formatReport, runParity } from "./parity.js";

const usage = `clilite: work a CliLite session (a ChatHost chat on provider Lite) in this terminal.

  clilite <repo-or-folder> [--login <email|name>] [--model <id>]   open a new CliLite chat and attach
  clilite --attach <chatId>                                       attach to an open chat
  clilite --list                                                  list the open chats
  clilite --verify [--login <email|name>] [--only <a,b>] [--keep]  check a CliLite does what Claude Code does (M.ORCH-T5505)

Attached: type and press Enter to send. Esc or Ctrl+C interrupts a turn; Ctrl+C twice when idle, Ctrl+D or /exit
detaches (the chat keeps running in ChatHost); /close closes the chat.`;

/** Lines that arrive within this many milliseconds of each other are one pasted message (CLILITE_PASTE_MS). */
const pasteMs = Number(process.env.CLILITE_PASTE_MS) || 30;
/** A second Ctrl+C within this many milliseconds of the first, when idle, detaches. */
const doubleCtrlCMs = 2000;

interface ChatInfo {
  readonly chatId: string;
  readonly login: string;
  readonly cwd: string;
  readonly title: string;
  readonly state: string;
  readonly provider: string | null;
}

interface Question {
  readonly question: string;
  readonly header: string;
  readonly multiSelect: boolean;
  readonly options: readonly { readonly label: string; readonly description: string }[];
}

type Ask =
  | { readonly kind: "permission"; readonly requestId: string; readonly toolName: string; readonly input: unknown; readonly allowAlways: boolean }
  | {
      readonly kind: "question";
      readonly requestId: string;
      readonly questions: readonly Question[];
      readonly answers: Record<string, string[]>;
      readonly other: Record<string, string>;
    };

type ChatEvent = Record<string, unknown> & { readonly kind: string; readonly seq: number };

const color = process.stdout.isTTY;
const dim = (text: string): string => (color ? `\x1b[2m${text}\x1b[22m` : text);
const red = (text: string): string => (color ? `\x1b[31m${text}\x1b[39m` : text);
const cyan = (text: string): string => (color ? `\x1b[36m${text}\x1b[39m` : text);

const oneLine = (text: string, max: number): string => {
  const flat = text.replace(/\s+/g, " ").trim();
  return flat.length > max ? `${flat.slice(0, max - 1)}…` : flat;
};

/** The argument a tool call is best known by: its command, file, pattern or URL, else its input cut short. */
function toolArg(input: unknown): string {
  if (input === null || typeof input !== "object") return "";
  const fields = input as Record<string, unknown>;
  for (const key of ["command", "file_path", "path", "pattern", "url", "query", "description", "prompt"]) {
    const value = fields[key];
    if (typeof value === "string" && value !== "") return oneLine(value, 80);
  }
  return oneLine(JSON.stringify(input), 80);
}

function parseArgs(argv: readonly string[]): { readonly positional: string[]; readonly options: Map<string, string | true> } {
  const positional: string[] = [];
  const options = new Map<string, string | true>();
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i] ?? "";
    if (!arg.startsWith("--")) {
      positional.push(arg);
      continue;
    }
    const name = arg.slice(2);
    const next = argv[i + 1];
    if (name !== "list" && name !== "help" && name !== "verify" && name !== "keep" && next !== undefined && !next.startsWith("--")) {
      options.set(name, next);
      i++;
    } else options.set(name, true);
  }
  return { positional, options };
}

const isDir = (folder: string): boolean => existsSync(folder) && statSync(folder).isDirectory();

/** A folder path, or a repo's name found beside this terminal's folder (or one above it) or beside this script's repo. */
function resolveFolder(target: string): string {
  const direct = path.resolve(target);
  if (isDir(direct)) return direct;
  const starts = [process.cwd(), path.dirname(process.argv[1] ?? process.cwd())];
  for (const start of starts) {
    for (let dir = start; ; dir = path.dirname(dir)) {
      const candidate = path.join(dir, target);
      if (isDir(candidate)) return candidate;
      if (path.dirname(dir) === dir) break;
    }
  }
  throw new ClientError(`No folder or repo named "${target}".`);
}

async function list(client: ChatHostClient): Promise<void> {
  const chats = await client.call<ChatInfo[]>("chat.list");
  if (chats.length === 0) {
    console.log("No open chats.");
    return;
  }
  for (const chat of chats) {
    console.log(`${chat.chatId}  ${chat.login || "(global)"}  ${chat.provider ?? "Claude"}  ${chat.state}  ${oneLine(chat.title, 60)}`);
  }
}

/** One attached chat: renders its events, reads the person's input and answers its asks. */
class Session {
  readonly #client: ChatHostClient;
  readonly #chatId: string;
  readonly #sent = new Set<string>();
  readonly #asks: Ask[] = [];
  #running = false;
  #atLineStart = true;
  #promptShown = false;
  #replaying = true;
  readonly #held: ChatEvent[] = [];
  #lastCtrlC = 0;
  #pasted: string[] = [];
  #pasteTimer: NodeJS.Timeout | undefined;
  #rl!: readline.Interface;

  constructor(client: ChatHostClient, chatId: string) {
    this.#client = client;
    this.#chatId = chatId;
  }

  async attach(state: string, showTail: boolean): Promise<void> {
    this.#running = state !== "idle";
    this.#client.onEvent = (event) => {
      const chatEvent = event as ChatEvent;
      if (chatEvent.chatId !== this.#chatId) return;
      if (this.#replaying) this.#held.push(chatEvent);
      else this.#render(chatEvent);
    };
    this.#client.onClose = (reason) => {
      this.#line(red(`ChatHost closed the connection (${reason}).`));
      process.exit(1);
    };
    const subscribed = await this.#client.call<{
      nextSeq: number;
      permissions: readonly { requestId: string; toolName: string; input: unknown; allowAlways: boolean }[];
      questions: readonly { requestId: string; questions: readonly Question[] }[];
    }>("chat.subscribe", { chatId: this.#chatId });
    if (showTail && subscribed.nextSeq > 1) {
      const history = await this.#client.call<{ events: ChatEvent[] }>("chat.history", {
        chatId: this.#chatId,
        beforeSeq: subscribed.nextSeq,
        limit: 60,
      });
      const running = this.#running;
      for (const event of history.events) this.#render(event);
      this.#running = running;
    }
    this.#replaying = false;
    this.#startInput();
    for (const event of this.#held.splice(0)) this.#render(event);
    for (const ask of subscribed.permissions) this.#addAsk({ ...ask, kind: "permission" });
    for (const ask of subscribed.questions) this.#addAsk({ kind: "question", requestId: ask.requestId, questions: ask.questions, answers: {}, other: {} });
    if (this.#asks.length > 0) return;
    if (this.#running) this.#line(dim("(a turn is running; Esc interrupts)"));
    else this.#showPrompt();
  }

  #startInput(): void {
    this.#rl = readline.createInterface({ input: process.stdin, output: process.stdout, terminal: process.stdin.isTTY, prompt: "> " });
    this.#rl.on("line", (line) => {
      this.#promptShown = false;
      this.#atLineStart = true;
      this.#pasted.push(line);
      clearTimeout(this.#pasteTimer);
      this.#pasteTimer = setTimeout(() => this.#flushInput(), pasteMs);
    });
    this.#rl.on("SIGINT", () => this.#ctrlC());
    this.#rl.on("close", () => this.#detach());
    process.stdin.on("keypress", (_text: string, key: { name?: string } | undefined) => {
      if (key?.name === "escape" && this.#running) void this.#interrupt();
    });
  }

  #flushInput(): void {
    const text = this.#pasted.join("\n");
    this.#pasted = [];
    const ask = this.#asks[0];
    if (ask) {
      void this.#answer(ask, text.trim());
      return;
    }
    const command = text.trim();
    if (command === "/exit") return this.#detach();
    if (command === "/close") {
      void this.#client.call("chat.close", { chatId: this.#chatId }).then(
        () => this.#exit("Chat closed."),
        (error: Error) => this.#exit(red(error.message), 1),
      );
      return;
    }
    if (command === "") {
      this.#showPrompt();
      return;
    }
    this.#running = true;
    this.#client.call<{ messageId: string }>("chat.send", { chatId: this.#chatId, text }).then(
      (sent) => this.#sent.add(sent.messageId),
      (error: Error) => {
        this.#line(red(error.message));
        this.#running = false;
        this.#showPrompt();
      },
    );
  }

  #ctrlC(): void {
    if (this.#running) {
      void this.#interrupt();
      return;
    }
    const now = Date.now();
    if (now - this.#lastCtrlC < doubleCtrlCMs) return this.#detach();
    this.#lastCtrlC = now;
    this.#rl.write(null, { ctrl: true, name: "u" });
    this.#line(dim("(Ctrl+C again to detach; the chat keeps running)"));
    this.#showPrompt();
  }

  async #interrupt(): Promise<void> {
    try {
      await this.#client.call("chat.interrupt", { chatId: this.#chatId });
      this.#line(dim("(interrupted)"));
    } catch (error) {
      this.#line(red((error as Error).message));
    }
  }

  #addAsk(ask: Ask): void {
    if (this.#asks.some((held) => held.requestId === ask.requestId)) return;
    this.#asks.push(ask);
    if (this.#asks.length === 1) this.#showAsk();
  }

  #showAsk(): void {
    const ask = this.#asks[0];
    if (!ask) return;
    if (ask.kind === "permission") {
      const choices = ask.allowAlways ? "[y]es / [n]o / [a]lways" : "[y]es / [n]o";
      this.#line(cyan(`? Allow ${ask.toolName}(${toolArg(ask.input)})? ${choices}`));
    } else {
      const question = ask.questions[Object.keys(ask.answers).length];
      if (!question) return;
      this.#line(cyan(`? ${question.question}${question.multiSelect ? " (numbers, comma-separated)" : ""}`));
      question.options.forEach((option, i) => this.#line(`  ${String(i + 1)}. ${option.label}${option.description ? dim(` - ${option.description}`) : ""}`));
      this.#line(dim("  or type an answer"));
    }
    this.#showPrompt(true);
  }

  async #answer(ask: Ask, text: string): Promise<void> {
    try {
      if (ask.kind === "permission") {
        const key = text.toLowerCase()[0];
        const decision = key === "y" ? "allow" : key === "a" && ask.allowAlways ? "allowAlways" : key === "n" ? "deny" : undefined;
        if (!decision) return this.#showAsk();
        this.#asks.shift();
        await this.#client.call("chat.permission.respond", { chatId: this.#chatId, requestId: ask.requestId, decision });
      } else {
        const question = ask.questions[Object.keys(ask.answers).length];
        if (!question) return;
        const picks = text.split(",").map((part) => Number(part.trim()));
        const labels = picks.every((n) => Number.isInteger(n) && n >= 1 && n <= question.options.length)
          ? picks.map((n) => question.options[n - 1]?.label ?? "")
          : [];
        if (labels.length === 0 && text === "") return this.#showAsk();
        ask.answers[question.question] = question.multiSelect ? labels : labels.slice(0, 1);
        if (labels.length === 0) ask.other[question.question] = text;
        if (Object.keys(ask.answers).length < ask.questions.length) return this.#showAsk();
        this.#asks.shift();
        await this.#client.call("chat.question.respond", {
          chatId: this.#chatId,
          requestId: ask.requestId,
          answers: ask.answers,
          other: ask.other,
        });
      }
    } catch (error) {
      this.#line(red((error as Error).message));
    }
    if (this.#asks.length > 0) this.#showAsk();
  }

  #dropAsk(requestId: unknown): void {
    const index = this.#asks.findIndex((ask) => ask.requestId === requestId);
    if (index < 0) return;
    this.#asks.splice(index, 1);
    if (index === 0) this.#showAsk();
  }

  #render(event: ChatEvent): void {
    const own = event.parentToolUseId === null || event.parentToolUseId === undefined;
    switch (event.kind) {
      case "turn.start": {
        this.#running = true;
        const text = event.userText;
        if (typeof text === "string" && text !== "" && !this.#sent.has(String(event.userMessageId))) this.#line(dim(`> ${oneLine(text, 200)}`));
        break;
      }
      case "text.delta":
        if (own) this.#write(String(event.text));
        break;
      case "text.block":
        if (own) this.#line(String(event.text).trimEnd());
        break;
      case "block.end":
        if (!this.#atLineStart) this.#write("\n");
        break;
      case "tool.use":
        if (own) this.#line(`● ${String(event.name)}(${toolArg(event.input)})`);
        break;
      case "tool.result":
        if (own) {
          const content = String(event.content);
          const result = `  ⎿ ${oneLine(content, 100) || "(no output)"}`;
          this.#line(event.isError ? red(result) : dim(result));
        }
        break;
      case "turn.end":
        this.#running = false;
        this.#line(dim(`(${(Number(event.durationMs) / 1000).toFixed(1)} s, $${Number(event.costUsd).toFixed(4)})`));
        if (!this.#replaying) this.#showPrompt();
        break;
      case "error":
        this.#line(red(`Error: ${String(event.message)}`));
        break;
      case "session.resumeFailed":
        this.#line(dim(`(could not resume the session: ${String(event.reason)})`));
        break;
      case "permission.request":
        if (!this.#replaying)
          this.#addAsk({ kind: "permission", requestId: String(event.requestId), toolName: String(event.toolName), input: event.input, allowAlways: event.allowAlways === true });
        break;
      case "question.request":
        if (!this.#replaying)
          this.#addAsk({ kind: "question", requestId: String(event.requestId), questions: event.questions as Question[], answers: {}, other: {} });
        break;
      case "permission.resolved":
      case "question.resolved":
        this.#dropAsk(event.requestId);
        break;
    }
  }

  #clearPrompt(): void {
    if (!this.#promptShown) return;
    readline.clearLine(process.stdout, 0);
    readline.cursorTo(process.stdout, 0);
    this.#promptShown = false;
  }

  #write(text: string): void {
    if (text === "") return;
    this.#clearPrompt();
    process.stdout.write(text);
    this.#atLineStart = text.endsWith("\n");
  }

  #line(text: string): void {
    this.#write(`${this.#atLineStart ? "" : "\n"}${text}\n`);
  }

  #showPrompt(force = false): void {
    if (this.#replaying || (this.#running && !force) || this.#promptShown) return;
    this.#promptShown = true;
    this.#atLineStart = false;
    this.#rl.prompt(true);
  }

  #detach(): void {
    this.#exit(dim(`Detached; the chat keeps running. clilite --attach ${this.#chatId}`));
  }

  #exit(message: string, code = 0): void {
    this.#line(message);
    this.#client.close();
    process.exit(code);
  }
}

async function main(): Promise<void> {
  const { positional, options } = parseArgs(process.argv.slice(2));
  if (options.has("help") || (positional.length === 0 && !options.has("list") && !options.has("attach") && !options.has("verify"))) {
    console.log(usage);
    return;
  }
  const client = new ChatHostClient();
  await client.connect();
  if (options.has("list")) {
    await list(client);
    client.close();
    return;
  }
  if (options.has("verify")) {
    const wanted = options.get("login");
    const only = options.get("only");
    const account = pickLogin(typeof wanted === "string" ? wanted : undefined);
    console.log(dim(`Verifying CliLite on ${account}...`));
    const outcomes = await runParity(client, account, { only: typeof only === "string" ? only.split(",") : [], keep: options.has("keep") });
    console.log(formatReport(outcomes));
    client.close();
    process.exit(outcomes.every((o) => o.pass) ? 0 : 1);
  }
  const attach = options.get("attach");
  if (attach !== undefined) {
    if (attach === true) throw new ClientError("--attach needs a chat id; clilite --list shows them.");
    const chat = (await client.call<ChatInfo[]>("chat.list")).find((info) => info.chatId === attach);
    if (!chat) throw new ClientError(`No open chat ${attach}; clilite --list shows them.`);
    console.log(dim(`Attached to ${chat.chatId} (${chat.provider ?? "Claude"} on ${chat.login || "the global login"}, ${chat.cwd})`));
    await new Session(client, chat.chatId).attach(chat.state, true);
    return;
  }
  const login = options.get("login");
  const model = options.get("model");
  const cwd = resolveFolder(positional[0] ?? ".");
  const account = pickLogin(typeof login === "string" ? login : undefined);
  const created = await client.call<{ chatId: string }>("chat.create", {
    login: account,
    cwd,
    provider: "Lite",
    ...(typeof model === "string" ? { model } : {}),
  });
  console.log(dim(`CliLite ${created.chatId} on ${account} in ${cwd}`));
  await new Session(client, created.chatId).attach("idle", false);
}

main().catch((error: unknown) => {
  console.error(error instanceof ClientError ? error.message : `clilite: ${(error as Error).message}`);
  process.exit(1);
});
