# Contract: repo pushed (version 1)

M.ORCH-T3315, part of M.ORCH-T3312 (epic M.ORCH-T3308).

"A branch of a repo moved on its origin." Every mesh node that holds a checkout of the repo hears it and
fast-forwards, so no CLI starts a turn on a stale tree.

- Record: `MindAttic.SideBar.Mesh.RepoPushedEvent` (with `RepoPushSource` and `RepoStaleMarker`),
  `src/MindAttic.SideBar.Core/Mesh/RepoPushedEvent.cs`.
- Schema: [`repo-pushed.schema.json`](repo-pushed.schema.json) (JSON Schema 2020-12).

## The event

| Field      | Type          | Meaning                                                                    |
|------------|---------------|----------------------------------------------------------------------------|
| `version`  | `1`           | The contract version. A receiver drops a version it doesn't know.          |
| `eventId`  | GUID string   | Unique per push. The dedupe key.                                           |
| `repo`     | string        | The repo's full name, `owner/name`.                                        |
| `branch`   | string        | The branch that moved, without `refs/heads/`.                              |
| `before`   | sha (40/64)   | The branch's sha before the push; all zeros when the push created it.      |
| `after`    | sha (40/64)   | The branch's sha after the push.                                           |
| `source`   | object        | Who saw the push (below).                                                  |
| `pushedAt` | ISO-8601 UTC  | When the push was seen.                                                    |

`source` is one of:

- `{ "kind": "mesh", "node": "<mesh node>", "login": "<login that pushed>" }` - push detection on a node.
- `{ "kind": "github-webhook" }` - the GitHub webhook receiver; no node or login.

Example:

```json
{
  "version": 1,
  "eventId": "3f2c1a9e-6d0b-4c8e-9a51-2b7d4e6f8a10",
  "repo": "mindattic/MindAttic.Orchestrator",
  "branch": "main",
  "before": "e5da9d92c0ffee00000000000000000000000000",
  "after": "0dc21d45c0ffee00000000000000000000000000",
  "source": { "kind": "mesh", "node": "DESKTOP-A", "login": "someone@example.com" },
  "pushedAt": "2026-12-06T14:00:00.000Z"
}
```

Unknown properties are ignored, so an addition that doesn't change meaning stays version 1; anything that
does bumps `version`.

## Semantics

- **At least once.** A sender may repeat an event (retries, several transports, the webhook and a node both
  seeing the same push). Receivers dedupe by `eventId`; the same push seen by two sources may carry two ids,
  which is harmless because of the next rule.
- **Idempotent, fast-forward only.** A receiver acts only when its checkout doesn't already contain `after`,
  and then only by fast-forwarding (`git merge --ff-only` / `git pull --ff-only`). It never resets, rebases,
  stashes or discards local work; a checkout that can't fast-forward (diverged, dirty in the way) is left as
  it is and logged. So a late, repeated or out-of-order event can't move a branch backwards.
- **Transport-agnostic.** The event is the JSON object above, whatever carries it: today a gateway peer poke
  between mesh nodes; later MindAttic.Relay or NATS. A transport adds no fields to the event itself.

## Stale marker

The receiving daemon records each event it accepts for a checkout in that checkout's git dir:

- Path: `.git/mindattic/origin-head` (inside the folder a `.git` file's `gitdir:` names, when `.git` is a file).
- Format: one line, `<branch> <sha> <eventId>`, space-separated, then a newline. `<sha>` is the event's
  `after`. Example: `main 0dc21d45c0ffee00000000000000000000000000 3f2c1a9e-6d0b-4c8e-9a51-2b7d4e6f8a10`.
- Written whole through a temp file and a rename, so a reader sees the old line or the new one, never half.
  The last accepted event wins.

The MindAttic.Agency pre-turn pull hook reads it before a turn: when the checkout is on `<branch>` and doesn't
contain `<sha>`, it fast-forwards (same rule as above); otherwise it does nothing. A missing or malformed
marker means "nothing known", not "stale". The hook never writes the marker.

## Consumers

- Push detection on a node (M.ORCH-T3354) - produces `source.kind = mesh`.
- Fan-out to peers (M.ORCH-T3355) - carries it: the detecting daemon posts each event to every paired peer's gateway at
  `POST /mesh/repo-pushed` with its peer token (one retry for a miss); the gateway puts it on its daemon's inbox, which dedupes
  by `eventId` and never sends it on. Each daemon keeps its last event per repo and branch in the gateway folder's
  `repo-heads.json`, served at `GET /mesh/repo-heads`; on the mesh heartbeat (start, the mesh back after an outage, every 15
  minutes) a node reads its peers' and treats any unseen event its checkout is behind on as received.
- Peer pull (M.ORCH-T3356) - applies it, writes the marker: `RepoPushPull` fast-forwards the checkout's main line
  (`MeshLeases.SyncCheckout`, fast-forward only; another branch is not pulled). A checkout it can't bring up (dirty or
  diverged) is left as it is and kept in the gateway folder's `repo-stale.json`, which the dashboard shows as a notice until
  the checkout holds the sha (rechecked each minute on the mesh heartbeat).
- GitHub webhook receiver (M.ORCH-T3360) - produces `source.kind = github-webhook`. GitHub posts each push to a node's gateway at
  `POST /github/push` (no bearer token); the gateway answers 404 until the webhook's secret is in the Vault (token bucket `GitHub`,
  entry `webhook-secret`), refuses with 401 a delivery whose `X-Hub-Signature-256` isn't the body's HMAC-SHA256 under it, drops a
  ping, tag push or branch deletion (200), and puts a branch push on its daemon's inbox (202). The daemon makes it an event whose
  `eventId` is GitHub's `X-GitHub-Delivery` GUID (so GitHub's redelivery dedupes), takes it itself and sends it to every paired
  peer as above, and writes it as its own row of the shared mesh database's `mesh_repo_pushes` (M.ORCH-T3436, schema version 14,
  applied by the owner through setup-node). Every node's catch-up reads each repo and branch's newest row there (last 30 days)
  besides its peers' repo-heads, so a node offline during the poke catches up even when its peers are offline too. A spoke
  writes and reads those rows through its hub ([HUB_STORE.md](HUB_STORE.md), M.ORCH-T5713); a member's own machine writes none.
- MindAttic.Agency pre-turn pull hook (MAT-T572) - reads the marker.
