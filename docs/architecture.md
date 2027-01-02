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

Agent CLI calls, SkillOpt, SkillSpector and scheduled observers use the same filter for inherited provider credentials, Kugg token and session settings, identity client secrets, connection strings and OTLP exporter settings. The filter also runs for the installer and version probes of these two Python tools. An approved observer still receives its observation key. Tools retain access to other host settings, signed-in accounts, files and network resources. Use trusted runners.

The packaged Python helpers apply a second filter when launching local Git queries and review tools. Local Git receives directory settings with prompts and lazy fetching disabled. Each remote query receives only the selected CLI’s authentication settings and shared platform, proxy and certificate settings. This limits inherited variables. A process can still read files available to its operating system account.

### Scheduled observations (built)

A primary skill can declare an optional [observer](workspace.md#scheduled-observations).
Local and remote step runners use the same member, visit and receipt protocol. A worker
must separately approve the exact script. Its only possible result is to repeat an
already selected delayed self-loop for a single read-only member. A changed or
unavailable signal requires the normal agent. The board owns routing and delay.
The host runs the approved copy. Enabling this feature requires trust in the
worker environment, credentials, scripts and assignments.

### Isolated runners and sandboxes (planned)

Keep the execution boundary at the runner. A local process, container or disposable
sandbox should receive the same versioned assignment with a pinned source revision,
relative artifact names, inputs and a lease. A local server can use this boundary too.
Read-only instructions and cleanup of a worktree provide no OS isolation today.

- Match required isolation and tools against worker capabilities before dispatch.
  Leave the job pending with a reason when no eligible worker exists. Never silently
  run a sandbox-required job on the host. Board metadata cannot grant host permissions.
- Mount inputs and skills read-only. Allocate a private checkout and scratch space
  per attempt. Limit CPU, memory, processes, time and output. Deny network by default.
  Keep host credentials, home directories and container sockets outside the sandbox.
- Broker explicitly permitted external reads and writes with scoped credentials.
  Run approved host helpers only behind that same permission boundary. Treat project
  code, reports and downloaded scripts as untrusted. Export only validated artifacts.
- On cancellation, timeout or lease loss, terminate descendants and discard the
  sandbox. Retain the audit trail and verify source, lease and receipt before accepting
  results. Exercise restart and duplicate delivery on arbitrary boards.

See the [sandbox verification plan](spec-delad-server.html#sandbox).

## Standalone agents (built)

The dashboard host owns the [standalone agent scheduler](workspace.md#standalone-agents).
The scheduler reads local Agent documents and records the next occurrence under the workspace
write lock before dispatch. It binds an enabled schedule to the saved YAML and Markdown revision.
A manual or scheduled run has one process owner and a separate run ID. An interrupted run
remains in history and a later occurrence starts fresh.

For prompt tasks the dashboard materializes one immutable, repository-free step. Local runs use
the existing step runner. Personal and team runs use the queue and lease protocol. Kugg builds skill proposals from matching closed cards and evaluations.
Only a manual apply changes the workspace copy. SkillOpt Sleep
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
    subgraph host["Server host"]
        server["Server<br/>Kugg.Server"]
        store[("Kugg folder<br/>boards, cards, versions")]
    end
    session -- "MCP: start, read, answer" --> server
    browser -- "HTTP: page and its API" --> server
    worker -- "HTTP: take a step, pulse, report" --> server
    server --- store
    worker -- "starts agent processes for members" --> agent
    agent -- "reads and writes files" --> repo
    worker -- "Git worktree" --> repo
    worker -- "fetch and publish" --> origin[("Git remote")]
    worker -. "optional encrypted draft" .-> server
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

The workspace lists repositories and the card carries the selected identity and base branch. Each enabled step has a `repository` mode that defaults to `required`. The server decides from the saved version before granting a lease.

```mermaid
flowchart LR
    mode{"Step repository"}
    mode -->|none| folder["Card folder"]
    mode -->|optional| known{"Card has a repository?"}
    known -->|No| folder
    known -->|Yes| git["Matching checkout and worktree"]
    mode -->|required| need{"Card has a repository?"}
    need -->|Yes| git
    need -->|No| ask["Wait for owner"]
    ask -->|Attach to card| git
```

## Who talks to whom, and how

**Built**, except the rows marked planned.

| From | To | Protocol | What goes over it |
| --- | --- | --- | --- |
| Your CLI session | Server | MCP over Streamable HTTP (`POST /mcp`, stateless) or via the `kugg mcp` stdio bridge (auto-starts the local server and forwards SSE notifications in real time) | `list_boards`, `list_cards`, `get_card`, `get_step`, `create_card`, `take_over_card`, `wait_card` (with live `notifications/progress`), `answer_card`, `resume_card`, `stop_card` |
| `kugg run` / `kugg watch` / scripts | Server | Optional plain HTTP streaming request, `GET /api/card/wait?stream=1` | Streams live stage, tool and step progress lines at 0 tokens until the card asks something or ends |
| Browser | Server | HTTP for the page, snapshots and commands. SignalR at `/live/boards` announces saved changes | Boards, cards, files, diffs; start a card, answer, stop |
| Worker | Server | HTTP `POST /api/runner/take` with `protocolVersion: 1`, held open up to 30 seconds. A mismatch returns 409 before presence, reservation or lease | The next step, with the card, its files and the board's version |
| Worker | Server | HTTP `POST /api/runner/pulse`, every 5 seconds | Keeps the lease, carries the card's progress; the answer says when to stop |
| Worker | Server | HTTP `POST /api/runner/prepare`, then `/report` | Save the result and publication requirement before push; confirm the accepted source after push or recovery |
| Worker | Server | HTTP `POST /api/runner/cleanup` (signaled by `X-Kugg-Cleanups: 1` on `/take`) | Clean up a finished or cancelled card's worktree and remote branch (`workspace/...`, preserving open PRs) |
| Worker | Agent CLI | A process started without a window: `claude -p`, `codex exec`, `copilot -p` | The prompt names a file to read and a report file to write |
| Kugg.Server | OTLP endpoint | OpenTelemetry, when configured by Aspire or the host | Card and step spans, queue and step metrics, server logs. An in-process worker also measures agents |
| Personal, standalone or team runner | OTLP endpoint | OpenTelemetry, when `OTEL_EXPORTER_OTLP_ENDPOINT` is set | Runner step and agent spans, agent duration, usage, cost and runner logs |
| Server | Browser | SignalR at `/live/boards` | Saved revision notifications; the browser reads the snapshot after changes/reconnection |
| Worker | Git remote | Git fetch/push | Exact accepted source, prepared candidate and card branch publication |
| Selected Azure Repos tools | Azure Repos | Azure CLI / Git REST API | Create/update/check/complete a PR under the repository policies |

The local dashboard connects to SignalR and then reads a snapshot of every live job from `GET /api/boards?archived=count`.
Archived jobs are only counted there. The page reads them from `GET /api/archived-jobs` when Insights, the **Archived** list or an open job needs them, and again when `archiveVersion` changes. Without `archived=count` the snapshot includes them, as the CLI expects. An archive file that cannot be read is left out of lists and totals and named once in the server log. `get_insights` counts such files as `unreadableArchivedCards`.
While SignalR reconnects, the header announces the interruption and retains the time of the last successful refresh. After a reconnect it repeats that read. A change during a read schedules one more read. A single
file watcher per store observes writes from the server and other local processes. Bursts produce
one revision notification for the connected dashboards. Requests for the same revision and
workspace set share a serialized snapshot. Up to 32 permission sets share a total 32 MiB cache.
Larger responses can be reused through weak references during transfer. Independent scopes
can build their snapshots concurrently. The notification contains only the revision. The runner
continues to take work and report results over HTTP. The [PostgreSQL pilot](#postgresql-pilot) also persists pending dashboard refreshes.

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

The browser filters the board snapshot by `teamId` for navigation. On a protected server the dashboard and MCP first resolve boards through the caller's authorized workspace IDs. This includes direct file reads, commands and aggregate queries such as `get_insights`. A cached snapshot is shared only for the same revision and workspace set. Live notifications carry a server-wide revision number. Clients fetch the authorized snapshot again, so a change elsewhere may wake a tab without exposing the changed cards.

### Job sources, connections and entry columns

| Responsibility | Definition | Lifetime |
| --- | --- | --- |
| Project access | A workspace `kind: Connection` identifies a provider and project. | Independent of board publication. A sign-in is kept outside the workspace. |
| Manual start | `dashboard` and `mcp` are fixed sources. Each board can receive each one in one column. | Always listed, including in a workspace with no connections. |
| Issue selection | A workspace `kind: Trigger` references a connection ID, interval and optional filters. | Saved independently. Checked while its column is published and its connection signed in. |
| Entry point | A Column lists built-in source names and links such as `- trigger: pos-bugs`. | A draft changes links. Publication applies them. |
| Git checkout | The job supplies a repository when the receiving step requires Git. | No repository is selected by a trigger. |

The sidebar and column use the same [trigger editor](workspace.md#manage-workspace-triggers). Creating from a column saves the workspace resource first and adds its ID to the local board draft. Discarding a draft leaves the resource intact. The UI distinguishes built-ins from custom IDs, even when the names coincide. **Used by** compares published and pending columns.

`ConnectionStore` checks resource revisions before editing shared files. Deletion checks both published and draft links. `BoardDraft.Publish` rechecks the receiving column across boards under the workspace lock. Workspace import also checks uniqueness before installing staged boards. A snapshot carries the trigger reference. Connections, authentication and matching stay outside the step runner. Older inline rules remain readable. Obsolete repository hints survive edits on disk and do not enter new trigger definitions or determine routing.

`ConnectionsApi` exposes same-origin workspace operations. Sign-in, test access and preview work only on the owner's computer: over loopback with an in-process runner, or in the container of `kugg dashboard`, whose pages are opened with its key. Authenticated requests use fixed provider hosts over HTTPS without redirects and return matching IDs. The optional Jira lookup requests the tenant information endpoint without credentials. A preview never starts a card. Inbound webhooks and scheduled board starts remain planned. Standalone agent schedules are separate.

In **Jobs**, the chosen board’s `dashboard` trigger determines the entry column. The form creates a card that waits for CLI takeover. Its automatic checkpoint preference is scoped to the current submission and cleared on success or a destination board change. Responding from Jobs uses the same conversation and action checks as responding on the board. `take_over_card` continues it in place. Starting from `/factory` or `kugg run` instead calls `create_card` and enters through `mcp`. The workspace is the parent of the board, never an additional trigger.

**Connecting another system.** Each kind of system is one class behind `IConnectionProvider` in
`Kugg.Core/Features/Connections`. It checks the connection's settings, signs in, finds tickets and
prepares a comment. `ConnectionProviders` lists those a connection can name. Triggers, boards and
cards do not know which system it is. A system with settings of its own adds them to
`ConnectionSpec` and the connection form.

The provider also names the ways to sign in and the fields each needs, and the page shows them.
`CredentialStore` keeps a sign-in encrypted under `credentials` in Kugg's home, tied to its connection and
site. The key lies beside it, as in n8n and Jenkins. That prevents accidental reading and does not protect
against a person who can read the whole folder. A shared server needs a secret store and has no sign-in yet.

Polling and webhooks are two ways to hear about the same event. `TriggerPolling` asks at each trigger's
interval. Webhooks are not built. One will only
say where to look: `FindAsync` with a reference reads that ticket again and returns it only while it
still matches the trigger. Everything ends in `IncomingWork`, where the same source and reference always
lead to the same card. The source's `Scope` is saved on cards and must never change.

## A card from start to end

**Built.** The server hands its steps to a worker. A card names its first repository in `repo` and any more in `otherRepositories`. The worker makes one worktree for each, all on the same branch name. Commits stay with that worker as `localWork` until a step whose skill declares `pushes: true`. The server looks for such a skill on the card's board and on every board it can be handed to. When none exists, each step with commits is pushed at once. Before every push the worker checks the outgoing commits for secret files and for files that `.gitignore` names on the default branch or on the job's base branch. The server has no Git sign-in, so **Settings › Overview** reads and saves `.gitignore` through a runner that has the repository. The change goes to a branch of its own. The engine, the schema and the loader know nothing about pull requests.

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
| An identical report retried on its original lease | Acknowledged again for twice the lease duration after acceptance, even after restart. A changed report is refused. |
| The server restarts while a worker has the step | The step is written on its card. The new server offers it under the same ID, and the worker's lease still holds |
| The owner stops the card | The next pulse answers `stop: true`, and the worker ends the agent |

The file store records a digest of the submitted report, including the lease, in the same atomic `board.json` update as the card, accepted commit and outcome. The outcome stays pending until the navigator saves the route and clears the assignment together. A restart in between consumes that outcome without offering the step to another worker. The server loads unexpired receipts before opening the listener. Runner requests wait until startup has restored the queue. On a local disk the replacement server acquires the exclusive card lock and rechecks the saved owner and assignment before releasing a stale navigator. A matching runner lease and its pending outcome survive this operation. A new lease closes unfinished attempts from the preceding lease. Subsequent acceptances prune expired receipts once their routes have been consumed.

Before acknowledging preparation the server checks the reported visit, file destinations and base64 content. Before applying a remote file delta the server saves the validated submission in `delivery-<assignment>.json` outside the card folder. A publication confirmation refers to the already prepared report. If the file writes are interrupted, the same assignment finishes them before routing. When storage remains unavailable during recovery, the queue keeps the staged files and retries on a subsequent worker poll after a ten-second delay, even after lease expiry. Once the board records acceptance, the receipt takes precedence over any leftover staging files. Shared workers already write to the card folder under their lease.

## Which worker takes a card

[ADR 0001](adr/0001-runner-concurrency.md) explains why workers have no default concurrency limit and how step and agent limits interact.

**Built.** Asked every time a step is handed out.

```mermaid
flowchart TD
    scope{"Local server or worker authorized<br/>for this workspace?"}
    scope -- no --> no0
    scope -- yes --> q0
    q0{"Does the worker have<br/>the card's agent CLI<br/>and any required checkout?"}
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

Local sessions use `git config user.name` to route work. A [protected server](#shared-access)
checks those names against claims issued to the worker.

## What is kept where

**Built.**

| What | Where | Who writes it |
| --- | --- | --- |
| Workspace and board definitions | YAML documents identified by `kind`. Global definitions live in `workspaces/<id>/`. A registered checkout stores local definitions in `.kugg/workspaces/<id>/`. Its path is recorded in `workspaces/<id>/.repository` on the server. | Workspaces → Settings → Overview, the board editor, or a text editor |
| Cards and their state | `cards/<board-hash>/board.json` locally or PostgreSQL in the pilot | The server |
| Live progress and lease contacts in file mode | `board.progress` and `board.contacts` beside `board.json` when present. Back up and restore these files together with the board while writes are stopped. | The server |
| A card's files: request, reports, questions, answers, logs | `cards/<board-hash>/jobs/<card>/` | The server; a worker's step files arrive in its report |
| The version of a board a card runs on | `cards/<board-hash>/versions/<hash>/` | The server, when a card starts |
| A card's worktree and branch | `wt/<hash>/` in the Kugg folder, branch `workspace/<board>/<card>` | The worker, on its own machine |

### PostgreSQL pilot

Use one server with external runners and a dedicated factory home. The default local setup still uses files. A PostgreSQL server stores cards, attempts, events, grants and delivery receipts through EF Core and Npgsql. The CLI and standalone worker need no database credentials. Workspace YAML, board versions, job files, staged deliveries, runner cleanup and recovery material still need the persistent volume.

For development set `Storage__Postgres=true` before `aspire start`. Aspire runs PostgreSQL with a persistent volume and starts Kugg on port 5180 with `--runners`. To use an existing empty database instead, configure the AppHost secret `ConnectionStrings:postgres`. The two profiles use separate local application data folders under `Kugg.Aspire`. Override the factory folder with an absolute `Storage__Home` path. Keep the same home and database together on restart.

For a standalone server supply the Npgsql connection string in `ConnectionStrings__kugg` through the server's secret configuration. Set `KUGG_FACTORY_HOME` to a new persistent folder and run `Kugg.Server --runners --repo <that-folder>`. Use the [shared access settings](#shared-access) for network access. The database role must be able to create the `kugg` schema and its tables when initializing the database. Use a dedicated database. Kugg checks the schema version and binds the home through its `.postgres` file. A missing connection, a mismatched database or an existing file-backed card store stops startup. Never remove this marker to change storage.

During initial setup PostgreSQL first commits a version-zero reservation. The home records the reservation and its own unique claim in a pending marker. Activation creates the card tables and records the winning claim in one transaction. Retry with the same home and database after a lost reply. Another empty database cannot adopt the claim. An older pending marker without a reservation can only be finalized against an already committed matching installation. If that proof is missing, check the original database and restore a matching backup before proceeding.

- `kugg.entries` addresses each card and receipt by workspace, original board, entry kind and ID. Attempts and the current grant live in the card payload. A pulse checks the committed grant and updates one card. Board membership changes still load a snapshot.
- Board-wide mutations exclude concurrent writers. Writers on distinct cards can proceed concurrently. Acceptance saves the card and receipt together after applying staged files. The next transaction consumes the pending outcome when the assignment changes. If a file write is interrupted, the original delivery journal remains available to recovery.
- `kugg.changes` stores a pending dashboard refresh in the same transaction. The hub acknowledges a specific revision after sending. If a read, broadcast or acknowledgement fails, the server logs a warning and checks pending revisions again after five seconds. Multiple commits can share a refresh. A retry or restart may repeat a refresh. This is separate from delivery receipts and external notifications.

Stop writers before backing up. Take a PostgreSQL dump and a matching copy of the complete factory home, including hidden files. Preserve any externally registered workspaces separately. Restore the dump into an empty database and pair it with the copied home. Check file hashes, card identities, versions and outstanding work before resuming. File import, upgrades from older schemas and multiple active servers need separate verification before migrating live data.

Run `pwsh -NoProfile -File tools/check-postgres.ps1` from the solution root with Podman. Use `-Runtime docker` for Docker. The script runs the storage cases first with files and then against a fresh loopback-only PostgreSQL container. It stops that container when the run finishes.

### From workspace YAML to a running card

A workspace can use a single YAML file with documents separated by `---` or split them across files. The loader groups resources by identity. The editor updates existing resources in their source documents and can add new resources to `board-<id>.yaml`. Referenced skills and other external files still need to be available when the board is resolved.

Run `kugg lint <workspace-folder>` on the server machine before restarting it. The CLI uses the workspace reader and the local board loader, including the connection and trigger checks. It builds a temporary copy with available board assets, validates the referenced columns, steps, routes, skills and card types, then discards it without publishing. This checks local definitions only. It does not install a template revision, test credentials or start jobs. Check a standalone agent separately with `kugg lint <path>/agent.yaml`. See [the handbook examples for all nine kinds](handbook/yaml.html).

On startup, a parse failure identifies the authored file and the position in that file. A board validation error can also identify the generated definition and the start of its source document. The server reports the workspace on stderr and shows the problem on the workspace list and in Settings → Overview. Fix the source and restart the server. An unsuccessful local validation leaves previously published board files in place.

The local navigator loads the checked board version into a `BoardDefinition` and looks up steps in memory while it navigates that board. Placement on a remote runner loads the assigned version for that assignment. Resuming a card or transferring it to a different board can require another load. The stored version is a directory of files including resolved skills.

| When | Component and data flow |
| --- | --- |
| Server startup | `FirstStart.Prepare` ensures `demo-workspace` exists, then calls `Refresh` for each workspace. Independent workspaces only load their own documents. The server image supplies the packaged templates. A new copy is independent by default. Saving a template selection and refreshing an inherited workspace use the same staged installation in `WorkspaceTemplates`. For inherited boards, Kugg compares packaged content hashes with the manifest’s `inheritedBoards` entries and stages changed definitions alongside unchanged local documents before publishing. An invalid workspace has a load error in Settings and other workspaces can load. |
| Load or refresh | The loader separates Workspace, Connection and Trigger documents and groups remaining top-level `.yaml` and `.yml` documents by board. It resolves column and step IDs, loads the staged board and publishes the execution files under `.boards/`. The global library and fully inherited workspaces compare separate skill manifests at startup. Only unchanged packaged files can be replaced or retired. Mixed workspaces add missing defaults. Board memory and files outside the compiled inventory stay in place. `WorkspaceFiles.Publish` restores the previous files when an operation throws during publication. |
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
| The standalone worker's log | Console or the file selected by `--log`, plus OTLP when configured | Each step taken, reported or failed, lost leases and server outages |
| `GET /alive` | The server | The process answers |
| `GET /health` | The server | The process answers and Kugg's folder can be written |
| The container's health | `docker ps`, `podman healthcheck run kugg` | The same as `/health`, asked from inside by `Kugg.Server probe`: the image has no curl |
| Traces | OTLP from instrumented processes | `tools/call <tool>` (MCP), `card run`, `step <name>`, `run step <name>` and `invoke_agent <agent>` with an event per attempt. An assignment carries the server step's trace parent to the worker |
| Metrics | OTLP, meter `Kugg` | `kugg.mcp.calls`, `kugg.mcp.duration`, `kugg.step.runs`, `kugg.agent.attempts`, `kugg.card.runs`, `kugg.step.duration`, `kugg.agent.duration`, `kugg.agent.cost`, `kugg.agent.tokens`, and for the queue `kugg.runner.online`, `kugg.runner.queue.oldest`, `kugg.runner.steps.waiting`, `kugg.runner.steps.leased`, `kugg.runner.step.wait`, `kugg.runner.leases.lost`, `kugg.runner.steps.abandoned` |

`Kugg.Server`, the personal CLI runner and the standalone runner share the
[telemetry setup](../src/Kugg.Core/Infrastructure/Observability/TelemetrySetup.cs). Each process reads
`OTEL_EXPORTER_OTLP_ENDPOINT` at startup. The local AppHost routes the server and its in-process worker through a Collector.
Aspire receives all three signals. Prometheus receives metrics and Grafana queries Prometheus.
With `Observability__Enabled=false` the server sends directly to Aspire. With a separate runner configure both processes. See [observability](observability.md)
for resource attributes, the container opt-in, privacy limits and alerts.

The runner API carries progress and results independently of OTLP. A runner with a separate
store can return changed card files, including step logs within the file size limit. Dashboard
Insights and MCP `get_insights` summarize recorded card data even without a telemetry backend.
The agent cost counter includes known USD amounts and converted credits. Tokens are reported
by direction when available. The model label prefers the requested model. An agent span may
also name the model reported by the CLI. Review file contents, formatted messages and exception
details before sharing telemetry. See the [monitoring and alerting plan](spec-delad-server.html#telemetri).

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
| `kugg` | Draws the Kugg banner and version, checks GitHub Releases for updates on interactive global launches, asks on first run which agent CLIs to connect to `/factory` + `kugg mcp`, and opens the interactive `↓` command menu |
| `kugg run "<task>"` | Starts a card and streams live progress at 0 tokens with inline Q&A |
| `kugg dashboard [target]` | Opens Workspaces. A URL saves the server for CLI and MCP. Use `local` to resume local startup. |
| `kugg update` | Checks for and installs a newer `Kugg.Cli` version from [GitHub Releases or the configured source](getting-started.md#updates) |
| `kugg server` | Choose a server and manage permission for the personal runner, including offline revocation |
| `kugg connect <url \| local>` | Checks and saves a shared or local server for the CLI and the standard MCP bridge |

### Update sources

The global CLI checks GitHub Releases on interactive startup. The release manifest identifies the version and SHA-256 digest. The installer downloads that version from its tag and verifies the digest before updating. For a one-time check use `kugg update --check --source github`.

After a successful version lookup the global CLI also checks the separately installed `Kugg.Runner`. It upgrades an older runner to the CLI version, verifies the installation and warns about newer versions. The runner is optional. GitHub downloads use the tagged runner asset and its SHA-256 digest. If a separate runner is locked, stop it, run `kugg update` again and restart it. For shared servers, coordinate the server rollout separately.

The CLI refreshes installed user-level `/factory` files from the active package. Each file has a SHA-256 receipt. Edited files with receipts and project copies stay untouched. A legacy installation with a verified guide and no launcher receipt gets a launcher backup before migration. Run `kugg init --refresh-skills` to repeat just this part and reopen the agent session. Use `kugg init` to choose CLIs and repeat the full installation including MCP registration.

Set `KUGG_NUGET_FEED` to `off` to disable automatic checks, to an absolute directory for offline packages or to an HTTPS NuGet v3 index with anonymous read access and a package base address. A command-line `--source` overrides this setting. The official GitHub Pages index uses registration metadata pointing to versioned packages in Releases. Kugg uses the matching GitHub manifest for its own updates.

The GitHub checksums come from the release itself. For independent verification, set `KUGG_CLI_SHA256` and, if installed, `KUGG_RUNNER_SHA256` to trusted SHA-256 values obtained separately. Each pin applies to its exact package, including from an offline directory or a custom feed. Kugg checks a private copy and rejects an invalid or mismatched pin before installing that package. Without a pin, you trust the chosen release or feed.

### Start scripts

`./start.sh` and `./start.ps1` invoke `Kugg.Cli` from source. With no arguments they run `kugg start`. Use `dashboard` to open Workspaces and `down` to stop the local server. Run `aspire run` from the same directory for the AppHost and telemetry dashboard.

### Private AKS ingress

Use a private network restricted to trusted participants. Assign operators only the workspaces they manage.
Use separate installations for groups that do not trust each other. Keep the service internal and limit
pod access to the ingress controller. Configure [shared access](#shared-access) before deployment.

1. Extract `kugg-aks.tar.gz` from the release. It contains a single server replica, a persistent volume claim,
   a ClusterIP service and a standard Ingress. The release build pins its own image version.
   When working from [the source template](../deploy/aks/ingress.yaml), replace the development image
   tag in `server.yaml` with the image built from that checkout.
2. In `ingress.yaml`, set the rule's host, the existing private ingress class and TLS secret.
   Use the root path on a dedicated host. Terminate TLS at the ingress and preserve the original Host.
   Support WebSockets and streaming responses for live updates and MCP. Allow 64 MiB request bodies
   for runner report, prepare and recovery and allow time for 30-second long polls.
3. Run `kubectl apply -k kugg-aks` in the intended namespace. Kustomize copies the rule's host
   to the TLS hosts and `KUGG_INGRESS_HOST`. The server uses this exact HTTPS origin for browser
   requests and generated links. Forwarded headers cannot add trusted hosts. The readiness check runs
   inside the pod against `/health`. Startup and liveness check `/alive` using the local Host header
   so a storage outage alone does not force restarts. Allow kubelet access to those probes.
   Size the example CPU and memory requests and memory limit for your workload.
   The remote stop endpoint is disabled.
4. Run `kugg dashboard https://kugg.example.internal` once on each client, using the actual address.
   Subsequent dashboard, CLI and standard MCP calls share this target. A failed dashboard switch
   leaves the previous target intact. `kugg dashboard local` restores local startup.
   Choose **Yes** only on a trusted network to enable the [personal runner](runners.md#choose-where-your-personal-runner-works).
   Otherwise provide a separate worker with the required checkout and agent.

**Client selection.** `~/.kugg/config.json` holds the target and the last remote runner decision.
The CLI checks the exact HTTPS origin before starting the remote worker. Worker requests refuse
redirects. Each poll checks the selection before sending and after receiving. A switch cancels
acquisition separately from step execution so existing leases can finish on the original server.
A local worker also checks the container session on every take. A process lock per session or remote
prevents concurrent launches from creating extra pollers. Remote worker data lives under
`remotes/<SHA-256 of the normalized URL>` within the factory home.

### Shared access

Run the server with `--runners --any-address` behind a private TLS ingress. Set `KUGG_INGRESS_HOST`
to its exact DNS name. Supply the following environment variables from the `kugg-identity` Kubernetes
Secret or your local secret manager. Missing settings stop shared startup.

| Variable | Required value |
| --- | --- |
| `Identity__Provider` | `Keycloak` or `Entra` |
| `Identity__Authority` | HTTPS issuer URL for a specific realm or tenant with OpenID Connect discovery |
| `Identity__ClientId`, `Identity__ClientSecret` | Confidential web client for authorization code flow with PKCE. Register `https://<host>/signin-oidc` |
| `Identity__Audience` | Separate API audience for signed JWT access tokens |

Map roles to the top-level `roles` claim, with a stable `sub`. Include the operator role in the web ID
token and use API access tokens for CLI, MCP and runner requests. Web sessions use a secure, HTTP-only
cookie for at most one hour. When that session expires, the open dashboard pauses updates and offers **Sign in again**. This reloads the tab and discards unsaved edits. A denied account sees **Access denied** and can retry after access is restored. The health probes remain public. The API checks signature, issuer, audience
and lifetime. Protect the entire path between the ingress and the pod.

**Before upgrading**, map each permitted workspace's exact ID to a `kugg_workspace` claim
in the web ID token and API access token. Use an array for multiple IDs. Names and wildcards
do not grant access. A role without any workspace ID is refused unless it is `Kugg.Admin`.
Keep workspace IDs unique across projects, including after a disconnect. Revoke old grants
and drain running work before changing repository links or reusing an ID.

| Role | Access |
| --- | --- |
| `Kugg.Reader` | Read the listed workspaces, including files, live updates and read-only MCP tools. |
| `Kugg.Operator` | Read and change content in the listed workspaces, including boards, skills, connections, agents and cards. Operators can submit code for execution. Local expert consultations are disabled on protected hosts. |
| `Kugg.Admin` | Manage all workspaces, server checkout links, harnesses and global skills. This role alone cannot poll the worker queue. |
| `Kugg.Runner` | Run personal work for exactly one workspace. Issue `kugg_owner` for each permitted Git name. |
| `Kugg.TeamRunner` | Run team work for exactly one workspace, including repository-free work. |

Use the first `kugg_owner` as a unique Git display name for personal work. The server uses
this value or the subject as starter even if an MCP caller supplies another name. Issue a
distinct subject per dedicated worker. Include one `kugg_repository` claim per advertised
repository identity. Use the same subject, workspace, owner and repository grants for an
integrated personal runner and its MCP bridge. Changing those grants changes the runner's
routing ID. Finish active leases before migration. Review older pending cleanup files without
a workspace ID manually. Scoped workers cannot claim them.

Workers omit Git remotes containing a query or fragment. When a runner token
exposes its repository and owner grants, the worker limits its advertised
checkouts to their intersection with the current local registry. This client-side
filter cannot extend permissions. The server checks every request independently.
Opaque tokens require a registry that matches the server grants.

To revoke access before tokens expire, set `Identity__RevocationsFile` to an absolute path
outside the workspaces, writable only by the deployment administrator. Start with `[]`.
Atomically replace the file with a JSON array of blocked subjects, for example
`["former-member","retired-worker"]`. Each host reloads the file every second, denies new
requests and aborts active connections for blocked subjects. A missing or malformed configured
file blocks all protected calls until repaired. Keep subjects listed until old tokens and
cookies have expired. Allow for volume propagation. This does not undo accepted submissions,
stop code already running offline or revoke Git credentials.

On each client set `KUGG_AUTH_SERVER=https://<host>` and `KUGG_TOKEN_FILE` to an absolute, user-only
file containing the raw access token. Have an external credential helper renew the file atomically
before expiry. Each request reads the current token for that HTTPS origin. Give a standalone worker
only its worker role. An integrated personal runner shares the CLI token and needs both roles.
Run untrusted work under a separate, isolated identity. Environment filtering alone cannot isolate
files accessible to the same OS user. Automatic token acquisition, directory-driven revocation,
per-job isolation and testing against deployed identity providers remain pilot work.

### Runner selection and recovery

When a worker has its own card store, the transferred board version, settings and memory live in a private assignment directory. The local checkout supplies Git operations. A board with a matching name on that machine keeps its own files. If the base branch was omitted, the runner confirms its checkout branch with a pulse before work starts. The queue uses that saved branch for exclusive scheduling and pending branch cleanup across restarts.

Before a direct push the worker sends the commit in a pulse and the server stores it as `pushingHead`, for each repository. The pulse after the push moves it to `publishedHead` and clears a saved draft, which the push contains. Until then `origin` may hold either commit, and both are the card's own.

External-runner dashboards read a reduced presence view from `GET /api/runners`. Scoped users see workers for their workspaces.
Labels show a machine name and a short digest. Local paths, owner lists and repository addresses
are omitted. The card drawer uses the server's grant or pulse time and expiry. A stale
heartbeat is a warning. Only the server clock determines lease validity.

For `?board=<workspace/board>&job=<card>` the server checks the stored card and its saved
board definition. **Resume on** submits the full opaque target ID to the existing same-origin
answer endpoint with the visit and interruption timestamp. The server validates current
eligibility again, then uses the existing guarded resume and exclusive card lock.
**Resume in CLI** includes the server origin, full board ID, card ID and exact interruption
time in a command. Only for `resume_card_here`, the configured stdio bridge adds
`X-Kugg-Runner` with the same SHA-256 routing ID used by the queue. An unapproved remote
or one-off remote override supplies no ID. The server checks the origin and time and selects
from the same eligible runners as the dashboard. The ID is a routing hint and grants no rights.
The normal takeover tool can change the owner or checkout and is a separate operation.

The queue stores the requested runner on the waiting assignment. Restart preserves that
restriction. At grant, the request must still match the card's owner, tool, repository
and publication requirements. That grant clears the restriction. The next step and any
recovery after lease expiry follow the usual queue rules. Team and personal routing stay separate.
Neither a machine label nor a Git name proves identity. Validate the issuer, device enrollment
and workspace mappings with real operator and runner accounts before production deployment.

### Decision · Recover a draft without publishing a branch

**Problem.** A Git worktree is a local directory. A lease coordinates who can report a result. Neither preserves uncommitted changes if that disk disappears. An always-on shared server can retain a small encrypted delta while the runner works.

**Choice.** Personal device pairing is opt-in per server. A temporary Git index starts at the step's source commit and includes eligible new paths with intent-to-add. The runner captures net file changes with Git diff. This keeps the agent's real index, stash, commits and refs intact. A recovery push could expose drafts to other repository readers or trigger CI. A shared writable volume would let two machines change the same checkout. Neither is required.

```mermaid
sequenceDiagram
    participant A as Personal runner A
    participant S as Kugg server
    participant B as Paired runner B
    participant G as Git origin
    A->>S: Poll with key fingerprint and checkout
    S-->>A: Step, version and lease
    A->>G: Fetch exact source
    loop While writable work runs
        A->>S: Pulse with lease
        A->>S: POST /api/runner/recovery with encrypted delta
        S->>S: Check lease, persist packet, swap pointer
    end
    Note over A,S: A goes offline and lease expires
    B->>S: Poll with matching identity, repo, CLI and fingerprint
    S-->>B: Same card, new lease and last saved packet
    B->>G: Verify original source
    B->>B: Authenticate, check worktree, apply once
    B->>S: Run step and use ordinary handoff
    A-->>S: Late upload on old lease
    S-->>A: Reject
```

**Storage and trust.** The server keeps an opaque packet under `recovery-points/<guid>.json` in its persistent home. The card stores a reference, timestamp, fingerprint, commit and step metadata. Each AES-256-GCM packet uses a random nonce. Authenticated data includes the server URL, workspace, home and current board, pinned version, card ID and creation instant, repository, branch, owner, step, source visit, source tree identifier and base SHA. A retry can have a new lease. Runners keep the key outside the factory home under `~/.kugg/recovery/` (user-only file mode on Unix). The user pairs devices out of band. Encryption covers the draft only. Reports, logs, prompts and other card files follow their existing rules. A fingerprint is a routing hint. Use a trusted pilot until user and device authorization are implemented.

**Failure boundaries.** The runner tries to save after 30 seconds, then about every five minutes and on a step exception while connected. The server verifies the active writer before and after the file write. A per-lease sequence number prevents an older, delayed upload from replacing a newer save. A successful empty delta clears an older draft. A failed save keeps the previous pointer. An accepted handoff or a lease-checked reset confirmed by the assigned runner clears the point. See the [discard handshake](workspace.md) for restart and lost-reply behavior. Unreferenced files may survive a crash or cancellation. Reads expire after seven days and runner polling triggers periodic cleanup. Preserve the server volume across upgrades.

```mermaid
flowchart TD
    Start["Retry after interruption"] --> Prepared{"Publication prepared?"}
    Prepared -->|Yes| Publish["Finish the verified Git handoff"]
    Prepared -->|No| Draft{"Draft saved?"}
    Draft -->|No| Normal["Use normal step inputs"]
    Draft -->|Yes| Key{"Paired personal runner?"}
    Key -->|No| Wait["Wait for a matching device"]
    Key -->|Yes| Check{"Packet and exact Git base verified?"}
    Check -->|No| Stop["Stop and preserve existing files"]
    Check -->|Yes| Tree{"Worktree state"}
    Tree -->|Clean at base| Apply["Check and apply patch"]
    Tree -->|Original with edits or same patch| Keep["Keep existing edits"]
    Tree -->|Other local edits| Stop
    Apply --> Run["Run the assigned step"]
    Keep --> Run
    Normal --> Run
```

Before first publication the default branch may advance. The saved source must still be a verified ancestor and the draft applies at that exact commit. Once a card has published, its remote branch must match the accepted SHA. Missing history, tampering, expiry and conflicting edits halt restoration. No workflow step, approval, PR or merge is added. A runner resumes the configured work. [Operating guide](runners.md#encrypted-worktree-recovery) · [Walkthrough](workspace.md#how-it-works).

### The server in a container

**Built.** The image holds the server only: no Git, no agent CLI. It runs on Ubuntu as a user
without root, hands every step to a worker, and keeps its data in `/data`.

The release workflow builds and starts the server on Linux AMD64 and ARM64, checks the
version, runner mode and health, then publishes those images under one version tag on GHCR.
Use the exact tag from the release. Use `kugg dashboard` to start a local session and sign in. The CLI creates a dedicated container network and a private `serve-<port>.key` in the factory home. It supplies the server with a fresh `KUGG_LOCAL_SESSION` and `KUGG_LOCAL_KEY`. The CLI signs individual requests and the browser exchanges a one-use ticket for an HTTP-only session cookie. Keep the port on loopback and protect the host account and container engine. Health probes remain public.

The package owner must check [GHCR visibility](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry)
after first publication. Test an anonymous pull before offering public installs.
**Local auto-start.** `kugg dashboard`, `kugg start` and the auto-starting local clients use a server
container and a detached host runner. The CLI tries Docker then Podman and remembers the chosen
engine in `serve-<port>.engine` under the factory home. Keep using that engine and its local context
to reach the same volume. The global tool pulls the matching version if absent. A CLI built in
this checkout builds a development image from the solution root. Neither path mounts your Git
checkouts or credentials. An explicit `--server <url>` is a one-time connection, including a
loopback tunnel. Selecting a remote server never starts a local container.

**Storage.** A named volume per factory home and port holds `/data`. The CLI prints its name.
`kugg down` stops the managed container, its runner exits and the volume remains. On a version
change the CLI prepares the new image, rejects downgrades and requests an idle handover. If work is active, wait for it to finish. For older servers without the handover endpoint, stop the idle instance with `kugg down` before upgrading.
Existing native workspaces and manually created volumes stay separate. There is no automatic
migration. For the previous native data, run `kugg serve --port 5181` and open
`kugg dashboard --server http://127.0.0.1:5181`. Stop that foreground process with Ctrl+C.
Use this mode for features requiring host-local access, including credential tests.

**Worker lifetime.** The server receives a new session ID at launch. The personal worker sends the expected
`X-Kugg-Session` on local take and cleanup requests. The server rejects a mismatch before
assigning work. The worker also validates the response to a take. Workers that omit this
optional header remain compatible and lack this precondition. Shared installations still require authentication and authorization.
Select the header version to check the running server and whether it requires external runners.

To build from source instead, run

    docker build -t kugg-server .

`podman` takes the same arguments. The image has a health check, which Docker keeps. Podman builds
an image without one unless it is told `--format docker`; give its container the check instead:
`--health-cmd "dotnet Kugg.Server.dll probe"`. Then start a worker on the machine that has the repository and
the agent CLIs (step 2 above) and connect your CLI (step 3). The server needs no checkout: the
card carries its repository's address, and the worker has the code.

Publish the port on `127.0.0.1` only. Local sessions have no login, so anyone who reaches the port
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

The [target architecture](spec-delad-server.html#mal) keeps the workspace, board and card model across both modes. The file-backed server supports [workspace permissions](#shared-access). Keep mutually untrusted workloads on isolated hosts.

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
| Shared storage pilot | PostgreSQL through EF Core, transactional dashboard refreshes and a persistent volume | Import a file-backed factory, resume a waiting card, recover a lease after restart and restore a backup. |
| Later | Hosted workers, issue intake and repository discovery | Decide the first external provider and execution environment separately. |
