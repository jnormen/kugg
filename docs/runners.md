# Server and runners

Kugg uses one unified server + runner queue engine everywhere:

- The **server** keeps the cards, their history and the boards' versions, chooses every step from
  the board's routes and serves the dashboard and MCP API. The CLI starts the server with `--runners` in Docker or Podman.
  The native `kugg serve` command enables an in-process worker by default.
- A **runner** (`Kugg.Runner`, or the server's in-process `OwnRunner`) takes steps from the server's
  queue, starts the agent CLI in the card's worktree (or card workspace folder for `repository: none`
  boards), and hands in the result. It uses no model itself and decides nothing.

Both programs ship from the Kugg solution. [Architecture](architecture.md) has the diagrams: the parts, the protocols and a card's whole way.

    Kugg.Server                           # server + in-process OwnRunner (also accepts external runners)
    Kugg.Server --runners                 # server only: keep the cards, hand steps out to external runners
    Kugg.Runner --server http://localhost:5171 --repo ~/src/orders-api
    Kugg.Server --runners --own-runner    # explicitly enable OwnRunner alongside --runners

The native server listens on localhost by default. The container listens on its internal network.
Publish its port on localhost only and use a trusted tunnel for remote access. The server has no login.

## Install a separate runner

The CLI already starts a separate local worker with the managed container. It stops when that server session ends. On a machine that needs a standalone worker, install the matching runner from the same feed.

```sh
dotnet tool install -g Kugg.Runner --source "https://jnormen.github.io/kugg/index.json"
```

Use `update` in place of `install` to upgrade the standalone runner.

## What happens to a card

1. A card is started on the page or with `create_card`. The server puts its first step in the queue.
2. A runner asks the server for work (`POST /api/runner/take`, held open up to 30 seconds). It gets
   the whole step with a lease: the card, the card's files, the board's version and the board's
   standing decisions. No path of the server's machine is in it.
3. The runner puts those files in its own Kugg folder, prepares a worktree in its checkout or a per-card directory for a repository-free board, and runs the step's members with their assigned instructions and skills.
4. Every five seconds it sends a pulse (`POST /api/runner/pulse`) with the card as the step has
   left it so far. The pulse keeps the lease, lets the server's page show the progress, and its
   answer says when the owner stopped the card.
5. It hands in the step (`POST /api/runner/report`): what each member delivered, the card, and the
   files the step wrote in the card's folder. The server checks the member IDs and outcomes before saving the report.
   An invalid response can be corrected while the lease is valid. A sequential step can return a partial
   report when it stops at an implicit `ASK`. The server follows the configured route after acceptance.

If a CLI returns several results in a single invocation, Kugg checks the final result for a reported error as well as the process exit code. For example, a final Claude result with `is_error: true` fails the attempt even when the process exits with code zero.

A question to the owner ends the step. The card waits on the server in **Needs you** with no runner
busy; the answer puts the step in the queue again.

## When something goes wrong

| What happens | What Kugg does |
| --- | --- |
| A runner stops answering | Its lease runs out after ten minutes without a pulse, and the step is offered again as a new attempt. A late report or pulse on the old lease is refused. The runner polls for a new grant. A separate runner can reuse its last complete, unacknowledged result only on the immediately following attempt for the same assignment, with matching inputs, member receipts and verified Git revisions where applicable. Otherwise it runs the step again. |
| Three runners in a row lose the same step | The card fails and says why. **Resume** offers the step again. |
| The same report arrives twice | It is accepted twice: the runner cannot know whether the first one arrived. |
| The owner stops the card | The runner hears it in its next pulse and ends the step. Its report is no longer taken. |
| The step fails on the runner | The runner reports the error, and the card fails with the runner's words. |
| The server restarts | The step is remembered on its card. The new server offers it again under the same ID, and the original expiry still applies. Restarting cannot extend a lease. |
| No runner may take the card | The step waits. The card's history says whom it waits for. |

## Which runner takes a card

The rule is asked every time a step is handed out:

- The runner has the card's agent CLI (`claude`, `codex` or `copilot`) and a checkout of the card's repository.
- A card is its starter's own: a runner takes it when one of its checkouts commits under the name
  that started the card (`git config user.name`).
- A card handed to the team (`create_card` with `team: true`) is taken only by a team's runner
  (`Kugg.Runner --team`), which takes no person's own cards.

The names are what git says, not a login. Until there is a login, the rule sorts work between
people who trust each other; it does not keep anyone out.

## A server without the code

The server needs no checkout of a card's repository. `create_card` with `repo` (the address) and
`startedBy` makes a card for a repository the server has never seen; the worker that takes its
first step says which branch it starts from (the one its checkout is on, unless `baseBranch` named
one).

In **Jobs**, the workspace comes from the page URL and the board decides whether a repository is needed. The picker offers attached checkouts present on the server. With none available, **From your CLI on takeover** leaves the repository for the claiming CLI. A card created without a CLI waits for takeover, including on a repository-free board. Select **Copy CLI command** and paste it into your agent CLI. A card that still needs a repository can ask its owner for one. See [New card](workspace.md#explore-your-own-flow).

In the [server container](architecture.md#the-server-in-a-container), **About Kugg** shows
**External runners only**. Give the runner access to the checkout and its Git remote.
The bundled PR skills use `gh` or `az repos` there when the board requests them.
The runner returns a saved diff with commit IDs. The dashboard can display that diff even
when the runner is offline. Treat the server volume as sensitive because patches can contain code.

## Code handoff and cleanup

For boards that use a Git repository (`repository: required`, the default), the runner fetches the
card branch from `origin` and verifies the commit accepted by the server. Read-only steps that add
no commits do not push a branch to `origin`. When a step commits changes, publication requires a
clean worktree (checks set aside untracked output). The runner stages the commit on a temporary
Git branch and saves the step report on the server before updating the card branch. If the worker
disappears after the server saves the report, a replacement can finish the same push or confirm an
already published commit without running the agents again. A conflicting change to the card branch
stops publication. A failed fetch from a configured origin stops the step before its agents run.
Repositories without `origin` run locally.

When a card finishes or is cancelled, cleanup removes its clean worktree and keeps a worktree
with uncommitted changes. It deletes the published `workspace/...` branch on `origin` only if the
tip still matches the accepted commit and no unmerged pull request needs the branch.
A headless `--runners` server saves each cleanup across restarts. A matching runner acknowledges
completion through `POST /api/runner/cleanup`. A failed or unacknowledged cleanup is offered again.
Upgrade the server and external runners together to use cleanup acknowledgements and file deletions.

Boards with `repository: none` skip Git, branches and worktrees altogether: each card works in an
isolated `workspace/` directory under the card folder and exchanges files directly through the
server. Reports carry file removals as well as writes. On a separate runner, a changed work
file larger than 8 MiB fails the step. Oversized logs stay on the worker. Each external assignment
uses the standing decisions that the server sent for that step. If a card later hands off from
a `repository: none` board to a Git board, it pauses and asks for a repository.

## Factory configuration

Each Step document names its agents and routes their outcomes. An agent's skill
can include a script and instructions for running it with the selected CLI.
For example, the packaged pull-request step uses the `workflow/pr-create` skill.
Add the skill to the step in **Settings › Boards**. Install any executable its
script needs on the machine that runs the agent.

See the [workspace authoring guide](workspace.md#workspaces-own-the-boards) for
the YAML format, template imports and local editing.

Changes uses a saved diff with exact commit IDs and a Git comparison or PR link.
Reports starts with summary.md, rebuilt from the latest result per step and member.
Historical visit reports and the current summary travel with the next assignment.

## Not built yet

- The page has no control for handing a card to the team, and no view of the runners.
- A log file over 8 MB stays on the runner's machine.
- No login, no key per runner, no container per card: see the
  [shared-server spec](spec-delad-server.html).
