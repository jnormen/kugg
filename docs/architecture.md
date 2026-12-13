# Kugg's architecture

How Kugg's parts fit together: what each part is, what it says to the others and in which
protocol, and what happens to a card from the moment it is started until it is done. Each section
says whether it describes what is **built** or what is **planned**.

Build and run Kugg from the folder containing `Kugg.slnx`. See [running Kugg directly](#start-kugg-from-source) and the [repository boundary](#standalone-repository).

## Factory contract

The engine knows the execution protocol, not the example board's strategy. YAML,
models, instructions, skills, triggers, outcomes and routes
choose the work. Step and agent names have no execution semantics. A factory can
combine or omit the example's work and have no PR workflow. A member's assigned skill can carry scripts and describe when to run them. The [architecture contract](../AGENTS.md)
and regression tests apply to every orchestration change.

## Standalone agents (built)

The dashboard host owns the [standalone agent scheduler](workspace.md#standalone-agents).
The scheduler reads local Agent documents and records the next occurrence under the workspace
write lock before dispatch. It binds an enabled schedule to the saved YAML and Markdown revision.
A manual or scheduled run has one process owner and a separate run ID. An interrupted run
remains in history and a later occurrence starts fresh.

For prompt tasks the dashboard materializes one immutable, repository-free step. Local runs use
the existing step runner. Remote runs use the team queue and its lease protocol. SkillOpt Sleep
is a separate, optional local tool with a fixed invocation and a disposable copy of a skill body.
It returns a report for manual review. Neither execution path adds a board to the workspace.

## The parts

| Part | What it is | What it does | What it never does |
| --- | --- | --- | --- |
| **Server** | The program `Kugg.Server` | Keeps the cards and their history, chooses every step from the board's routes, serves the dashboard page and answers MCP | Runs an agent or touches the code, when it hands its work to workers |
| **Worker** | The program `Kugg.Runner`, with no AI in it | Takes one step from the server, runs the step's members in the assigned worktree or repository-free card directory and reports the result | Decides what comes next |
| **Agent** | `claude`, `codex` or `copilot`, started without a window for one step | Does whatever the configured instructions request | Lives longer than its step |
| **Your CLI session** | The agent CLI you chat in, with the `/factory` skill | Starts cards, shows a card's question and sends your answer, over MCP | Does a card's work |
| **Dashboard** | A web page the server serves | Shows the selected workspace’s boards, cards, logs, changes and signals. Creates cards and sends answers | Owns the durable state of a card |

```mermaid
flowchart LR
    subgraph you["Your machine"]
        session["Your CLI session<br/>/factory skill"]
        browser["Browser<br/>dashboard page"]
        worker["Worker<br/>Kugg.Runner"]
        agent["Agent CLI without a window<br/>claude, codex or copilot"]
        repo[("Your checkout<br/>and the card's worktree")]
    end
    subgraph host["Where the server runs: your machine, a container or another server"]
        server["Server<br/>Kugg.Server"]
        store[("Kugg folder<br/>boards, cards, versions")]
    end
    session -- "MCP: start, read, answer" --> server
    browser -- "HTTP: page and its API" --> server
    worker -- "HTTP: take a step, pulse, report" --> server
    server --- store
    worker -- "starts agent processes for members" --> agent
    agent -- "reads and writes files" --> repo
    worker -- "git: worktree, commit" --> repo
```

Every arrow starts at the part that opens the connection. Nothing connects *to* your machine: the
session, the browser and the worker all call the server. That is why the server can stand on
another machine without any port being opened on yours.

## Two ways to run it

**Built.** Kugg always runs through one unified server + runner queue engine (`RunnerQueue` + `RemoteRunner`). One switch on the server decides whether an in-process runner is started automatically:

```mermaid
flowchart TB
    subgraph one["Native foreground server (kugg serve)"]
        s1["Kugg.Server<br/>keeps the cards and runs an in-process OwnRunner"]
        a1["Agent CLI"]
        s1 -- "take, pulse, report" --> s1
        s1 -- "starts" --> a1
    end
    subgraph two["Local CLI default and remote servers (--runners)"]
        s2["Kugg.Server --runners<br/>keeps the cards, runs nothing"]
        w2["Kugg.Runner<br/>runs the steps"]
        a2["Agent CLI"]
        w2 -- "take, pulse, report" --> s2
        w2 -- "starts" --> a2
    end
```

| | Native foreground | Container with separate workers |
| --- | --- | --- |
| Start | `Kugg.Server` | `Kugg.Server --runners` and `Kugg.Runner --server <address>` |
| In-process `OwnRunner` enabled | Yes (external runners can still connect) | No (`--own-runner` re-enables it for local testing) |
| The server needs the repository and the agent CLIs | Only for its in-process runner | No |
| The server can run in a container or on another machine | No | Yes |

A board can also set `repository: none` (or uncheck *Uses a Git repository* in the Board Editor) for analysis, discovery, or operations workflows that need no Git repository or worktree. Those cards execute in an isolated per-card workspace folder and exchange their files directly through the server.

## Who talks to whom, and how

**Built**, except the rows marked planned.

| From | To | Protocol | What goes over it |
| --- | --- | --- | --- |
| Your CLI session | Server | MCP over Streamable HTTP (`POST /mcp`, stateless) or via the `kugg mcp` stdio bridge (auto-starts the local server and forwards SSE notifications in real time) | `list_boards`, `list_cards`, `get_card`, `get_step`, `create_card`, `take_over_card`, `wait_card` (with live `notifications/progress`), `answer_card`, `resume_card`, `stop_card` |
| `kugg run` / `kugg watch` / scripts | Server | Optional plain HTTP streaming request, `GET /api/card/wait?stream=1` | Streams live stage, tool and step progress lines at 0 tokens until the card asks something or ends |
| Browser | Server | HTTP for the page, snapshots and commands. SignalR at `/live/boards` announces saved changes | Boards, cards, files, diffs; start a card, answer, stop |
| Worker | Server | HTTP `POST /api/runner/take`, held open up to 30 seconds | The next step, with the card, its files and the board's version |
| Worker | Server | HTTP `POST /api/runner/pulse`, every 5 seconds | Keeps the lease, carries the card's progress; the answer says when to stop |
| Worker | Server | HTTP `POST /api/runner/prepare`, then `/report` | Save the result and publication requirement before push; confirm the accepted source after push or recovery |
| Worker | Server | HTTP `POST /api/runner/cleanup` (signaled by `X-Kugg-Cleanups: 1` on `/take`) | Clean up a finished or cancelled card's worktree and remote branch (`workspace/...`, preserving open PRs) |
| Worker | Agent CLI | A process started without a window: `claude -p`, `codex exec`, `copilot -p` | The prompt names a file to read and a report file to write |
| Server | Aspire | OpenTelemetry (OTLP), when Aspire runs the server | A trace per card run, a span per step, per agent run and per tool, metrics |
| Worker | OTLP endpoint | OpenTelemetry (OTLP), when `OTEL_EXPORTER_OTLP_ENDPOINT` is set | Its step, agent and tool spans, in the trace of the server's step, and the same metrics |
| Server | Browser | SignalR at `/live/boards` | Saved revision notifications; the browser reads the snapshot after changes/reconnection |
| Worker | Git remote | Git fetch/push | Exact accepted source, prepared candidate and card branch publication |
| Selected Azure Repos tools | Azure Repos | Azure CLI / Git REST API | Create/update/check/complete a PR under the repository policies |

The local dashboard connects to SignalR and then reads a complete snapshot from `GET /api/boards`.
While SignalR reconnects, the header announces the interruption and retains the time of the last successful refresh. After a reconnect it repeats that read. A change during a read schedules one more read. A single
file watcher per store observes writes from the server and other local processes. Bursts produce
one revision notification for the connected dashboards. Requests for the same revision share a
serialized snapshot up to 4 MiB. The notification contains only the revision. The runner continues
to take work and report results over HTTP. The shared deployment's access controls and durable
database outbox remain in the roadmap.

An agent CLI starts, reads, follows or answers a card through Kugg's stateless MCP endpoint.
The runner executes its steps independently. `/factory` follows live progress, step summaries and
questions directly over MCP `wait_card` (with optional HTTP streaming at `GET /api/card/wait?stream=1`
for `kugg run` and scripts), and a connected dashboard receives revision notifications over SignalR. [Kugg over MCP](mcp.md)

### Workspace selection and board identity

**Built.** The dashboard root lists workspaces from `GET /api/workspaces` and summarises the jobs on their boards. Following a workspace link loads a document scoped by `?workspace=<id>`. The fragment selects the view, such as `#view-jobs`, `#view-boards` or `#view-workspaces` (Settings overview). This lets two tabs follow different workspaces. The guide opened from that document carries the same selection in `scope`.

| Identity | Example | Where it is used |
| --- | --- | --- |
| Workspace ID | `support` | Dashboard URL and the snapshot’s `teamId` |
| Board key within the workspace | `triage` | Board picker and the snapshot’s `workspaceId` |
| Full board ID | `support/triage` | Snapshot `id`, MCP `board` and the `workspace` field of `POST /api/workspace/run` |

The browser filters the board snapshot by `teamId` before rendering workspace views. Two boards with the same key can therefore have separate job lists, triggers and repository choices. The selection is a navigation preference. **The API still returns a server-wide snapshot.** MCP clients have their own scope. For example, `get_insights` without a board aggregates across the server. Shared deployment needs server-side identity and access checks on reads, commands and live updates.

### Job sources, connections and entry columns

| Responsibility | Definition | Lifetime |
| --- | --- | --- |
| Project access | A workspace `kind: Connection` identifies a provider and project. | Independent of board publication. Credentials are supplied per read. |
| Manual start | `dashboard` and `mcp` are fixed sources. Each board can receive each one in one column. | Always listed, including in a workspace with no connections. |
| Issue selection | A workspace `kind: Trigger` references a connection ID, interval and optional filters. | Saved independently. Currently preview only. |
| Entry point | A Column lists built-in source names and links such as `- trigger: pos-bugs`. | A draft changes links. Publication applies them. |
| Git checkout | The job supplies a repository when the receiving board requires Git. | No repository is selected by a trigger. |

The sidebar and column use the same [trigger editor](workspace.md#manage-workspace-triggers). Creating from a column saves the workspace resource first and adds its ID to the local board draft. Discarding a draft leaves the resource intact. The UI distinguishes built-ins from custom IDs, even when the names coincide. **Used by** compares published and pending columns.

`ConnectionStore` checks resource revisions before editing shared files. Deletion checks both published and draft links. `BoardDraft.Publish` rechecks the receiving column across boards under the workspace lock. Workspace import also checks uniqueness before installing staged boards. A snapshot carries the trigger reference. Connections, authentication and matching stay outside the step runner. Older inline rules remain readable. Obsolete repository hints survive edits on disk and do not enter new trigger definitions or determine routing.

`ConnectionsApi` exposes same-origin workspace operations. Test access and preview are loopback-only reads with an in-process runner. Authenticated requests use fixed provider hosts over HTTPS without redirects and return matching IDs. The optional Jira lookup requests the tenant information endpoint without credentials. A preview never starts a card. Automatic polling, inbound webhooks and scheduled board starts remain planned. Standalone agent schedules are separate.

In **Jobs**, the chosen board’s `dashboard` trigger determines the entry column. The form creates a card that waits for CLI takeover. Its automatic checkpoint preference is scoped to the current submission and cleared on success or a destination board change. Responding from Jobs uses the same conversation and action checks as responding on the board. `take_over_card` continues it in place. Starting from `/factory` or `kugg run` instead calls `create_card` and enters through `mcp`. The workspace is the parent of the board, never an additional trigger.

## A card from start to end

**Built.** The server hands its steps to a worker.

```mermaid
sequenceDiagram
    actor You
    participant CLI as Your CLI session
    participant Server
    participant Worker
    participant Agent as Agent CLI
    participant Git as Git remote
    You->>CLI: /factory add a filter to the order list
    CLI->>Server: MCP create_card(board, request, cli, repo)
    Server-->>CLI: card 012, status working, dashboard address
    CLI->>Server: MCP wait_card(board, card)
    Note over Server: enters the board's first step and puts it in the queue
    loop every step, by the board's routes
        Worker->>Server: POST /api/runner/take
        Server-->>Worker: step, lease, card, files, board version
        Worker->>Agent: start in the card's worktree
        loop while the step runs
            Worker->>Server: POST /api/runner/pulse (card so far)
            Server-->>Worker: stop: false
            Server--)CLI: notifications/progress (live stage & tool activity)
        end
        Agent-->>Worker: report file and outcome
        Note over Worker: executes only the members selected by YAML
        opt worktree source needs publication
            Worker->>Server: POST /api/runner/prepare (result, candidate, publication required)
            Server-->>Worker: result durably prepared
            Worker->>Git: publish the prepared source with expected-head check
        end
        Worker->>Server: POST /api/runner/report (confirm result and source)
        Note over Server: follows the route for the outcome, queues the next step
    end
    Server-->>CLI: wait_card returns status=done with step summaries
    CLI-->>You: how the card ended
```

## A question, answered from either side

**Built.** A card that needs its owner waits on the server. No agent and no worker is busy while it
waits, whether that takes a minute or a week.

```mermaid
sequenceDiagram
    actor You
    participant CLI as Your CLI session
    participant Page as Dashboard page
    participant Server
    participant Worker
    Worker->>Server: report: outcome ASK and the question
    Note over Server: the card is in Needs you. Nothing runs.
    Server-->>CLI: wait_card returns status=waiting with the question
    Server-->>Page: the card shows the question
    alt you answer in the CLI
        You->>CLI: the answer
        CLI->>Server: MCP answer_card(card, answer, visit)
    else you answer on the page
        You->>Page: the answer
        Page->>Server: POST /api/workspace/answer
    end
    Note over Server: the first answer counts. A later one for the same visit is refused.
    Note over Server: the step goes back in the queue, with the question and the answer
    Worker->>Server: POST /api/runner/take
    Server-->>Worker: the step again: a new agent reads the answer
```

## The lease on a step

**Built.** A worker holds a step for ten minutes at a time and renews it with each pulse.

```mermaid
stateDiagram-v2
    [*] --> Waiting: the server queues the step
    Waiting --> Held: a worker that may take it asks for work
    Held --> Held: pulse within ten minutes
    Held --> Done: report on the lease it holds
    Held --> Waiting: no pulse in time (attempt + 1)
    Held --> Stopped: the owner stops the card
    Waiting --> Failed: three workers in a row lost it
    Done --> [*]
    Stopped --> [*]
    Failed --> [*]
```

| Case | What happens |
| --- | --- |
| A report or pulse on a lease that ran out | Refused: another worker may have the step now |
| The same report sent twice | Accepted twice |
| The server restarts while a worker has the step | The step is written on its card. The new server offers it under the same ID, and the worker's lease still holds |
| The owner stops the card | The next pulse answers `stop: true`, and the worker ends the agent |

## Which worker takes a card

**Built.** Asked every time a step is handed out.

```mermaid
flowchart TD
    q0{"Does the worker have<br/>the card's agent CLI<br/>and repository?"}
    q1{"Was the card handed<br/>to the team?"}
    q2{"Is it a team's worker?<br/>Kugg.Runner --team"}
    q3{"Does one of the worker's checkouts<br/>commit under the name<br/>that started the card?"}
    q0 -- no --> no0["No"]
    q0 -- yes --> q1
    q1 -- yes --> q2
    q2 -- yes --> yes1["Takes it"]
    q2 -- no --> no1["No"]
    q1 -- no --> q3
    q3 -- yes --> yes2["Takes it"]
    q3 -- no --> no2["No"]
```

The names are what `git config user.name` says, not a login. The rule sorts work between people
who trust each other until there is a login.

## What is kept where

**Built.**

| What | Where | Who writes it |
| --- | --- | --- |
| Workspace and board definitions | YAML documents identified by `kind`. Global definitions live in `workspaces/<id>/`. A registered checkout stores local definitions in `.kugg/workspaces/<id>/`. Its path is recorded in `workspaces/<id>/.repository` on the server. | Workspaces → Settings → Overview, the board editor, or a text editor |
| Cards and their state | `cards/<board-hash>/board.json` | The server |
| A card's files: request, reports, questions, answers, logs | `cards/<board-hash>/jobs/<card>/` | The server; a worker's step files arrive in its report |
| The version of a board a card runs on | `cards/<board-hash>/versions/<hash>/` | The server, when a card starts |
| A card's worktree and branch | `wt/<hash>/` in the Kugg folder, branch `workspace/<board>/<card>` | The worker, on its own machine |

### From workspace YAML to a running card

| When | Component and data flow |
| --- | --- |
| Server startup | `FirstStart.Prepare` ensures `demo-workspace` exists, then calls `Refresh` for each workspace. Independent workspaces only load their own documents. The server image supplies the packaged templates. A new copy is independent by default. Saving a template selection and refreshing an inherited workspace use the same staged installation in `WorkspaceTemplates`. For inherited boards, Kugg compares packaged content hashes with the manifest’s `inheritedBoards` entries and stages changed definitions alongside unchanged local documents before publishing. An invalid workspace has a load error in Settings and other workspaces can load. |
| Load or refresh | The loader separates Workspace, Connection and Trigger documents and groups remaining top-level `.yaml` and `.yml` documents by board. It resolves column and step IDs, loads the staged board and publishes the execution files under `.boards/`. A refresh also replaces workspace skills and preserves board memory. `WorkspaceFiles.Publish` restores the previous files when an operation throws during publication. |
| Edit | `WorkspacesApi` passes mode changes and one-time imports to `WorkspaceSetup`. An import checks for conflicts before publication. Saving a mode change selects the source for next startup. `BoardDraft` validates board edits and publishes them back to the authored documents. |
| Start or resume a card | The card records its board version. The runner receives that version with its lease. Changes to template definitions or assigned skills apply to future cards. Board memory and the board's `config.md` are live inputs. A handoff selects a version on the receiving board. |

The board hash comes from the full board path. Identically named boards in different workspaces have separate histories. Moving a repo workspace to a different checkout path changes the hash. Reopening it at the original path restores access to the original history. The version hash identifies the captured definition. A startup refresh operates inside the workspace folder. Card state, versions, reports and logs live under the separate `cards/` root.

A worker sends a bounded `changes.json` with the exact source range and a stable
Git/PR link. The server serves it without a checkout. `summary.md` is rebuilt from
the latest result per step/member, while visit reports remain as evidence. These
artifacts travel with subsequent assignments. A prepared report records whether
publication is still required; completed member receipts do not skip that recovery.
A declared waiting outcome saves the confirmed source and retry deadline before
releasing the worker. The worker reports the outcome and the server applies the configured route.

The Kugg folder is `KUGG_FACTORY_HOME` when that is set, else the user's application data
folder. A worker in a folder of its own gets the card's files with each step and keeps a copy
there; a worker that shares the server's folder (one machine) writes them in place.

## Logs, health and telemetry

**Built.**

| What | Where | What it says |
| --- | --- | --- |
| The server's log | Its console (`docker logs kugg`), warnings and errors only, one line each | A card that failed, a card's run that crashed, a request answered with 500, a lease that ran out, a step every runner left, a report or pulse the server refused. The answer to such a request says only that it failed: why is in the log |
| The worker's log | Its console, or the file `--log` names; over OTLP too when the worker exports | Each step it took, reported or failed, a lease it lost, a server that is away |
| `GET /alive` | The server | The process answers |
| `GET /health` | The server | The process answers and Kugg's folder can be written |
| The container's health | `docker ps`, `podman healthcheck run kugg` | The same as `/health`, asked from inside by `Kugg.Server probe`: the image has no curl |
| Traces | OTLP, from the server and from each worker | `card run` per run of a card, `step <name>` per step, `invoke_agent <agent>` per agent run with an event per attempt, `execute_tool <tool>` per tool. A worker's `run step <name>` and what it starts are in the trace of the step the server handed it |
| Metrics | OTLP, meter `Kugg` | `kugg.card.runs`, `kugg.step.duration`, `kugg.agent.duration`, `kugg.agent.cost`, `kugg.agent.tokens`, `kugg.tool.duration`, and for the queue `kugg.runner.steps.waiting`, `kugg.runner.steps.leased`, `kugg.runner.step.wait`, `kugg.runner.leases.lost`, `kugg.runner.steps.abandoned` |

Server and worker export only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set: Aspire sets it for the
server it runs, and a worker started by hand gets it from its environment
(`OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317 kugg-runner …`). Without it nothing is sent.

## Start Kugg from source

**Built.** From the repository root, with the .NET SDK and Git, and at least one of `claude`,
`codex` and `copilot` installed and signed in.

1. Start the server, in the repository your cards work in:

       dotnet run --project src/Kugg.Server -c Release -- --runners

   It prints its address, `http://localhost:5171/` unless `--port` says otherwise. Without
   `--runners` it runs the steps itself and step 2 is not needed.

2. Start a worker for it:

       dotnet run --project src/Kugg.Runner -c Release -- --server http://localhost:5171 --repo /path/to/your/checkout

   Or let the server be its own worker and skip this step: add `--own-runner` in step 1.

3. Connect your agent CLI to the server, once:

   | CLI | Command |
   | --- | --- |
   | Claude Code | `claude mcp add --transport http --scope user kugg http://127.0.0.1:5171/mcp` |
   | Codex | Under `[mcp_servers.kugg]` in `~/.codex/config.toml`: `url = "http://127.0.0.1:5171/mcp"` |
   | GitHub Copilot CLI | `/mcp add` in a session, type HTTP, URL `http://127.0.0.1:5171/mcp` |

4. The bundled [`/factory` launcher](../src/Kugg.Core/Boards/Chat/factory/SKILL.md) can be installed with `kugg init` or placed in your agent CLI’s project skill directory.

5. Open `http://localhost:5171`, select a workspace, create a card in **Jobs** and use **Copy CLI command**, or write `/factory <what you want>` in your CLI.

### With the standalone Kugg CLI (`Kugg.Cli`)

**Built.** `Kugg.Cli` installs the `kugg` tool. Local auto-start needs a running Docker or Podman engine.

| Command | What it does |
| --- | --- |
| `kugg` | Draws the Kugg banner and version, checks GitHub Releases for updates on interactive global launches, auto-installs `/factory` + `kugg mcp` on first run, and opens the interactive `↓` command menu |
| `kugg run "<task>"` | Starts a card and streams live progress at 0 tokens with inline Q&A |
| `kugg dashboard` | Opens Workspaces in the browser, starting the local server first if needed |
| `kugg update` | Checks for and installs a newer `Kugg.Cli` version from [GitHub Releases or the configured source](../README.md#updates) |
| `kugg connect <url \| local>` | Switches the CLI and every MCP client between a shared Kugg server and local auto-start |

### Update sources

The global CLI checks GitHub Releases on interactive startup. The release manifest identifies the version and SHA-256 digest. The installer downloads that version from its tag and verifies the digest before updating. For a one-time check use `kugg update --check --source github`.

Set `KUGG_NUGET_FEED` to `off` to disable automatic checks, to an absolute directory for offline packages or to an HTTPS NuGet v3 index with anonymous read access and a package base address. A command-line `--source` overrides this setting. The official GitHub Pages index uses registration metadata pointing to versioned packages in Releases. Kugg uses the matching GitHub manifest for its own updates.

### Start scripts

`./start.sh` and `./start.ps1` invoke `Kugg.Cli` from source. With no arguments they run `kugg start`. Use `dashboard` to open Workspaces and `down` to stop the local server. Run `aspire run` from the same directory for the AppHost and telemetry dashboard.

### The server in a container

**Built.** The image holds the server only: no Git, no agent CLI. It runs on Ubuntu as a user
without root, hands every step to a worker, and keeps its data in `/data`.

The release workflow builds and starts the server on Linux AMD64 and ARM64, checks the
version, runner mode and health, then publishes those images under one version tag on GHCR.
Use the exact tag from the release. For a release that includes a matching image, run

    docker run -d --name kugg -p 127.0.0.1:5171:5171 -v kugg-data:/data "ghcr.io/jnormen/kugg-server:$(kugg --version)"

The package owner must check [GHCR visibility](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry)
after first publication. Test an anonymous pull before offering public installs.
**Local auto-start.** `kugg dashboard`, `kugg start` and the auto-starting local clients use a server
container and a detached host runner. The CLI tries Docker then Podman and remembers the chosen
engine in `serve-<port>.engine` under the factory home. Keep using that engine and its local context
to reach the same volume. The global tool pulls the matching version if absent. A CLI built in
this checkout builds a development image from the solution root. Neither path mounts your Git
checkouts or credentials. An explicit `--server <url>` or `kugg connect <url>` is connect-only
for dashboard and MCP, including a loopback tunnel.

**Storage.** A named volume per factory home and port holds `/data`. The CLI prints its name.
`kugg down` stops the managed container, its runner exits and the volume remains. On a version
change the CLI prepares the new image before stopping the previous managed server.
Existing native workspaces and manually created volumes stay separate. There is no automatic
migration. For the previous native data, run `kugg serve --port 5181` and open
`kugg dashboard --server http://127.0.0.1:5181`. Stop that foreground process with Ctrl+C.
Use this mode for features requiring host-local access, including credential tests and local skill scans.
The container has no login. Keep its port on the trusted machine.

**Worker lifetime.** The server receives a new session ID at launch. The worker checks it on
poll responses and exits when the server disappears or changes. This guards against accidental
port reuse. Shared installations still require authentication and authorization.
Select the header version to check the running server and whether it requires external runners.

To build from source instead, run

    docker build -t kugg-server .
    docker run -d --name kugg -p 127.0.0.1:5171:5171 -v kugg-data:/data kugg-server

`podman` takes the same arguments. The image has a health check, which Docker keeps. Podman builds
an image without one unless it is told `--format docker`; give its container the check instead:
`--health-cmd "dotnet Kugg.Server.dll probe"`. Then start a worker on the machine that has the repository and
the agent CLIs (step 2 above) and connect your CLI (step 3). The server needs no checkout: the
card carries its repository's address, and the worker has the code.

Publish the port on `127.0.0.1` only. The server has no login yet, so anyone who reaches the port
can start cards. To use another port, run the server on the same one inside the container
(`-p 127.0.0.1:5180:5180 … kugg-server --runners --any-address --port 5180 --repo /data`): it
answers only to the address it is opened by. Its health check then needs the port too:
`--health-cmd "dotnet Kugg.Server.dll probe --port 5180"`.

The checks tool needs a secret scanner on the worker's machine (Trivy or gitleaks). Without one it
skips the secrets scan and the approver escalates every card.

## Where it is going

### Standalone repository

The Kugg solution, test runner configuration, AppHost, Docker context and source packages share a single root. The CLI, server and worker use the same skills embedded by Kugg.Core. The tests locate `Kugg.slnx` and compare packaged skill files with the Kugg sources. No parent checkout, company plugin or organization-specific feed is required.

The [GitHub Actions workflow](../.github/workflows/build.yml) runs in [jnormen/kugg](https://github.com/jnormen/kugg). It tests the solution, packs both tools and checks installation from those packages before uploading the build artifact. The release job publishes the tested packages from the main branch. The feed job then publishes the latest NuGet registration metadata to GitHub Pages. The [release checklist](spec-delad-server.html#flytt) covers testing a fresh clone and upgrading the installed tool.

### Deployment modes under consideration

The [target architecture](spec-delad-server.html#mal) keeps the workspace, board and card model across both modes. These are proposals for the same product. The current server uses files and has no login.

| Mode | Access | Development setup with Aspire |
| --- | --- | --- |
| Local, single user | Only reachable over loopback on a trusted machine. Allow use without sign-in. Keep host and origin checks. | Start the server with file storage. No database or identity provider required. |
| Protected, local or shared | Require authentication and server-side authorization for users and runners. Refuse shared startup if authentication is disabled or misconfigured. | Try PostgreSQL through Entity Framework Core (EF Core) with Npgsql. Evaluate Keycloak as an OpenID Connect (OIDC) provider. |

Keep provider configuration separate from permissions. Kugg decides who can read or change each workspace and board. Use separate, revocable runner credentials. Verify the browser, CLI, MCP and SignalR against the same permissions. Test local startup with both external services absent and protected startup with an unavailable identity provider. It must never fall back to anonymous access.

The diagram shows the protected deployment proposal. See the [delivery plan](spec-delad-server.html#kvar) for acceptance checks.

```mermaid
flowchart TD
    ui["Dashboard"] <-->|HTTP and SignalR| srv
    cli["Kugg CLI and MCP clients"] <-->|MCP and HTTP| srv
    runner["Personal or team runner"] <-->|Assignments and reports| srv
    srv["Protected Kugg server<br/>Workspace permissions<br/>Boards, cards and queue"]
    srv --- idp["OIDC provider<br/>Keycloak candidate"]
    srv --- db["EF Core and Npgsql<br/>PostgreSQL"]
    srv --- files["Artifact storage<br/>Reports, logs and diffs"]
```

| Status | Capability | Evidence or next check |
| --- | --- | --- |
| Built | Configurable boards, frozen card versions, runner queue, local file storage and SignalR | Test the same board key in two workspaces and reconnect a dashboard after an update. |
| Built | Standalone `Kugg.Cli`, MCP bridge, `wait_card`, local server and external workers | The CLI runs and follows cards. Board creation and editing use the dashboard or YAML. |
| Verified on GitHub Actions | CLI and worker packages | [Install from GitHub Releases](../README.md#installation). The main branch publishes the tested packages and CLI checksum manifest. |
| Release workflow configured | Server image | Verify both platforms in GHCR and an anonymous pull after first publication. |
| Shared deployment | User and runner identities, server-side workspace and board permissions | Verify access for two users and two workspaces, including direct API, MCP, files and SignalR requests. |
| Proposed shared storage | PostgreSQL through EF Core, transactional notification outbox and artifact storage | Import a file-backed factory, resume a waiting card, recover a lease after restart and restore a backup. |
| Later | Hosted workers, issue intake and repository discovery | Decide the first external provider and execution environment separately. |
