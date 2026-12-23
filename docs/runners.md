# Server and runners

See [Follow a Kugg run](observability.md) for Aspire, MCP traces, OTLP on personal and team runners, Kubernetes metadata and example alerts.

Kugg uses one unified server + runner queue engine everywhere:

- The **server** keeps the cards, their history and the boards' versions, chooses every step from
  the board's routes and serves the dashboard and MCP API. The CLI starts the server with `--runners` in Docker or Podman.
  The native `kugg serve` command enables an in-process worker by default.
- A **runner** (`Kugg.Runner`, or the server's in-process `OwnRunner`) takes steps from the server's
  queue, starts the agent CLI in the card's worktree (or card workspace folder for steps running
  without Git), and hands in the result. It uses no model itself and decides nothing.

Both programs ship from the Kugg solution. [Architecture](architecture.md) has the diagrams: the parts, the protocols and a card's whole way.

    Kugg.Server                           # server + in-process OwnRunner (also accepts external runners)
    Kugg.Server --runners                 # server only: keep the cards, hand steps out to external runners
    Kugg.Runner --server http://localhost:5171 --repo ~/src/orders-api
    Kugg.Server --runners --own-runner    # explicitly enable OwnRunner alongside --runners

The native server listens on localhost by default. The container listens on its internal network.
Publish local ports on localhost. A trusted pilot can use a [private HTTPS ingress](architecture.md#private-aks-ingress).
Local sessions allow anonymous access. Shared servers require a scoped runner token and a trusted
operator group. Each worker token needs exactly one `kugg_workspace` ID. See [shared access](architecture.md#shared-access) for claims, token rotation, revocation and the trust boundary.

## Monitor runners in a workspace

Open **Runners** for online machines, their roles and harnesses, the steps they work on, [step counts and capacity](workspace.md#understand-runners), and the queue for the selected workspace. Open **Jobs** for individual jobs. The view refreshes every five seconds. Online means a poll is open or the last contact was within two minutes. After ten minutes without contact an idle runner disappears. A machine may be online and still lack a matching CLI, checkout, owner or execution role. Running steps count unexpired leases in this workspace. Other workspaces can use the same runner. All runners default to unlimited concurrent steps and agents. Use `kugg runner --concurrency N` to limit simultaneous steps on a manually started runner.

[Standalone agents](workspace.md#standalone-agents) use **Run on** to select Personal or Team. A personal schedule keeps the chosen machine across reconnects and lease retries. Team tasks go to a compatible team worker. Direct local agents bypass the queue.

A personal runner with SkillSpector can advertise `skillScan: true` on take. After the owner selects the runner and confirms sending the folder, a repository-free lease with `skillScan: true` carries a bounded JSON map of relative filenames to base64 bytes. The fixed scanner runs without an agent or model call. The server verifies the returned fingerprint. Team runners and workers without this capability cannot take a scan.

A runner can report optional `capacity` and `skillOpt` fields on take. A positive `capacity` gives the step limit. Zero means unlimited. An omitted value means unknown. Older workers show only active counts and cannot take SkillOpt work. An opted-in runner receives an `optimization` assignment with a Git identity, session source and skill ID. It resolves the identity against its own registered checkout before evaluating the supplied instructions. See [SkillOpt setup and data access](workspace.md#optimize-a-skill).

## Choose where your personal runner works

Run `kugg`, press **↓** and choose **server**, or run `kugg server`. The selection applies to
the dashboard, CLI and standard MCP bridge for this user.

| Choice | What happens on this computer |
| --- | --- |
| **Local** | Kugg starts or reuses the container and its personal runner. |
| **Remote** and **No** | Dashboard and MCP connect. Another worker must handle jobs. |
| **Remote** and **Yes** | A background runner asks that exact HTTPS server for personal steps. Closing the terminal leaves it running. |
| **Disable remote personal runner** | The worker stops taking new steps. Existing steps can finish and report. This control also works offline. |

Only say **Yes** if everyone who can reach the server is trusted to run code with your Git and agent permissions.
A browser visit, an HTTP URL, a one-off `--server` URL or non-interactive input cannot grant permission.
The CLI remembers the last remote address and decision across a switch to Local. A different remote
replaces that choice. Use **Enable personal runner** to reconsider a previous **No**.

On a switch, active steps keep their original leases and report to the original server. Remaining
steps stay in that queue until a matching worker is available. The old local container stays up.
Use `kugg down` to stop it after active work finishes. After a reboot, open Dashboard from the CLI
or use the standard MCP bridge to bring the selected worker back.

Run Kugg or start your MCP client in a Git checkout to make it available to the approved remote.
Each remote has its own checkout list, worktrees and card files under the factory home's `remotes`
directory. The worker advertises repository identities, Git names and installed agent CLIs.
These are routing data. They do not authenticate a worker or isolate code running on your machine.
Use `kugg status` to see the setting and the MCP tool `runner_status` to check live polling.

A manually started `kugg runner` uses the address selected at startup. Manual and team runners
keep their original targets when the menu selection changes.

## Enable the GitHub pull request action

Use a **personal runner** with a trusted board and repository. Connect the repository in **Settings → Overview → Repositories**. From the checkout, confirm the identity with `kugg checkout` and check `gh auth status`. Set the variable in the environment of the runner process before it starts. Replace the example with your exact GitHub repository. Separate several with commas when one job changes several repositories.

```sh
export KUGG_GITHUB_PR_REPOSITORY=github.com/acme/demo
```

In PowerShell use `$env:KUGG_GITHUB_PR_REPOSITORY = 'github.com/acme/demo'`. Restart an existing personal runner with that environment after active work finishes. A setting in another terminal does not affect a running process.

For **GitHub Factory**, separately authorize automatic merge by setting `KUGG_GITHUB_MERGE_REPOSITORY=github.com/acme/demo` for the same personal runner. Leave it unset for PR creation alone. Use a trusted board and an account without branch protection bypass. Require up-to-date branches, readable classic required status checks and merge commits. A ruleset alone, squash-only repositories or a required merge queue need a different delivery step. A missing permission or unverifiable policy stops delivery.

The merge action checks the read-only reviewer's PASS for the same PR result and both commit IDs. GitHub conditions the merge on the head SHA. Strict protection must keep the branch current. The action reads the resulting commit and verifies both parents, including on retry.

**Check GitHub CI** reads the target branch's required contexts and the check runs and commit statuses for the exact recorded revision. It uses the repository permission of the selected PR or merge action. Missing results wait. Unreadable protection, duplicate results, changed providers, incomplete pages or an unrecognised state cannot pass. GitHub Factory selects **GitHub PR with required checks** to do this before Review without adding a separate step. The GitHub Factory template also uses the separate CI action after Merge. The personal runner needs access to results on the target branch. Pending checks are polled every five minutes and failed or unknown results wait for an owner decision. The reader accepts up to 100 check runs and 100 statuses. A failed post-merge check compares the same named check and identified provider on the prior target when available. A newly failing check is a reason to investigate. The comparison never authorizes a revert.

The **Runners** page totals the limits of online machines when all of them report a finite step limit. An idle slot may be ineligible for a particular assignment. The oldest eligible assignment gets the slot. The card's Runs tab shows the requested model source when recorded. An owner choice comes first, then the member list, the step list or the card's starting model. The adapter can report the actual model separately.

Choose **GitHub Factory** for the complete flow. On your own board choose **Add step → Open or reuse GitHub PR** after checks. Connect the incoming route. On the reviewer choose **Use result from → Pull request** and connect the route from the action. The action requires a clean checkout and a matching published branch on origin. It cannot grant permissions or bypass required checks. A push can happen before the PR step. Review and merge are separate decisions. See [GitHub Factory](workspace.md#github-factory).

## Encrypted worktree recovery

Use a shared, trusted HTTPS server with a persistent data volume to survive laptop loss. Upgrade server and runners together. On each computer start Kugg in a checkout of the same Git remote. Enable personal execution for that server. Follow [pairing instructions](workspace.md#recover-unfinished-code) before starting a writable job.

```mermaid
flowchart LR
    A["A · kugg recovery"] -->|Enable| P["Back up pairing key privately"]
    P -->|Import| B["B · kugg recovery"]
    A -->|Fingerprint| S["Same Kugg server"]
    B -->|Fingerprint| S
```

| Symptom | Check |
| --- | --- |
| Recovery off | Run `kugg recovery` as the OS user that runs the personal worker. Check the selected server and wait for a new poll and step. |
| No copy | Look for a save time on the card. Only personal external runners with an owner, writable Git step, publish capability and origin qualify. A fast success may never need a draft. |
| Skipped | The unencrypted patch limit is 4 MiB. Check disk, network, ingress body limits and Git. Allow room for base64 overhead. Common credential paths and ignored new files are excluded. Detected secrets, binary patches, submodules and symlinks block a save. Filtering is incomplete. |
| B cannot claim | Check server address, checkout, Git name, agent CLI, active lease and key fingerprint. Reimport a backed-up key in the private CLI prompt. Generating a new key cannot decrypt existing points. |
| Cannot restore | Keep the original worktree safe. Inspect Git history and conflicts. Keep a full clone available. Expired points cannot be read. Use discard only if losing the draft and unfinished work is intentional. |

A restored draft is a set of file edits. Git staging, local commit identities, ignored new files, processes and chat sessions do not travel. The runner keeps newer dirty work in the original worktree. If B already has different changes, it stops. An ordinary failure can save immediately. Power loss and forced shutdown cannot guarantee a final save. See the [design and failure paths](architecture.md#runner-selection-and-recovery).

## Install a separate runner

The CLI already starts a separate local worker with the managed container. It stops when that server session ends. On a machine that needs a standalone worker, install the matching runner from the same feed.

```sh
dotnet tool install -g Kugg.Runner --source "https://jnormen.github.io/kugg/index.json"
```

Use `update` in place of `install` to upgrade the standalone runner.

## Check before upgrading

Pause new work and let running steps finish. Back up the factory home and its matching database. Use the **new** server binary on the server machine with the existing `KUGG_FACTORY_HOME`. For PostgreSQL also set the matching `ConnectionStrings__kugg`. From a Release build, run

```sh
dotnet src/Kugg.Server/bin/Release/net11.0/Kugg.Server.dll check-upgrade
```

The check reads active cards and their frozen board manifests, including handoffs. It starts no server and changes no cards. Exit 0 means no board-level `repository` field was found on active cards. Exit 1 lists affected cards by workspace, original board, card ID and saved board version. Exit 2 means inspection was incomplete. Resolve those errors and repeat. This checks the field placement only. Run `kugg lint .` separately in each updated workspace.

Finish affected cards on the previous installation or deliberately cancel them before upgrading. Never edit frozen versions. Move the setting from each live Board to the Steps that relied on it. Omit the default `required`. Stop old runners, update the server and runners together, then resume work. An older server cannot enforce the new protocol.

## What happens to a card

1. A card is started on the page or with `create_card`. The server puts its first step in the queue.
2. A runner asks the server for work (`POST /api/runner/take`, held open up to 30 seconds). Include `protocolVersion: 1` in the JSON body. Missing or incompatible versions return 409 before assignment. If the server cannot read an input file, the card records the reason and waits ten seconds before another check. Other cards remain eligible. No attempt is charged for this wait. Restore the file or its permissions if the warning persists. On success the runner gets
   the whole step with a lease: the card, the card's files, the board's version and the board's
   standing decisions. No path of the server's machine is in it.
3. The runner puts those files in its own Kugg folder, prepares a worktree in its checkout or a per-card directory for a repository-free step, and runs the step's members with their assigned instructions and skills.
4. Every five seconds it sends a pulse (`POST /api/runner/pulse`) with the card as the step has
   left it so far. The pulse keeps the lease, lets the server's page show the progress, and its
   answer says when the owner stopped the card. An attempt can include an optional `phases` list. A runner records a single-line assistant message starting with `Phase: ` and a nonempty label. Keep up to 20 labels, each at most 80 characters without control characters. Consecutive duplicates collapse. Missing lists default to empty. These observations grant no permissions and have no effect on routing.
5. It hands in the step (`POST /api/runner/report`): what each member delivered, the card, and the
   files the step wrote in the card's folder. The server checks the member IDs and outcomes before saving the report.
   An invalid response can be corrected while the lease is valid. A sequential step can return a partial
   report when it stops at an implicit `ASK`. The server follows the configured route after acceptance.

If a CLI returns several results in a single invocation, Kugg checks the final result for a reported error as well as the process exit code. For example, a final Claude result with `is_error: true` fails the attempt even when the process exits with code zero.

A question to the owner ends the step. The card waits on the server in **Needs you** with no runner
busy; the answer puts the step in the queue again.

## Runner transfer limits

| Transfer | Limit |
| --- | --- |
| Assignment, prepared report, final report or recovery request | 64 MiB per JSON message, including base64, card state and results |
| Files in an assignment or report | 40 MiB combined before encoding, up to 16,384 entries including removals |
| Changed file sent back by a runner | 8 MiB each. Larger logs stay on the runner. A larger deliverable fails the step. |
| Pulse | 4 MiB. The runner can renew the lease without a progress snapshot. |
| Request for work or cleanup | 1 MiB |

Allow 64 MiB requests through the reverse proxy. Keep large artifacts in the repository or artifact storage and put a reference in the report. An oversized report can fail even below the file limit because the whole message must fit. When the server refuses a report as too large, the runner sends a small failure message on the same lease. Preserve the runner's files while investigating.

Each request has a deadline. Asking for work allows 30 seconds for the server to wait and another two minutes for transfer. Pulses and cleanup calls allow 15 seconds. Report uploads restart a two-minute inactivity timer after each successful 64 KiB write and after the last partial write. Delivery and retries share one lease budget. Allow enough time for a slow upload at the proxy. Git fetch, push, pull, clone and remote reference checks allow up to five minutes each. Shorter caller deadlines still apply.

The server reserves space before reading an upload. Large reports, preparation and recovery
uploads share a 64 MiB request budget. Reports up to 1 MiB, control calls and pulses have
three separate 8 MiB reserves. Reading a request costs at least 16 KiB against its reserve.
After parsing, a waiting poll moves to a separate 8 MiB budget with a 1 KiB minimum.
That permits at most 8,192 small waiting requests. Actual capacity depends on load and connection limits.
These limits count simultaneous wire bytes. Decoded objects and outgoing responses use
additional memory. A busy server replies with HTTP 429. The worker retries delivery within
the lease. Keep the same request and lease for a retry.

A slow file write reserves only the affected assignment. Other boards can still receive and
finish work. Each lease renewal parses the entire board under the board lock to check the
current grant and materializes the selected card. Quiet renewals update `board.contacts`.
Visible contact times and running attempts use `board.progress` for active cards.
After a power failure the latest live updates may be lost. The next durable transition
folds matching updates into `board.json` and flushes it to disk, including completed attempts and costs.

## When something goes wrong

| What happens | What Kugg does |
| --- | --- |
| A runner stops answering | Its lease runs out after ten minutes without a pulse, and the step is offered again as a new attempt. A late report or pulse on the old lease is refused. The runner polls for a new grant. A separate runner can reuse its last complete, unacknowledged result only on the immediately following attempt for the same assignment, with matching inputs, member receipts and verified Git revisions where applicable. Otherwise it runs the step again. |
| The server cannot read an input file for a runner | The server logs a warning, defers that step for ten seconds and looks for other eligible work in the same poll. No lease attempt is spent. If the warning repeats, check the file locks and read permissions on the server. |
| Three runners in a row lose the same step | The card fails and says why. **Resume** offers the step again. |
| The same report arrives twice | It is accepted twice: the runner cannot know whether the first one arrived. |
| The owner stops the card | The runner hears it in its next pulse and ends the step. Its report is no longer taken. |
| The step fails on the runner | The runner reports the error, and the card fails with the runner's words. |
| The server restarts | The step is remembered on its card. The new server offers it again under the same ID, and the original expiry still applies. Restarting cannot extend a lease. |
| No runner may take the card | The step waits. The card's history says whom it waits for. |

## Which runner takes a card

The rule is asked every time a step is handed out:

- The runner has the card's agent CLI (`claude`, `codex` or `copilot`) and a checkout of the card's repository.
- The runner also has every harness that a member of the step pins (`harness:`), when that harness is added in
  Harnesses. The assignment's `harnesses` list names the added harnesses. A pin to any other harness runs on the
  card's harness with Automatic. A server that sends no list lets the pin run on any harness the runner has.
- A card is its starter's own: a runner takes it when one of its checkouts commits under the name
  that started the card (`git config user.name`).
- A card handed to the team (`create_card` with `team: true`) is taken only by a team's runner
  (`Kugg.Runner --team`), which takes no person's own cards.

Local Git names route work within one trusted installation. Protected servers also require the
identity provider to authorize each advertised name and repository.

## A server without the code

A runner advertises availability independently of the workspace. An administrator links the identity to the chosen workspace using **Add repository** or [the confirmed MCP tool](mcp.md). A runner link stores only the identity and name. The server needs no checkout of a card's repository. `create_card` with `repo` (the address) and
`startedBy` makes a card for that linked repository. Then the worker that takes its
first Git step says which branch it starts from (origin's default branch, unless `baseBranch` named
one). If the runner's computer has no checkout of the repository, it clones one with that computer's Git
sign-in and only fetches after that. The clone and all worktrees are kept in the Kugg folder.
`kugg checkout --work-folder <path>` chooses another folder for them on this computer, such as a Dev Drive.

In **New job**, the workspace comes from the page URL and each step decides whether a repository is needed. **Repository** offers attached server checkouts and, on an external-runner server, linked runner identities. Leave it unselected to let the claiming CLI choose. A card created without a CLI waits for takeover, including on a repository-free step. Select **Copy CLI command** and paste it into your agent CLI. A card that still needs a repository can ask its owner for one. See [Start a job](workspace.md#start-a-job).

In the [server container](architecture.md#the-server-in-a-container), **About Kugg** shows
**External runners only**. Give the runner access to the checkout and its Git remote.
The bundled PR skills use `gh` or `az repos` there when the board requests them.
The runner returns a saved diff with commit IDs. The dashboard can display that diff even
when the runner is offline. Treat the server volume as sensitive because patches can contain code.

## Dashboard handoff

Open **Runners** in the sidebar to see recent computers for the workspace. Select a
machine on a job to see step contact. The two-minute presence window describes a computer.
The separate ten-minute lease protects a specific step even when its computer looks offline.

For an interrupted personal job, [Resume in CLI](workspace.md#continue-on-another-computer)
selects the personal runner of the computer running the configured `kugg mcp` bridge.
**Resume… → Advanced options → Resume on** selects a named computer in the browser.
Both choices apply to one attempt. Selection requires a named owner, an advertised
CLI and, for Git boards, an explicit matching checkout and publication capability. Git permissions
are checked by the remote during actual operations. A rejected selection leaves the card unchanged.
If the chosen runner disconnects after confirmation, stop the queued run before choosing again.

For an [explicit restart without a private draft](workspace.md#continue-on-another-computer),
the server keeps the exact source commit on the card across restarts. Only a publishing
runner advertising the repository and `acceptCleanStart: true` on protocol 1 can take it.
Before the first publication the saved base must still belong to the origin base branch's
history. After publication the card branch must match the saved commit exactly. A dirty
worktree or unexpected local commit stops the attempt. Use a clean clone of the same
repository. A local-only checkout cannot support this transfer.

## Before implementation and repair

For a queued Git step with `origin`, the runner fetches the target. A fresh card starts there. An existing clean branch can fast-forward where the accepted history permits. Once the card has published a revision, the runner verifies that exact source and fetches the target separately. An unexpected source stops the run. A local-only checkout uses the local base. No unconditional pull or rebase runs against your working directory.

[Drafts from a previous step](workspace.md#from-a-draft-to-a-pull-request) travel as card files within the normal transfer limits. A Git step receives the draft directory separately from its worktree. Only reviewed and committed changes belong on the card branch. The Pull request skill inspects the runner’s fetched target and verifies both remote tips before a hosted write.

## Automatic personal checkout updates

After a hosted merge, look in the card events for **Checkout sync requested**. The card is already complete. On its next idle poll your personal runner tries to update the registered checkout. An updated, already current or skipped result appears in the events and the runner log. A direct local run without a server checks its own checkout.

1. The board requests this when a card ends in the state selected by `syncCheckoutOn` in its Board YAML or, when omitted, under `## Settings` in `config.md`. Use `none` to disable it. The default is `merged`. Set `- syncCheckoutOn: none` for a fully remote board. An owner reply that reaches this state can trigger the update, as can a final step without Git. The card must have a repository, base, branch and personal owner. Only choose a state reached after confirmed delivery.
2. The server saves a separate request across restarts. A personal runner must advertise the card’s repository and the starter’s `git config user.name` for that checkout. The first matching runner takes it. Git names are a routing hint and can match on several computers. Team runners, older runners and other users can still clean up branches. They cannot take personal updates. A card without a starter skips the update.
3. The runner verifies the owner, origin, checked-out target branch and upstream. For example, `main` must track `origin/main`. It skips tracked changes and ongoing Git operations. Unrelated untracked files can stay. Git refuses a pull that would overwrite a non-ignored untracked file. To opt out on one computer, run `git config --local kugg.syncCheckout false` in that checkout. Undo with `git config --local --unset kugg.syncCheckout`.
4. The runner runs `git pull --rebase --ff-only --no-autostash --no-recurse-submodules`. A fast-forward updates files without rewriting local commits. Diverged branches require your decision. The runner verifies that the local branch contains the fetched upstream tip. The target may already include newer work.

The runner acknowledges a completed or skipped request through the cleanup endpoint. A lost response or temporary pull failure allows redelivery. A skipped request ends there. Resolve the cause and update manually if needed. Upgrade both the server and personal runner for new deliveries. Cards completed before the upgrade have no pending update.

## Code handoff and cleanup

For steps using a Git repository, the runner fetches the
card branch from `origin` and verifies the commit accepted by the server. Read-only steps that add
no commits do not push a branch to `origin`. When a step commits changes, publication requires a
clean worktree. The runner stages the commit on a temporary
Git branch and saves the step report on the server before updating the card branch. If the worker
disappears after the server saves the report, a replacement can finish the same push or confirm an
already published commit without running the agents again. A conflicting change to the card branch
stops publication. A failed fetch from a configured origin stops the step before its agents run.
Repositories without `origin` run locally.

When a card finishes or is cancelled, cleanup removes its clean worktree and keeps a worktree
with uncommitted changes. It deletes the published `workspace/...` branch on `origin` only if the
tip still matches the accepted commit and all executed steps explicitly allow cleanup
with `retainBranch: false`. Omit this setting or use `true` wherever a branch may be shared.
Cards and pending cleanup records from older releases keep their remote branches.
Drain already dispatched cleanup work before upgrading.
A headless `--runners` server saves each cleanup across restarts. A matching runner acknowledges
completion through `POST /api/runner/cleanup`. A failed or unacknowledged cleanup is offered again.
Upgrade the server and external runners together to use cleanup acknowledgements and file deletions.

Steps with `repository: none` and optional steps with no repository run in an
isolated `workspace/` directory under the card folder and exchanges files directly through the
server. Reports carry file removals as well as writes. On a separate runner, a changed work
file larger than 8 MiB fails the step. Oversized logs stay on the worker. Each external assignment
uses the standing decisions that the server sent for that step. A card retains its repository across these steps. The server matches a checkout and allows Git publication and recovery only for visits that use Git. If a required step has no repository, the card asks before the server offers a lease. Upgrade the server and runners together before publishing step overrides.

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

- The page can target a matching personal runner. Changing the owner or sending a card to the team is a separate operation, unavailable in the dashboard.
- A log file over 8 MB stays on the runner's machine.
- Automatic revocation from the identity provider and one container per card are in the
  [shared-server spec](spec-delad-server.html).

## Runner measurements

The optional `measurements` map in a runner poll describes the counters each
adapter can supply. Open **Health** and select **Harnesses** for the CLI or call
`runner_status`. Missing entries mean unknown support. Matching ignores them.
The per-attempt report is authoritative for what actually arrived.

An adapter can fill `StepRun` directly. Keep the requested model separate from
reported models. Set `TokensReported` only with complete input and output.
Split input into uncached, cache reads and cache writes. Reasoning is a subset
of output. Use `TokenDetails` to distinguish optional counters from measured
zeros. For older data only a positive optional counter proves its presence.
Use `CostUsd` for reported prices and `EstimatedCostUsd` for estimates, which
do not enter known spend or budget decisions. `DurationSource` distinguishes
elapsed time from reported API time.

For tool activity call `ContextTrace.Record` once per request with a stable
call ID and a normalized operation (`read`, `write`, `search`, `web`, `script`,
`shell` or `other`). Supply only explicit file paths. Match results with
`Complete`. For a completed patch reported without a start use `Patch` once
with all paths. Save the summary to `StepRun.Context`. A worker can also
supply this summary without a file log. Keep commands, raw tool arguments
and file contents out of these measurements. Protect raw diagnostic logs
separately. Truncation limits path details and matching results.

`get_insights` includes coverage and observed counts. The learning report
retains source, adapter, token totals and tool summaries by attempt. Older
cards remain readable without these optional measurements.

### Harness reports

The optional `harnesses` map in a request for work says, per agent CLI, which
models it lists and whether its own login works:
`{"codex": {"models": ["gpt-6.3-astra"], "signedIn": true}}`. The runner asks
each CLI in the background every ten minutes without API-key variables. Codex
uses `codex debug models` and Copilot uses `copilot help config`. For Claude Code
the runner sends only a stream JSON initialization request. It reads the resolved
model IDs without submitting a prompt. The optional `aliases` array keeps existing
short names valid for saved jobs and board settings. New job offers distinct model
IDs for the selected CLI. A failed lookup supplies no guessed versions.

The runner checks sign-in with `claude auth status` and `codex login status`.
`signedIn: null` means the CLI cannot tell. Account details stay on the runner.
**Harnesses** names runners that need sign-in. Matching ignores the map.

### Saved attempts

`GET /api/history-metrics?repo=BOARD&job=ID` reads one job in the selected board. A recorded activity summary takes precedence. For older jobs the server can apply a registered reader to saved events. The built-in readers understand Claude, Codex and Copilot streams. Other adapters can report the same normalized fields directly. No live process, model request or external usage file is needed for replay.

Reader v1 limits input to 8 MiB per file, 128 MiB per analysis and 4,096 lines per attempt. It reads a prompt size only for a unique member in a visit. Missing, truncated or unsupported evidence can leave fields empty. A complete stream can supply missing usage and price. Original values take precedence. Optional `UnavailableTools`, `ModelRejected` and `ConnectionFailed` diagnostics describe observed events. Never include a raw error message in these fields.

The offline tool reads a stable copy of `board.json` with its sibling `jobs/`
directory. From the solution root, use `dotnet run --project tools/Kugg.Evaluation -c Release -- --history board.json`.
To compare two recorded board versions, replace `--history board.json` with
`--compare-versions STEP MEMBER BEFORE AFTER board.json`. Include additional
non-overlapping snapshots after the first path when needed. Compare the number
of matched pairs for each metric and check first pass, delivery and rework
alongside cost, time and tool activity. The full method is in `docs/skill-evaluation.md`.

### Local measurement coverage

Kugg measures the generated prompt before starting the adapter. `PromptUsage`
records final UTF-8 bytes and UTF-16 units. Included skill bodies, instructions,
memory and type templates precede card substitutions. The brief is measured
separately, including any instructions appended for that retry. Included versions use the first 16 hex digits of the source text's
SHA-256 digest. The UI estimate divides character count by four. Keep estimates
out of token totals. A support skill referenced by path may have no included body.

| Signal | Local adapters | Availability |
| --- | --- | --- |
| First readable activity | All three | Includes process startup and any prior wait |
| Usage updates | Claude and Codex | Distinct reported messages or turns, respectively |
| Model breakdown | Claude and Copilot | When their final usage data contains per-model counts |
| Compaction and context limit | Claude | Explicit boundary events and reported model limits |
| Tool text sizes | All three | Only matching results with recognized text payloads |
| Process CPU and memory | Local processes Kugg launches | Start and half-second samples where OS counters are available |

Adapters can supply `ModelUsage`, `Resources` and `FirstActivityMs` directly.
For a cumulative usage observation set `ContextTrace.ReportedTokens` before the
next request. Leave it unavailable when the stream loses coverage. Pass a text
length to `Complete` for a known result. Script repetition uses a transient
digest of the exact invocation within one attempt. Equal text cannot establish
equal file inputs. A verified local observer supplies a version from the bytes
already checked before launch. The runner never opens a script named in shell
output to compute a version. Child processes inside an agent need separate
instrumentation.

Summaries keep up to 24 script groups and 24 skill groups with relative paths
up to 256 characters. Consult `GroupsLimited` and `Truncated` for gaps.
Discovery compares saved observations locally against an optional answer key.
Neither an observed request nor its position proves semantic correctness.
