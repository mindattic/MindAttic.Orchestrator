# Gateway scopes

What each scope reaches at a node's Gateway (M.ORCH-T5004). The code is `TermGatewayTokens` (the scopes), `MemberNodeScope` (what a
link with a member's own machine on it carries), `MemberNodes` (whose link it is and which CLIs it may see) and
`GatewayApp.AccessOf` (one answer per CLI).

| Scope | Who holds it | Subject | Given by |
|---|---|---|---|
| `watch` | the owner or a member | themselves | `POST /auth/token`, `orchestrator gateway token` |
| `interact` | the owner or a member | themselves | the same |
| `peer` | another of the owner's machines | the owner | a peer key at `POST /auth/token`, or a mesh link between two of the owner's machines |
| `member-node` | the other end of a link to or from a member's own (kept) machine | the member who keeps it | the Gateway itself, for one call or stream off such a link |

`member-node` can't be asked for: `POST /auth/token` answers 400 to it. A token of that scope is good only on loopback, while the call
it was minted for runs, and only on a route in the table below.

## Whose link it is

- This node's own keeper comes from its signed certificate and roster (`NodeOwnership`). The other machine's comes from its verified
  certificate and the signed roster. Nothing either side says about itself counts.
- The subject is the calling machine's keeper. When the owner's machine calls a kept one, it is the called machine's keeper.
- Refused when this can't be told: an unreadable certificate or roster, a machine the roster doesn't name, two accepted machines of one
  name with different keepers, or a certificate naming a keeper the roster doesn't.
- `peer` is refused to and from a kept node however it is presented: a peer key made earlier, a token still running, or a call relayed
  through a third machine, which arrives as that machine.
- It is asked again for every call, and every audit interval on an open stream. A change of keeper, org, repo mapping or grant, or a
  revoked node, ends the stream.

## Which CLIs `member-node` may see

All of these hold, for listing, watching and typing alike:

1. The CLI is shared (`orchestrator broadcast`), as for a member. A peer also sees what was never shared; `member-node` doesn't.
2. Its folder is a repo mapped to the keeper's org, and so is the repo it was started for. An unmapped repo counts as nobody's, so map
   the default org's repos by name too: `orchestrator orgs repo <repo> <org>`.
3. Then, by who calls:

| Caller | Called | Watch | Type |
|---|---|---|---|
| a kept node | the owner's | what `term_grants` gives the keeper: same org, or a grant | the keeper's live interact grant, and the CLI owner's consent where the hub policy asks for it |
| the owner's | a kept node | yes | only while a grant its keeper made there lasts: `orchestrator gateway grant node:<machine> interact --for 1h` |
| a kept node | another member's kept node | what `term_grants` there gives the caller's keeper | the same, by a grant to them |
| a kept node | the same keeper's other machine | yes | no |

Typing never counts as the owner's, so the member-viewer keyboard gap applies, on a kept node to the owner's machines as well.
`GET /sessions` from a kept node leaves out a login that isn't its keeper's own.

## Every route, channel and method

"Refused" is also the answer for anything not listed here, and for anything added later, until it is added to `MemberNodeScope`.
Both ends refuse, so an older or altered peer changes nothing.

| Asked | `peer` | `member-node` |
|---|---|---|
| channel `roster` | yes | yes |
| channel `rpc` | yes | the methods below |
| channel `gateway` | the routes a peer key may call | `GET /sessions` only |
| channel `term-stream` | watch and type | by the rules above |
| channel `chat-session`, `ui-sync`, `capacity`, `db-tunnel` | yes | refused |
| channel `file-transfer`, `deploy` | yes (`deploy` from issuers) | refused |
| rpc `health` | yes | yes |
| rpc `cli.peek` | yes | a CLI it may watch |
| rpc `cli.answer`, `cli.reply` | yes | refused: they type past the keyboard gap |
| rpc `capture`, `ui-dump`, `ui-live`, `join`, `flow` | yes | refused |
| rpc `store.agents.read`, `store.ui.since` | yes | refused: they list every machine's CLIs, whatever their org |
| rpc `store.ui.flush` | yes | refused: it can write a `queue/` row, a prompt another machine's CLI is sent. So nothing of a kept node's shared UI state reaches the hub until the hub limits its keys |
| rpc `store.*`, the others the hub has today | yes | yes, each named in `MemberNodeScope`; the hub's own checks apply ([HUB_STORE.md](HUB_STORE.md)) |
| rpc `store.pins.set`, `store.pins.clear` | yes | refused: a pin on a repo steers the owner's machines and logins too. `store.pins.read` gives it its org's repos' pins alone |
| rpc `store.pushes.record` | yes | refused: the owner's machines pull on a recorded push. `store.pushes.latest` gives it its org's repos' pushes alone |
| rpc `store.mail.*` | yes | refused, by the hub's handlers as well: a message can't be tied to a repo of the keeper's org. Nor can mail be sent to a kept node |
| `GET /sessions` | yes | filtered by the rules above |
| `GET /sessions/{id}/stream` | yes | refused; the `term-stream` channel carries it |
| `POST /sessions`, `DELETE /sessions/{id}`, `/restart`, `/move`, `PUT /sessions/{id}/tab` | yes | refused |
| `/chats`, `/consents`, `/logins`, `/tickets`, `/branches` | as each route says | refused |
| every `/mesh/*` route: `capture`, `ui-dump`, `ui-live`, `db-credential`, `remove`, `poke`, `repo-pushed`, `repo-heads`, `hub/{op}` and the rest | as each route says | refused |
