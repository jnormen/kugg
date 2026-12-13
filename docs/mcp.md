# Kugg over MCP

How an agent CLI (Claude Code, Codex, GitHub Copilot CLI) and the Kugg server talk: what works
today, how a card runs when it is started over MCP, and what MCP can and cannot push. [Architecture](architecture.md) shows where MCP sits among
the other connections. The spec behind the shared server is [spec-delad-server.html](spec-delad-server.html).

## The tools

While the dashboard runs (`Kugg.Cli` or `Kugg.Server`), it serves MCP at
`http://localhost:<port>/mcp`: stateless Streamable HTTP, on the same Kestrel host as the page.
When configured with `kugg init`, agent CLIs talk to the `kugg mcp` stdio bridge, which auto-starts
the local container and worker on first call, registers the current Git repository, and streams SSE
notifications to stdout in real time.

The following tools read factory state:

| Tool | Returns |
| --- | --- |
| `list_boards` | Every board: ID (`<workspace-id>/<board-id>`), repository, name, start step, `usesRepository`, columns with their steps and triggers, cards per stage |
| `list_cards` | The cards on one board, newest first, with the question a card waits on |
| `get_card` | One card: request, stage, note, branch, allowed actions, latest events, report files |
| `get_step` | One step, including disabled status and the outcome followed while disabled: its agents with primary skill, models and supporting skills, and where each outcome routes |
| `list_workspaces` | Workspaces and their attached repositories |
| `runner_status` | Online runners, capabilities, queued steps, active leases and pending cleanups |
| `get_card_diff` | The changes made on a card's branch |
| `read_card_file` | One file from the card's artifact directory |
| `get_insights` | Cost, tokens, timing, rework and how often a step sends a card back or waits for its owner. Pass `board` for one board and optionally `days`. Omitting `board` aggregates all boards on the server. |
| `list_memory` | The standing decisions for a board |
| `get_skill_optimization` | Follows an optimizer run: status, report and its suggestion when it made one |
| `list_skill_proposals` | What optimizer runs suggest for skills in a workspace: scores, proposed edits, the full proposed instructions and whether each is applied |

### Choose the destination

A browser tab’s workspace selection is local to that tab. MCP calls do not inherit it. To target a workspace explicitly, use `list_workspaces` for the workspace ID and attached repositories. Match that ID against the first part of the full IDs from `list_boards`. Check `usesRepository` and the configured triggers. For example, `support/dark-factory` and `demo-workspace/dark-factory` can have different entry columns and repositories.

The bundled `/factory` asks for a workspace first when needed and offers its eligible boards. Outside Git, it offers that workspace’s repositories when the chosen board requires one. Give it a full board ID when names overlap. On a fresh installation the [enterprise demo](workspace.md#enterprise-demo) accepts new cards on Orchestrator. Use `kugg run --board demo-workspace/orchestrator "task: Check the release notes"`. Older demos following the standalone template still receive cards on `demo-workspace/dark-factory`. Both use `create_card` and the `mcp` trigger. A card created in **Jobs** has already entered via `dashboard`. Use `take_over_card` with its board and card IDs to continue that card.

### Change settings

These tools change workspace and board configuration:

| Tool | Does |
| --- | --- |
| `attach_repository` | Attaches a local checkout to a global workspace. Disconnect a repo workspace in the dashboard before reassigning its checkout. |
| `detach_repository` | Removes a checkout from a global workspace. A repo workspace keeps its checkout until you disconnect the workspace. |
| `save_memory` | Creates or updates a standing decision for a board |
| `optimize_skill` | Starts one optimizer run for a skill with the session's CLI, after the person agreed to session analysis. Changes no skill |
| `apply_skill_proposal` | Writes an optimizer suggestion to the workspace's copy of the skill. The skill's header is kept |
| `revert_skill_proposal` | Puts the workspace's skill back as it was before the suggestion. Refused when the skill was edited since |

Six tools start, follow and control a card, returning its current turn. On creation the server watches the card for up to five seconds so an early question or failure can reach the same CLI call.

| Tool | Does |
| --- | --- |
| `create_card` | Puts a new card on a board, in the column whose triggers list `mcp`, and starts it. `cli` names the agent CLI the session runs in (`claude`, `codex`, `copilot`): the card's agents run in the same one. `reference` names the ticket or URL it came from, `repo` the CLI's repository (`git remote get-url origin`, omitted or ignored for boards with `repository: none`). `team` hands the card to the team's runner, on a server that hands its work to [runners](runners.md). `startedBy` (`git config user.name`) says whose card it is, and `baseBranch` where it starts from: a server without a checkout of the repository cannot read them itself |
| `take_over_card` | Claims and starts a card that has no active agent (waiting for a CLI, stopped, failed or waiting for a runner), binding it to this CLI, owner and repository |
| `wait_card` | Follows a running card directly over MCP. Streams live stage transitions, tool activity and completed step summaries via MCP `notifications/progress`, and returns as soon as a step finishes (`stopOnStep: true`), the card asks a question, the card ends, or the wait window elapses (default `45`s). Pass the returned `stepCount` and `eventCount` as `afterSteps` and `afterEvents` on the next call |
| `answer_card` | Answers the question a card waits on (with `rework: true` when asking for changes). The card then goes on by itself |
| `resume_card` | Runs a card again that failed (from the step that failed), that its owner stopped, or whose run was interrupted |
| `stop_card` | Stops a running card so it pauses and can be resumed later, or with `cancel: true` permanently cancels a waiting, stopped or failed card |

A turn's `status` is `working` (the dashboard runs the card), `waiting` (ask the person `question`),
or `done`, `failed`, `stopped` (with the card's `note`). `next` says in words what the CLI does now,
and `url` is the dashboard's address. A turn names the board and card the card is on now: after a
route sends it to another board, use those (the card becomes `<id>~<board it started on>`); the old
ones still find it.

The read tools answer from `BoardIndex`, as the page does.

## How a card runs when a CLI starts it

The dashboard runs the card through the same runner queue (`RunnerQueue`) as a card started on the
page: locally its built-in `OwnRunner` takes the step (or an external [runner](runners.md) when
started with `--runners` or shared across machines) and starts the agent CLI without a window
(`claude -p`, `codex exec`, `copilot -p`) for each agent of each step. On Git boards the step runs
in the card's worktree; on `repository: none` boards it runs in an isolated per-card workspace
folder. After the initial response, the session that called `create_card` can close. The worker continues independently. MCP is the
control surface: start a card, see where it stands, answer it.

```mermaid
sequenceDiagram
    actor You
    participant CLI as Your CLI + /factory
    participant Server as Kugg dashboard (MCP)
    participant Agent as Agent CLI without a window
    You->>CLI: /factory add a filter
    CLI->>Server: create_card(request, cli)
    Server-->>CLI: working: card 012, the dashboard's address
    CLI->>Server: wait_card(board, card)
    loop each step, by the board's routes
        Server->>Agent: starts the step's agent in the card's worktree
        Server--)CLI: notifications/progress (live stage, tool & step summary)
        Agent-->>Server: report and outcome
    end
    Agent-->>Server: outcome ASK and a question
    Note over Server: the card waits in Needs you: nothing runs
    Server-->>CLI: wait_card returns status=waiting with the question
    CLI-->>You: shows the question
    You->>CLI: the answer
    CLI->>Server: answer_card
    Server->>Agent: a new agent goes on with the answer
```

What follows from it:

- The dashboard runs while the card works. Started with runners, it keeps the card and chooses its steps, and a [runner](runners.md) does the work.
- Close the CLI and the card goes on. Its question is on the dashboard, and any CLI can answer it with `answer_card`.
- `/factory` follows the card directly over MCP with `wait_card(board, card)` — no `curl` command and no separate `kugg watch` terminal needed. While waiting (default 45s window to stay safely below every MCP client's tool timeout), `wait_card` streams live stage transitions, tool activity and completed step summaries via MCP `notifications/progress` (SSE forwarded in real time by `kugg mcp`) and returns as soon as a step completes, the card asks a question, the card ends, or the wait window elapses. Pass the returned `stepCount` and `eventCount` as `afterSteps` and `afterEvents` on the next call so only new lines are shown.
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

Running `kugg` (from `Kugg.Cli`) sets this up automatically on first run (and checks for CLI updates):
it installs the global `/factory` skill and registers the auto-starting `kugg mcp` stdio bridge in
Claude Code, Codex CLI and GitHub Copilot CLI. Use `kugg connect <url>` later to point all of them
at a shared Kugg server, or `kugg init` to re-run setup explicitly.

To connect directly over HTTP to an already running server by hand:

| CLI | Add the server |
| --- | --- |
| Claude Code | `claude mcp add --transport http kugg http://127.0.0.1:5171/mcp` |
| Codex | Under `[mcp_servers.kugg]` in `~/.codex/config.toml`: `url = "http://127.0.0.1:5171/mcp"` |
| GitHub Copilot CLI | `/mcp add` in a session, type HTTP, URL `http://127.0.0.1:5171/mcp` |

Use port 5180 for `aspire run`. Only this machine can connect, a request must name `localhost:<port>`,
and a web page from another site is refused.

## What you see in Aspire

Every MCP call is a span (`tools/call list_boards`, failed calls marked) with the MCP SDK's
`mcp.server.operation.duration`. Once cards run over MCP, each step visit and agent run is a span too:
see [the README](../README.md#run-it-with-aspire).
