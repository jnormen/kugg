# Kugg over MCP

How an agent CLI (Claude Code, Codex, GitHub Copilot CLI) and the Kugg server talk: what works
today, how a card runs when it is started over MCP, and what MCP can and cannot push. [Architecture](architecture.md) shows where MCP sits among
the other connections. The spec behind the shared server is [spec-delad-server.html](spec-delad-server.html).

## The tools

The dashboard server also serves MCP at `/mcp` over stateless Streamable HTTP.
On a protected server every MCP request needs a bearer token. A `Kugg.Reader` can inspect
the workspaces named by `kugg_workspace`. A `Kugg.Operator` can also change their contents.
Only `Kugg.Admin` may attach or detach server checkouts and runner identities. Runner diagnostics show the
authorized workspaces and omit owners and repository lists for scoped users.
Configure [shared access](architecture.md#shared-access) before connecting. The server derives the
starter from the authenticated identity. The `startedBy` argument is for local sessions.
For a shared server, choose **server → Remote** in `kugg` or use `kugg dashboard https://kugg.example.internal` once.
The standard `kugg mcp` bridge reads the saved dashboard address on each request, clears the previous
session ID when switching servers and streams SSE notifications. In local mode it also starts the
container and worker and registers the current Git repository. For an approved HTTPS server it
starts or reuses the [personal runner](runners.md#choose-where-your-personal-runner-works) and
records the checkout in that server's local registry. MCP never grants this permission.
Direct HTTP registrations and explicit `kugg mcp --server` overrides keep their own target.

A saved draft follows the card on a compatible personal retry. Check the reported save time before assuming edits survived. A skipped save can leave an older point. The MCP client never needs the pairing key. Use [the private CLI prompt](workspace.md#recover-unfinished-code) to pair a device. A pending point prevents changing ownership through takeover.

The following tools are read-only.

| Tool | Returns |
| --- | --- |
| `list_boards` | Every board: ID (`<workspace-id>/<board-id>`), workspace ID, name, first work step (`start`), columns with their steps and triggers, cards per stage |
| `list_cards` | The cards on one board, newest first, with the question a card waits on |
| `get_card` | One card with request, stage, note, branch, allowed actions, latest events, report files, `publishedHead`, `runnerName`, `recoverySavedAt`, `recoveryStatus` and distinct `traceIds` recorded on agent runs. See [Follow a Kugg run](observability.md) |
| `get_step` | One step, including disabled status and the outcome followed while disabled: its agents with primary skill, models and supporting skills, and where each outcome routes |
| `list_workspaces` | Workspaces and their attached repositories |
| `runner_status` | Online runners, capabilities, queued steps, active leases and pending cleanups |
| `get_card_diff` | The changes made on a card's branch |
| `read_card_file` | One file from the card's artifact directory |
| `get_insights` | Cost, tokens, timing, rework and how often a step sends a card back or waits for its owner. Pass `board` for one board and optionally `days`. Omitting `board` aggregates all boards visible to the caller. |
| `list_memory` | The standing decisions for a board |
| `kugg_decide` | Checks a proposed choice against the supplied options. Returns `choice`, `needsClarification` and optional `probabilities`. |
| `get_skill_optimization` | Follows an optimizer run: status, report and its suggestion when it made one |
| `list_skill_proposals` | What optimizer runs suggest for skills in a workspace: scores, proposed edits, the full proposed instructions and whether each is applied |

After a handoff, use the receiving board and the complete card reference from `list_cards`, such as `001-update~orchard`. The suffix names the board that stores the card. If that store cannot be read, check the reported board and retry before starting another job.

`list_cards` and `get_insights` need every possible source board in the selected workspace to include incoming cards. They return a read error if the result would be incomplete. A single-card lookup can still read cards from other healthy stores. Insights reads each source once so a handoff during the request counts the card and its costs once.

### Validate a choice

Pass the original input, a question, and the available options. The current model supplies its own selection.

```json
{
  "question": "Which team owns this request?",
  "input": "My invoice shows the same charge twice.",
  "choices": [
    { "id": "billing", "description": "Charges and invoices" },
    { "id": "support", "description": "Product support" }
  ],
  "choice": "billing"
}
```

Omit `choice` when the evidence is insufficient. The result then has `needsClarification` set to true.
Duplicate IDs or an unknown selection fail validation. This tool makes no model call and supplies no probability estimates.
It has no access to job state. A runner independently checks [card types](workspace.md#write-card-titles-and-fields) against the saved board.

### Choose the destination

MCP does not inherit the browser's workspace. For a new job, the bundled `/factory` uses these choices.

1. Use the specified workspace or the one in a full board ID. If several are visible and none was specified, ask the user to choose from `list_workspaces` even when the checkout matches only one.
2. Use the requested board from `list_boards`, including boards without triggers. If omitted, use the only board or the only board marked `mcp`. With several boards and no unique preference, ask which board. An ambiguous call returns an error before creating a card.
3. Start at the first work step in column order. To go directly to a different step, supply its exact ID as `step`. Earlier steps and their approvals do not run. An unknown step stops creation.

For example, the following `create_card` arguments send a log alert straight to Bug Factory in the enterprise demo.

```json
{"board":"demo-workspace/bug-factory","request":"Investigate the production log error"}
```

The same call accepts separate `workspace` and `board` IDs. The full ID and the workspace must agree when both are given. Use `get_step` to check the selected step's repository requirements.

Inside a matching checkout it supplies the repository and base branch. Outside Git it starts without either. A required step asks when the card lacks a repository. Answer with `answer_card` to continue that visit. A card created in **Jobs** has already entered via `dashboard`. Use `take_over_card` to claim an unassigned card. For an interrupted personal job, use the retry options below.

Run `kugg checkout` from the directory where you asked for work. Use the returned `repo`, `baseBranch` and `startedBy` together. `baseBranch` is the current branch when origin has it, otherwise origin's default branch. A local repository can have a Git root and no remote.

The same answer shows what to settle before the job starts. `ownWork` lists uncommitted files, the number of unpushed commits and changed files that are never sent. Ask whether to take the work along, start without it or cancel. `kugg attach --own-work` uploads it as one patch for `attachments` and leaves the folder as it is. `pushProblem` says why this computer cannot push to origin. The check asks origin with a dry run and sends nothing.

Check the exact identity against the chosen workspace in `list_workspaces`. If absent, ask whether to add this repository to that named workspace. Wait for explicit approval. A refusal ends the request before `create_card`. Never omit a known repository to bypass a refusal.

After approval call `attach_repository` with `workspace`, `confirmed: true` and either `path` for a server checkout or `runnerRepository` for an exact identity advertised by an online runner allowed in this workspace. Check `runner_status` for availability. If needed, `kugg checkout --register` advertises the checkout on the selected personal runner. This alone grants no workspace membership. Re-read `list_workspaces` and verify the link before creating the card. Only administrators can change workspace links. If a link is missing when a later step needs Git, repeat the consent check before answering that same card. After an interrupted write, check the card or list of cards before sending the request again.

For a waiting repository question, the bundled launcher offers an existing checkout or a new repository. Initializing a new project in an empty folder requires explicit consent. Hosting, publishing and linking each require their own authorization. Verify the resulting identity and current question before calling `answer_card` with that identity and visit. To work with files only, answer `continue without a repository`. The card is not asked again. Do not send a yes/no answer as the repository. See [drafts and pull requests](workspace.md#from-a-draft-to-a-pull-request).

### Resume on this computer

For a failed or stopped personal card, open **Jobs → Resume in CLI**. Paste the command
into the agent CLI on the destination computer. It includes the full board ID, card ID,
server address and interruption time. `get_card` exposes the last accepted Git commit and
the assigned runner name when available. `resume_card_here` uses the selected personal runner
for the next attempt. The runner reports back to the same card. Its board routes later steps.

Use the bundled `kugg mcp` bridge with a personal runner enabled for the selected server.
A direct HTTP MCP client has no automatic association with a computer. If the command fails,
check **Runners** and the current card. Never substitute `take_over_card` for a failed
personal retry. Takeover may change the owner and CLI and supply a missing repository. An existing repository stays on the card. A local path may resolve to its first remote when the workspace still registers that exact checkout and Git confirms the identity. Use it to claim work explicitly.

### Change settings

These tools change workspace and board configuration:

| Tool | Does |
| --- | --- |
| `attach_repository` | Links an approved server checkout or runner identity to a global workspace. Requires explicit confirmation. Never moves a server checkout between workspaces. |
| `detach_repository` | Removes a server checkout link or runner identity from a global workspace without deleting files. A repo workspace keeps its checkout until you disconnect the workspace. |
| `save_memory` | Creates or updates a standing decision for a board |
| `optimize_skill` | After consent, uses matching card metrics, evaluations and skill instructions. Defaults to `source: cards`. Explicit `codex` or `claude` requests optional SkillOpt session analysis. Changes no skill |
| `apply_skill_proposal` | Writes an optimizer suggestion to the workspace's copy of the skill. The skill's header is kept |
| `revert_skill_proposal` | Puts the workspace's skill back as it was before the suggestion. Refused when the skill was edited since |

The following tools start, follow and control a card, returning its current turn. On creation the server watches the card for up to five seconds so an early question or failure can reach the same CLI call.

| Tool | Does |
| --- | --- |
| `create_card` | Starts a job for `request`. Supply `workspace`, `board` and optionally `step` as described above. `cli` names the agent CLI the session runs in (`claude`, `codex`, `copilot`): the card's agents run in the same one. `reference` names the ticket or URL it came from, `repo` the explicitly selected target or the current checkout when it matches the workspace in `list_workspaces`. Omit both `repo` and `baseBranch` for an unrelated directory. An external-runner server can accept an explicitly selected remote without a local clone. `team` hands the card to the team's runner, on a server that hands its work to [runners](runners.md). `startedBy` (`git config user.name`) says whose card it is, and `baseBranch` where it starts from: a server without a checkout of the repository cannot read them itself. `otherRepositories` names more repositories of the workspace that the same job changes. `tags` says [what the job is about](workspace.md#sort-jobs-by-tag) in one or two words each. `attachments` takes the IDs printed by `kugg attach <file>` for [images, PDFs and text files](workspace.md#attach-files-to-a-job) |
| `take_over_card` | Claims and starts a card that has no active agent (waiting for a CLI, stopped, failed or waiting for a runner), binding it to this CLI and owner and optionally supplying a missing repository. If the work is not pushed yet, the person chooses between waiting and `startOver` |
| `wait_card` | Follows a running card directly over MCP. Streams live stage transitions, tool activity and completed step summaries via MCP `notifications/progress`, and returns as soon as a step finishes (`stopOnStep: true`), the card asks a question, the card ends, or the wait window elapses (default `45`s). Pass the returned `stepCount` and `eventCount` as `afterSteps` and `afterEvents` on the next call |
| `answer_card` | Answers the question a card waits on (with `rework: true` when asking for changes). The card then goes on by itself |
| `resume_card` | Runs a card again that failed (from the step that failed), that its owner stopped, or whose run was interrupted |
| `resume_card_here` | Retries an interrupted personal card once on the current computer via `kugg mcp`. Pass the copied `server`, `board`, `card` and `interruptedAt` unchanged. The server checks its address, the interruption and runner eligibility. Keeps the same owner, agent and repository. |
| `settle_old_work` | Throws away or keeps work that a finished card left on a computer and never pushed. `get_card` lists it as `oldWork`. Its owner decides |
| `stop_card` | Stops a running card so it pauses and can be resumed later, or with `cancel: true` permanently cancels a waiting, stopped or failed card |

A turn's `status` is `working` (the dashboard runs the card), `waiting` (ask the person `question`),
or `done`, `failed`, `stopped` (with the card's `note`). `next` says in words what the CLI does now,
and `url` is the dashboard's address. A turn names the board and card the card is on now: after a
route sends it to another board, use those (the card becomes `<id>~<board it started on>`); the old
ones still find it.

The read tools answer from `BoardIndex`, as the page does.

## How a card runs when a CLI starts it

Dashboard and MCP requests use the same runner queue. With `kugg dashboard` the server runs in a container and a separate runner starts the agent CLI on the computer with the checkout. A shared server uses the same protocol. Native `kugg serve` can also run an in-process worker. Git-backed agents work in a per-card worktree. Steps running without Git use a per-card folder.

```mermaid
sequenceDiagram
    actor You
    participant CLI as Your chat and /factory
    participant Server as Kugg MCP and queue
    participant Worker as Personal runner
    participant Agent as Agent CLI
    You->>CLI: /factory add a filter
    CLI->>Server: create_card
    Server-->>CLI: Card ID and dashboard link
    CLI->>Server: wait_card
    loop Each step defined by the board
        Worker->>Server: Ask for work
        Server-->>Worker: Assignment and lease
        Worker->>Agent: Start in card directory
        Worker->>Server: Pulse and progress
        Server--)CLI: Progress notifications
        Agent-->>Worker: Report and outcome
        Worker->>Server: Hand in result
    end
    opt The card needs an answer
        Server-->>CLI: Waiting with question
        CLI-->>You: Show question
        You->>CLI: Answer
        CLI->>Server: answer_card
        Worker->>Server: Ask for next assignment
    end
```

What follows from it:

- The dashboard runs while the card works. Started with runners, it keeps the card and chooses its steps, and a [runner](runners.md) does the work.
- Close the CLI and the card goes on. Its question is on the dashboard, and any CLI can answer it with `answer_card`.
- `/factory` follows the card directly over MCP with `wait_card(board, card)` — no `curl` command and no separate `kugg watch` terminal needed. While waiting (default 45s window to stay safely below every MCP client's tool timeout), `wait_card` streams live stage transitions, tool activity and completed step summaries via MCP `notifications/progress` (SSE forwarded in real time by `kugg mcp`) and returns as soon as a step completes, the card asks a question, the card ends, or the wait window elapses. Pass the returned `stepCount` and `eventCount` as `afterSteps` and `afterEvents` on the next call so only new lines are shown.
- Pass `stepCount` back as `afterSteps` and `eventCount` as `afterEvents`. While the card is working, a successful member's result waits for its matching receipt. Parallel summaries follow the order recorded on the card, so a later member can finish before its summary appears.
- Scripts outside MCP can also use the plain HTTP wait endpoint:
  `curl -sSN --retry 20 --retry-delay 3 --retry-all-errors "http://localhost:5171/api/card/wait?board=<board>&card=<card>&stream=1"`.
  `Accept: application/json` gives the turn as JSON, and `seconds=<n>` answers after that long
  while the card still works.
- The card's agents run with the agent CLI's approvals turned off, in the card's own worktree, as
  for a card started on the page. The session's own permission mode does not apply to them.
- The worker that executes the step needs the requested agent CLI. A server using external runners can accept a card while it waits for a matching worker.
- Several cards run side by side, each with its own wait.
- Advice the owner asks for on a waiting card (**Get advice**) runs in the dashboard's agent too.

In an early prototype the session was the worker: `/factory` took each step's work with `take_card`, ran it
in its own subagents and called `report_work`, and kept calling while the card worked or waited.
A waiting session cost a model turn every 50 seconds, a closed window stopped the card, and no
client could be woken from outside. The shared-server spec explains the choice.

## What MCP can push, and what it cannot

Streamable HTTP can deliver several messages while a request is open, including a small
progress update before the result. A notification is a one-way message. A client that
subscribes to task updates can learn that a task finished, then decide what to do next.
Kugg returns a durable card ID and provides the HTTP wait described above. A CLI can
reconnect with that ID after the original request or session has ended.
[C# SDK transports](https://csharp.sdk.modelcontextprotocol.io/v1/concepts/transports/transports.html) · [MCP Tasks extension](https://tasks.extensions.modelcontextprotocol.io/specification/2026-07-28/tasks)

| MCP mechanism | What it does | Starts work in the CLI? |
| --- | --- | --- |
| Notifications (progress, logging, list or resource changed) | The server tells the client something | No: the client receives it, the agent gets no turn |
| Elicitation | The server asks the user something during a tool call | No, but it can put a card's question to the user in the CLI |
| Tasks | A tool call that runs long and answers later | No, but it fits "wait for the answer" |
| Sampling | The server asks the client's model for text | Being removed from the spec (protocol 2026-07-28) |

So nothing depends on Elicitation or Tasks: a card runs without a session, and an open session
follows live progress and receives questions over MCP `wait_card` (streaming `notifications/progress`
while waiting and returning each step summary, question or final result within every client's tool
timeout). Elicitation and Tasks could show a question more smoothly where a client supports them,
and support differs:

| Client | Elicitation | Tasks |
| --- | --- | --- |
| Claude Code | Reported, public beta (Oct 2026) | Reported, public beta |
| Codex CLI | Reported (form mode) | Unknown |
| GitHub Copilot CLI | Sources conflict | Unknown |

The contract uses plain tool calls that answer at once, which every client supports.

Sources: [MCP client concepts](https://modelcontextprotocol.io/docs/2026-07-28/learn/client-concepts.md),
[MCP blog, 2026-07-28](https://blog.modelcontextprotocol.io/posts/2026-07-28/),
[Elicitation in Codex CLI](https://codex.danielvaughan.com/2026/04/10/mcp-elicitation-codex-cli/),
[Copilot CLI channel-port architecture](https://microsoft.github.io/entrabot/claude-copilot-cli-channel-port/),
[Copilot CLI weekly](https://dev.to/htekdev/copilot-cli-weekly-mcp-servers-get-llm-access-2jli),
[MCP client compatibility](https://zuplo.com/learn/mcp/compatibility). Secondary sources: check each
client's own changelog before relying on a row.

## Connect a CLI

Running `kugg` or `kugg dashboard` asks once which installed agent CLIs to connect. The chosen ones get the
global `/factory` skill and the auto-starting `kugg mcp` stdio bridge, which follows the server selected for
the dashboard. Use `kugg connect <url>` later to point all of them at a shared Kugg server. Run `kugg init`
to choose again or repeat a registration, and `kugg init --remove <name>` to disconnect a CLI.

To connect directly over HTTP to an already running server by hand:

| CLI | Add the server |
| --- | --- |
| Claude Code | `claude mcp add --transport http kugg http://127.0.0.1:5171/mcp` |
| Codex | Under `[mcp_servers.kugg]` in `~/.codex/config.toml`: `url = "http://127.0.0.1:5171/mcp"` |
| GitHub Copilot CLI | `/mcp add` in a session, type HTTP, URL `http://127.0.0.1:5171/mcp` |

Use port 5180 for `aspire run`. A local instance accepts loopback hosts. A [private ingress](architecture.md#private-aks-ingress)
uses the configured HTTPS host. Both modes reject other browser origins. Manually pinned HTTP clients
(including `kugg init --http`) keep their fixed URLs. Use `kugg init` to restore the standard bridge.

## What you see in Aspire

Look for the SDK span `tools/call list_boards`. Kugg records `kugg.mcp.calls` and
`kugg.mcp.duration` at the tool handler with the registered name and technical result.
Update queries that used `mcp.server.operation.duration` for tool latency. The new duration
covers the handler only. Unknown tools share the label `unknown`. A tool can fail while
HTTP succeeds. Follow [the trace](observability.md) into a card, its steps and model attempts.
