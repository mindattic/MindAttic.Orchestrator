---
layer: contract
status: skeleton
ticket: M.ORCH-T3642
---
# Electron UI protocol

Skeleton written with [architecture.md](architecture.md) (M.ORCH-T3642). M.ORCH-T3644 fills in the records in
`Core/Ui/Protocol` and the generated `contract.ts`; this page is then kept in step with them in the same commit. The
envelope, hello, auth and snapshot/patch rules are the kit's (`@mindattic/electron-bridge`,
`MindAttic.Components.Electron.Host`); the method and slice names below are the Orchestrator's.

## 1. Envelope

JSON-RPC 2.0, one message per WebSocket text frame, UTF-8, camelCase, one shared `JsonSerializerOptions` in .NET.

- Request: `{ "jsonrpc": "2.0", "id": 7, "method": "cmd.tab.rename", "params": { ... } }`
- Response: `{ "jsonrpc": "2.0", "id": 7, "result": { ... } }` or `{ ..., "error": { "code", "message", "data" } }`
- Notification (either direction): no `id`.
- Cancellation: notification `$/cancel` `{ "id": 7 }`. The handler sees a cancelled token; the response is error
  `-32800`.
- Every client request has a timeout (default 30 s, per-method override in the contract). A timed-out request is
  cancelled and fails with `Timeout` on the client.

## 2. Hello

The first frame from the client, within `UiHelloTimeoutSeconds`:

```json
{ "jsonrpc": "2.0", "id": 1, "method": "session.hello",
  "params": { "token": "<from the token file>", "protocolVersion": 1, "client": "electron-main", "clientVersion": "vN",
              "capabilities": ["state.patch", "resume"] } }
```

Result: `{ "protocolVersion": 1, "host": "UiHost" | "ChatHost", "hostVersion": "vN", "pid", "capabilities": [...],
"sessionId" }`.

| Close code | Meaning |
|---|---|
| 4400 | first frame was not `session.hello`, or it was malformed |
| 4401 | wrong token |
| 4408 | no hello within the timeout |
| 4426 | protocol version not supported; close reason carries the host's version |
| 4429 | client fell too far behind (send queue over its cap); reconnect and resume |

Capabilities let an older Electron talk to a newer host and the reverse: a feature is used only when both sides list it.

## 3. Errors

| Code | Name | When |
|---|---|---|
| -32700, -32600, -32601, -32602, -32603 | JSON-RPC standard | parse, invalid request, unknown method, bad params, internal |
| -32800 | Cancelled | `$/cancel` or the client timed out |
| 1001 | HostUnavailable | the service behind the method is down (Daemon, database, TermHost) |
| 1002 | NotFound | the tab, login, chat or session id does not exist |
| 1003 | Conflict | the target changed since the client's `rev`; `data` carries the current value |
| 1004 | Refused | a rule refused it (pace cutoff, lock, ACL); `message` is shown to the person as is |
| 1005 | Busy | the target is mid-operation (a running turn, a deploy) |

`message` is plain English for the person; `data` never carries a secret.

## 4. State slices

- `state.subscribe { slices: ["tabs", "logins"], from?: { "tabs": 41 } }` returns `{}` then, per slice, either a
  `state.snapshot` or (when `from` is still in the host's patch window) the missed `state.patch` notifications.
- `state.snapshot { slice, rev, value }`: the whole slice.
- `state.patch { slice, fromRev, rev, ops }`: RFC 6902 ops turning the value at `fromRev` into the value at `rev`. A
  client whose rev is not `fromRev` drops the patch and re-subscribes that slice with `from`.
- `state.unsubscribe { slices }`.
- Patches are batched for `UiPatchBatchMs`; revs are per slice, start at 1 on each host start, and the snapshot carries a
  host `epoch` so a restarted host forces fresh snapshots.

Slices (filled in by M.ORCH-T3646 and the Core extraction tasks T3679 to T3690): `host`, `tabs`, `logins`, `usage`,
`presence`, `sidebar`, `notices`, `inbox`, `queue`, `plans`, `work`, `agents`, `activity`, `hostStats`, `people`,
`orgs`, `settings`.

## 5. UiHost methods

- `cmd.*`: one method per dashboard action (M.ORCH-T3691), e.g. `cmd.cli.new`, `cmd.tab.close`, `cmd.tab.rename`,
  `cmd.tab.move`, `cmd.save.quick`, `cmd.load.quick`, `cmd.daemon.restart`, `cmd.tickets.open`, `cmd.project.open`,
  `cmd.commit.start`, `cmd.login.signIn`, `cmd.login.setColour`, `cmd.settings.set`. Each takes ids, never display
  text, and returns the changed rev or a typed error.
- `chat.launchEnv { login, cwd }` (ChatHost only; refused for any other client): the environment and `claude.exe`
  path for that login, built by Core's `ClaudeLaunchEnv`.
- `log.write { component, records: [{ at, level, message, props }] }`.
- `event.*` notifications from UiHost: `event.toast`, `event.notify`, `event.focusTab`, `event.sound`.

## 6. `/term`

Binary WebSocket `/term?session=<id>` after the same hello (sent as a text frame). Frames: first byte is the kind,
then the payload. `0x01` output (host to client, raw VT bytes), `0x02` input (client to host), `0x03` resize
(`cols:u16, rows:u16`, little-endian), `0x04` scrollback-begin, `0x05` scrollback-end, `0x06` closed (UTF-8 reason).
Scrollback is replayed between `0x04` and `0x05` on attach. Filled in by M.ORCH-T3692.

## 7. ChatHost methods

`chat.create { login, cwd, model?, permissionMode? }`, `chat.list`, `chat.send { chatId, text, attachments? }`,
`chat.subscribe { chatId, fromSeq? }`, `chat.history { chatId, beforeSeq?, limit }`,
`chat.respond { chatId, requestId, answer }`, `chat.interrupt { chatId }`, `chat.setMode`, `chat.setModel`,
`chat.searchFiles { chatId, query }`, `chat.dequeue { chatId, queuedId }`, `chat.close { chatId }`.

Notification `chat.event { chatId, seq, event }` where `event` is one of: `session.init`, `text.delta`, `text.block`,
`thinking.delta`, `thinking.block`, `tool.start`, `tool.result`, `permission.ask`, `question.ask`, `todo.update`,
`turn.start`, `turn.end` (usage and cost), `turn.error`, `queue.update`, `mode.changed`, `model.changed`. `seq` is per
chat and gapless; a client that sees a gap re-subscribes with `fromSeq`. Filled in by M.ORCH-T3654.
