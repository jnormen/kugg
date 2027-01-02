# Build and configure a workspace board

Every board belongs to a workspace. Its Board document orders the columns, each Column lists its steps, and each Step names the agents that do the work and where their outcomes send the card. A skill supplies instructions to an agent. The server records the card's current step or state. The dashboard displays the card in the matching column.

With `kugg start` running, the [board editor](http://localhost:5171/#view-editor) builds and changes a board without writing YAML, and moves a demo card through its routes before you publish. The guide's flow map draws a board's routes and what its cards did.

## How-to guides and FAQ

In **Guide → Handbook**, choose a short illustrated task from the sidebar or search by topic. Each task and each skill opens on its own page. Use **Reference** for configuration fields, troubleshooting and YAML.

Use the **?** beside an editor heading to open the relevant instructions in a new tab. Your draft stays open in the dashboard. Select any screenshot to open it at full size.

| I want to… | Start here |
| --- | --- |
| Find my code | [How it works](#how-it-works) · [Recover unfinished code](#recover-unfinished-code) |
| Follow a job | [Find a job](#explore-your-own-flow) · [Create a job](#start-a-job) · [See the boards in Signals](#enterprise-demo) · [Answer a question](#ask-an-agent-before-you-answer) |
| Set up a team workspace | [Choose storage](#workspaces-own-the-boards) · [Connect a repository](#connect-a-repository) · [Control template updates](#templates-and-updates) |
| Build your own factory | [Two steps without Git](#build-your-first-board-without-git) · [GitHub Factory](#github-factory) |
| Try a workflow safely | [Create a board](#create-or-copy-a-board) · [Edit a column or step](#edit-a-board-in-the-dashboard) · [Test a route](#test-a-route-on-your-board) |
| Choose where new cards enter | [Manage triggers across boards](#manage-workspace-triggers) · [Check source rules](#where-new-cards-come-in) |
| Read an external project | [Set up Jira Cloud or Azure DevOps](#connections-and-external-trigger-previews) · [Test access](#test-access-to-a-project) · [Preview a filter](#preview-external-triggers) |
| Understand an agent’s decision | [Skill guides](#skill-guides) · [Who returns the outcome?](#who-returns-the-outcome) · [Human PR review](#human-review-on-a-pull-request) |
| Give agents instructions | [Run a standalone agent](#standalone-agents) · [Edit a skill](#assign-skills-and-edit-their-source) · [Remember a decision](#remember-a-decision) |
| Improve a skill | [Check and scan](#check-a-skill) · [Optimize](#optimize-a-skill) |
| Understand a paused card | [Resume a card](#run-and-resume) · [Change computers](#continue-on-another-computer) · [Troubleshoot a stuck agent](#when-an-agent-gets-stuck) |

**Where are my board settings?** Open the board editor and click the space around or between columns. Select a column or step before choosing **YAML** to see its definition.

**Which skill will I change?** Check the source and file path in **Skills**. For a change on one board, choose **Edit skill** and select the board under **Save to** when a shared copy is active.

**Why did my new card start in a different column?** Dashboard jobs enter the column marked **Dashboard**. MCP jobs enter the chosen step or the first work step. A handoff follows the board and step selected by the sending route. See [where new cards come in](#where-new-cards-come-in).

**Will a Jira or Azure DevOps rule create jobs?** External rules currently preview matching IDs on request. [Connection FAQ](#connection-faq) covers permissions, empty results and removing a connection.

## How it works

You start **Fix the missing receipt** from the dashboard or your agent chat. Where does the code go?

- **Kugg server** Keeps the card, its board version, the current assignment and reports. The browser shows this state.
- **Your computer** Runs the agent. Git gives the card a separate folder called a worktree. Your usual checkout stays available.
- **Git remote** Holds the shared commit history. The runner uses its own Git access to fetch and publish the card branch.

[Follow a job](#from-request-to-commit) · [Set up recovery](#recover-unfinished-code) · [My laptop went offline](#when-a-computer-goes-offline)

### From request to commit

1. Kugg records the request. Your board decides which step comes first. If the card is waiting for a CLI, claim it from your checkout.
2. A matching runner asks for work. Kugg grants it one step for a limited time, called a **lease**. The runner renews that lease while it works.
3. The agent edits the worktree on the runner's computer. A writing step must commit its intended changes before handing them back. The runner publishes through Git and reports the result to Kugg. Your board decides what happens next, including review or merge.

For large files, slow networks or a reverse proxy, check the [runner transfer limits](runners.md#runner-transfer-limits).

```mermaid
sequenceDiagram
    participant K as Kugg
    participant A as Computer A
    participant G as Git remote
    A->>K: Ask for work
    K-->>A: Receipt card and lease
    A->>G: Fetch the starting commit
    Note over A: Agent edits local files
    opt Recovery enabled
        A->>K: Encrypted draft
    end
    A->>G: Stage committed changes
    A->>K: Prepare result
    K-->>A: Confirm lease
    A->>G: Publish card branch
    A->>K: Report commit
```

**Where does Docker fit?** The container runs the Kugg server. If it runs on laptop A, putting A to sleep also takes the server offline. To continue while A is off, use a private server that stays running, with persistent storage. Select that same address on both computers. Only enable personal execution where everyone with access is trusted.

### Recover unfinished code

Set this up **before** an interruption. This example uses two of your own computers and a shared HTTPS server.

1. **Computer A** · Run `kugg server`, choose **Remote** and enable your personal runner. In a private terminal run `kugg recovery` and choose **Enable recovery**. Run it again, choose **Show pairing key** and save the key in your password manager.
2. **Computer B** · Connect to the same server with the same Git name, repository and agent CLI. Run `kugg recovery` and select **Use key from another computer**. Paste the key only into that private prompt. Compare the short key IDs on A and B. Never put the key in chat, a card or YAML.
3. **Dashboard** · Check that your personal runner is online in **Runners**. Start a personal Git job. Open the card and look for **Encrypted draft saved**, the time and base commit. Only a dated save confirms a copy exists.

A writable step tries its first save after 30 seconds, then roughly every five minutes. It also tries on an ordinary step failure. An abrupt shutdown can lose everything since the last successful save. **Auto checkpoints** controls approvals independently.

### When a computer goes offline

At **10:00** A starts fixing receipts. At **10:06** the card shows a saved draft. At **10:09** A loses power. B can recover the 10:06 edits. The last three minutes may exist only on A.

```mermaid
flowchart TD
    A["A stops reporting"] --> B["Wait for the lease to end"]
    B --> C{"Saved draft?"}
    C -->|Yes| D["B needs the same key"]
    D --> E["Verify the commit and restore"]
    C -->|No| F["Start from shared Git history"]
    E --> G["Retry the step on B"]
    F --> G
```

An eligible runner may retry automatically after expiry. For a stopped or failed card, use **Resume in CLI** on B or **Resume… → Advanced options → Resume on** in Jobs. [See the exact steps](#continue-on-another-computer). Closing a chat alone usually leaves the runner working.

| What the card shows | What to do |
| --- | --- |
| Saved draft | Use a paired runner within seven days. The agent gets file changes in its worktree. The previous chat and local commit history stay on A. |
| Save skipped | Check the last saved time. A filtered or oversized change, a Git error or a network failure can prevent a new save. |
| No saved draft | Reconnect A if you need local edits. B has only published commits and files already reported to Kugg. |
| Expired, wrong key or conflicting edits | Preserve the original worktree. Check your key, Git history and destination. Discarding unfinished work can delete the saved draft and local changes on the selected runner. |

**What's included?** Up to 4 MiB of text changes relative to the starting commit, including eligible new files and deletions. Kugg excludes common key files, `.env*` and ignored new files. Binary patches, links, submodules and detected secret patterns can block a save. Filters can miss secrets. Keep credentials outside the worktree. Team runs, read-only steps and boards without Git have no draft recovery.

**Turn it off** with `kugg recovery` → **Disable recovery on this computer**. Keep the key until you finish all affected jobs. Removing it affects new steps on this computer and leaves existing server copies encrypted.

## Factory contract

Kugg is an engine for user-defined factories. The shipped board is an editable
example, not a workflow built into the engine. Steps and agents may have any names;
a factory may omit, replace, reorder or combine the example's work. YAML, models,
instructions, triggers, outcomes and routes define its strategy.
Route measurements describe the chosen outcome for Insights. Mark **Counts as rework**
on a route that sends work back for correction. The receiving step can limit those
automatic returns. Kugg infers no quality result from an ID, column or destination.

Runner measurement capabilities are optional diagnostics. A worker can report
normalized usage, prices and tool observations for any adapter. These fields
do not select a runner, change a route or authorize work. The server still
owns the visit, lease, decisions and waits. The prompt lists declared tool restrictions
when present. The adapter enforces them. An attempt can include diagnostic flags for
model rejection, connection failure and unavailable tools. See [runner measurements](runners.md#runner-measurements).

The board defines its own card types. Use the exact CardType ID in the request
prefix or the agent's `.type` file. The card keeps the definition from its saved
board version when work resumes.

Use `done` or `merged` for a successful route. You can name the column that shows
the result, for example **Published**. The name alone proves
nothing about Git. For a local checkout without a remote, Kugg records a merge
for the diff only when the base tip is a two-parent merge whose second parent
matches the card branch tip.

A step with `exclusiveTarget: true` shares a queue with other opted-in steps for
the same repository and base branch on one Kugg server, across boards and runners.
The oldest eligible card starts first. Its next eligible step keeps priority on the
same target when both steps opt in and the route is immediate. A delay, a question,
a board transfer or other work releases the turn. An unavailable runner cannot block
other eligible cards. Waiting consumes no runner slot or model tokens.
An active lease retains its place across restart. When the base is unknown, the queue
reserves that repository until the runner confirms the checkout branch. After confirmation,
other branches, steps without a
repository and steps without this setting can run concurrently. External writers
and independent servers remain subject to the repository's own protections.

Each step protects the published card branch by default. Set `retainBranch: false`
only on steps that never share the branch with another system. Kugg records protection
before dispatch. Once set, it survives retries, board handoffs and cancellation.
A skipped step sets no protection. A new card can release a remote branch only when
every executed step explicitly permits cleanup and the accepted commit still matches.
Older saved cards and cleanup requests without positive permission keep the branch.
Check for external work before cleaning up those branches manually.

If Codex reports a terminal workspace routing lookup failure before it performs work, Kugg can use the step's remaining retry once on the same model. A failed connection after a tool call requires manual recovery. Check connectivity and sign-in, inspect the unfinished files and select **Resume** on the same card. An optional MCP startup warning alone does not trigger a retry.

### Hand off a card before a pull request

The local dashboard and a shared server both dispatch work to runners. Starting a card
over MCP does not require the chat to stay open. Omit `cli` to let the first eligible
runner supply its first advertised tool. An explicit tool stays required. The server
checks the runner owner, team and repository independently of that choice.
Check Runners for the current queue, matching machines and last contact.

Use `get_card` to check `createdBy` (original requester), `startedBy` (current runner
owner), `runnerName`, `publishedHead`, `handoffNote` and `canTakeOver`. Answer a pending
question with `answer_card`. To transfer responsibility use `take_over_card` on an
eligible card. For live work waiting for a runner, copy the exact `queuedAssignment`
from `get_card` to `take_over_card`. If it changed, check who claimed it. The server
will not stop an active runner to satisfy an older request.

When `get_card` returns `unpushedWork`, the code so far is only on one computer. Wait for its
owner, or pass `startOver` to begin again from the step where the code began. The request and
the planning stay. See [When Kugg pushes](#when-kugg-pushes).

A hosted runner finishes stopping its agent before the card becomes available.
An external runner may be offline and still have a running process. Kugg rejects
results from a revoked lease and excludes simultaneous agents from the same runner
worktree. Inspect the old checkout for unreported edits. Preserve them for comparison
before choosing to discard anything. A personal recovery point requires the paired key.

If that key is unavailable, a stopped or failed card may offer `restartWithoutDraft`
in `get_card` even though ordinary takeover is disabled. Read the shared commit in
`handoffNote`. With explicit permission, pass the exact value to `take_over_card`
with the new owner's Git name or `team: true`. This starts a fresh attempt of
the same step. The card loses access to the private draft. The original checkout
is untouched. A changed draft needs fresh consent. A pending delivery or publication
must finish before a restart. No pull request is required.

A completed write can be shared through the card branch on origin before a pull
request exists. Resume a prepared publication to verify the remote commit and
finish the saved report. If the server stopped partway through saving files,
resume to finish that delivery. New instructions and discard are unavailable during this
check. If there is no shared copy, wait for the original computer or repeat the
unpublished work from an agreed base. A local commit alone cannot move between machines.

An interrupted step can be resumed on a specific eligible personal runner. The choice narrows
the first grant of the retry. It cannot change the card owner, board version, step, route or
repository. The server requires runner protocol version 1 on every request for work.
A missing or incompatible version returns HTTP 409 before a lease or attempt is used.
A valid lease excludes other workers. Later grants use normal matching.

Discarding unfinished work starts a fresh visit, even with no new instructions. A Git step with a pending discard requires a worker advertising `acceptDiscard`. If the card is waiting for that capability, update the runner. The worker checks its lease before resetting local changes on the card branch. Existing commits remain. The worker sends `discarded: true` on a pulse. Only the assigned worker can confirm this operation. The server then clears the request and previous recovery point durably. The runner must receive `discarded: true` in the reply before starting new work. A lost grant keeps the request pending. A lost confirmation reply stops the attempt without scheduling another reset of an acknowledged discard.

A runner can send an optional `pollId` when asking for work. If the checkout list changes, a cleanup call with the same ID and runner identity wakes the idle poll. A granted step still arrives on the original request. During startup the server waits for the saved assignment before checking ownership. A temporary HTTP 503 calls for retrying the same report.

A saved board resolves its skills from the saved version, including work on another runner. A flat skill owns all its companion files. If an inherited skill needs the same directory name, Kugg keeps it separately under `skills/.inherited` in the version. Keep this directory free in live boards. Older incomplete snapshots may need a new card after checking outstanding work. Kugg will not use a live skill to fill in missing permissions.

A worker with a separate card store uses a private copy under `runner-cache` in Kugg home. Successful delivery releases the copy. Logs above the file or transfer limit stay under `runner-logs`. Check interrupted work before removing any remaining copies. A pending Git reference can be needed to finish a prepared publication on a different machine. After the assignment ends the server can ask a runner advertising `acceptPendingCleanup` to remove abandoned refs whose assignment and commit still match.

The event history retains the latest 200 entries. Use the returned `eventCount` as `afterEvents` for the next `wait_card` request. It includes earlier entries that have left the window. A gap in the stream is reported explicitly.

A saved personal draft also requires a paired runner. Recovery restores file changes at the verified Git base and never chooses an outcome or grants approval.

A workspace owns its Connection and Trigger documents. A custom issue trigger references a
connection and can exist before any board. Repository selection belongs to the job. A column owns its link to the trigger.
Only one published column in the workspace can link a given trigger ID. The
built-in dashboard and MCP sources remain per board. Publishing a definition grants no permission to create cards.
A local operator can explicitly [receive work](#receive-external-work) from a published link.

The engine executes this configuration and protects the protocol: leases, confined
paths, atomic persistence and verified source publication. It does not impose PR,
CI, risk, approval or release policy on a step. Architecture changes must satisfy the
[factory contract for contributors](../AGENTS.md) and its regression tests.

A runner reports each assigned member once, with non-blank report text and the outcome ID declared by the step or the built-in `ASK`. On steps with an existing `ASK` route, the runner uses `@ask` for the owner. A sequential step may stop early for an owner question. The server checks the results before preparing a publication or accepting a direct delivery. A rejected report can be corrected on the same active lease. Each follow-up question has a separate visit ID so a replayed reply cannot approve another question.

Each agent invocation gets its own `attemptId` when it starts. Progress and the final result update that same entry, even without tracing. A retry or model change starts another entry. Insights adds the reported costs and counts runs without a price separately. Older entries keep their original step and start time. A server restart preserves the active attempt while the same runner holds the lease. A new lease closes unfinished attempts on the old one. A rejected pulse does not extend the lease. A runner reports progress without replacing server-owned limits, routing or ownership.

Server-side storage interruptions during report delivery return HTTP 503. Retry the identical report. The server keeps a staged file delivery while storage is unavailable, including across restart. In the dashboard server logs, use the assignment ID to correlate event 11 (storage interruption), 9 (retry deferred), 10 (staged delivery recovered) and 8 (cleanup failed after acceptance). A recovered delivery confirms storage only. Check the card for the step outcome.

If a reply is lost, the runner can send the same report on the same lease again. The file store keeps the receipt for twice the lease duration after acceptance, including across server restarts. A matching retry receives another acknowledgement without changing files, costs or the route. A different payload or lease is refused. This guarantee covers report delivery. External side effects of an agent that stopped before reporting still need their own recovery checks.

## How the pieces fit

The server loads board definitions from the workspace. Each YAML document declares its `kind`. Put several documents in one file with `---` between them or split them across YAML files in the workspace folder.

| Piece | Where it lives | What it answers |
| --- | --- | --- |
| Server | Kugg.Server | Loads the board, records the card, chooses the next route and waits for human decisions. |
| Worker | Kugg.Runner, or the server's own runner | Takes a step on lease, runs its members with the selected agent CLI and reports their outcomes to the server. |
| Step | A `kind: Step` document in the workspace | What happens here? A step lists its agents, their order and a route for each outcome. |
| Global skills | `<factory-home>/skills/[<folder>/]<name>/SKILL.md` | Reusable workflow steps, reviewers, docs, and `experts/` (for *Needs you* advice) shared across all boards and workspaces. Supports both `SKILL.md` and Markdown subagent headers (`tools`, `skills`). A subagent's `model` is ignored: the board chooses each step's harness and model. |
| Workspace skills | `<workspace-folder>/skills/[<folder>/]<name>/SKILL.md` | Team- and stack-specific skills/guidelines (for example `guidelines/` for .NET or Java conventions) scoped to one workspace. |

The engine has no built-in step types. Intake, specification, build, checks, review and merge on the shipped board are steps and agents like the ones you write. To change what a step does, edit its files.

### What must be installed

An agent on a board is a model started by the engine with no person at the keyboard. The engine does that by running an AI command-line program, so the machine that runs cards needs **one** of these installed and signed in:

| Program | Command | Comes with |
| --- | --- | --- |
| Claude Code | `claude` | A Claude subscription or API key |
| Codex CLI | `codex` | A ChatGPT or OpenAI account |
| GitHub Copilot CLI | `copilot` | A GitHub Copilot subscription |

For a card created in **Jobs**, use **Copy CLI command** in the agent CLI you want to run it with. That CLI must support the model preferences configured on the step or member. To start from an editor chat connected to Kugg, use `/factory`. It calls the server over MCP. The worker starts the agent process, so the chat can close while the card runs.

**Which updates reach my computer?** Workspace inheritance follows the selected templates on the server. The `/factory` launcher belongs to your local chat client. A global CLI update refreshes installed copies. Some older installations have a valid guide receipt but no launcher receipt. Kugg saves the old launcher beside it as a unique `.bak` file before migrating it. A modified file with an existing receipt stays in place. If `kugg status` reports an unrecognized or edited copy, review the file first. Explicit `kugg init` saves a backup before replacing it and registers MCP. Use `kugg init --no-start` if the server is offline. Restart the chat session and check for a project-local override.

A workspace lists available repositories. A card starts in one repository and can change [others in the same job](#several-repositories-in-one-job). It keeps them across steps, restarts and board handoffs. The saved definition of each enabled step determines whether it uses Git. Set **Repository** on the step in the editor.

Only Step documents accept `repository`. Before upgrading a factory that sets it on a Board, move the value to each step that relied on it and remove the Board field. Finish any active jobs using that Board format before upgrading. Their saved versions are immutable. Use the [upgrade check](runners.md#check-before-upgrading) to identify them. The editor omits the default `required` setting when saving steps.

| Step setting | Card without a repository | Card with a repository |
| --- | --- | --- |
| `none` | Run in the card folder | Run in the card folder and keep the repository for later |
| `optional` | Run in the card folder | Use the card worktree |
| `required` (default) | Ask the owner to connect one or continue without, then resume at this step | Use the card worktree |

For example, set a research step to `none`, an investigation to `optional` and an implementation step to `required`. A request outside Git can finish after research without any repository question. If it reaches implementation, the owner chooses a repository once, or answers `continue without a repository`. The rest of the job then saves its work as files on the card. A request from a matching checkout carries its repository and branch from the start. When you run `kugg run` from an unrelated checkout, the card keeps the starter's name and gets no repository or branch from that directory. Use `--repo` to choose a target explicitly and `--branch` to specify its base. A workspace stored inside a repository remains locked to it.

Steps running without Git receive an isolated `workspace/` folder. Kugg leaves the repository, branch and base variables empty. The folder provides a separate working directory. It does not sandbox the agent at the operating system level. Skill access and tool restrictions still apply.

### From a draft to a pull request

1. Start without a project for research or a prototype. When a required step asks for Git, select an attached project. **Add repository** links a checkout that already exists. In chat, ask `/factory` to follow the waiting card and help set up a new repository if needed. Confirm the folder, base branch and initial empty commit. For hosted work agree on the destination, visibility and first push before linking it. Continuing without a repository keeps the work as files on the card.
2. Answer the same card with the verified identity. A short name works only when unique. If two projects are both named `web`, use the full identity such as `example.org/team/web`. Kugg checks that the linked checkout still matches.
3. Put an implementation or repair step before publication. When earlier drafts exist, the Git agent receives their location. It uses only agreed files, preserves the originals and checks for conflicts. For example, include the requested page and leave research notes in the card folder. Commit only reviewed paths. Kugg pushes the branch when a step [asks for it](#when-kugg-pushes).
4. The bundled Pull request skill compares committed trees against the merge base and current target. It checks for a clean branch and verifies the published source and target before writing to the provider. An empty change needs no new PR. A local repository with no remote requires a decision about hosting unless local delivery was already agreed. No skill pushes a new remote merely because it found files.

### Several repositories in one job

One card can change several repositories of its workspace. Name them in the request to `/factory`, or mark them in **New job**, where **All** marks every one. Each gets its own worktree on a branch with the same name. The agent sees where every one of them is, changes only those the request needs and follows the `AGENTS.md` of each. Every changed repository gets its own PR, and the PRs link to each other. They cannot be merged at the same moment, so delivery checks all of them before it merges the first. For example, a new field in an API and in the web page that shows it is one card with two PRs.

### When Kugg pushes

A job works in its own worktree from the latest version on origin. Your own folder never changes. Commits stay on the computer that made them until a step asks for the push. A step asks when a skill it uses has `pushes: true` in its header, as the bundled Pull request skill has. On a board where no step asks, also not on a board the card can be handed to, each step with commits is pushed as before. Once the branch is pushed, each later step with commits updates it, so an open PR always shows the job's latest version.

Before a push Kugg checks every commit for [files that must stay out of Git](#keep-files-out-of-git). A match stops the push and names the file.

While the work is unpushed, only that computer can continue it. A colleague who takes over chooses to wait, or to start over from the step where the code began. Starting over keeps the request and the planning. The first computer's worktrees remain until their owner decides about them. The job shows who has the unpushed work, and when it is finished it offers **Keep** and **Throw away** for each computer with old work. The job names the branch, and the runner's own log names the folder. On a shared server only the owner of the work can choose.

### Keep files out of Git

Kugg always stops `.env` files, private keys and certificates. Templates such as `.env.example` and files that are already on the default branch go through. Name everything else in the repository's own `.gitignore`. Kugg also stops a file that `.gitignore` names when someone added it with `git add -f`.

Open **Settings › Overview**, choose the repository and edit **Ignore file**. Kugg asks a computer that has the repository to read the file from the default branch. **Save to a branch** pushes the change to a branch of its own and leaves your folders as they are. Choose **Create the pull request** to open it at GitHub or Azure DevOps. For another host, create it there. The rules count for every job in the repository when the change is merged to the default branch. A job that starts from another branch also follows the rules there.

- **Secrets.** Name files with passwords, tokens or keys that the built-in protection does not know, for example `appsettings.Local.json`.
- **Examples.** Share `.env.example` with names but no values, so others know what to fill in.
- **Already pushed.** A new rule does not remove a file from Git or its history. Replace the key and remove the file in a separate change.

If a job committed a file before the rule was merged, take the file out of the job's commits in its worktree, or ask the agent to. Kugg does not search for secrets inside other files. If a review finds a key, replace the key.

Saving runs the repository's own push hooks, so it can take some minutes. If somebody else has changed the file since you opened it, Kugg saves nothing. Copy your lines, choose **Open the new version** and add them again.

If no computer answers, start Kugg on one that has the repository, then choose **Try again**. A computer with an older Kugg that cannot check these files gets no work in repositories until you update it. The job's activity names it.

The workflow lives in the bundled skills. Custom skill copies and running cards keep their own instructions. Boards using a fixed provider action still need the configured provider and its permissions.

The sample checks agent uses the target repository’s build and test commands and reports unavailable optional checks as skipped.

## Explore your own flow

Open a workspace or choose **New workspace**. A workspace without boards opens setup. On **New job**, describe the job. If one board accepts dashboard requests, Kugg selects it automatically. If several boards accept requests, choose one. Tick the repositories the job may change. The only repository of a workspace is already ticked. With more than five, **Choose repositories** opens a list with a search. Leave them unticked to choose later. Without a connected repository the job works with files, and asks if a step needs one. Answer with a repository or **Continue without repository**. The buttons below the box insert a starting text from the board's card types at the cursor and select the first part in brackets for you to replace. Your own text stays, and Undo removes the inserted text.

Choose **Create job** to start later from your CLI. **Jobs** opens and the new job has **Copy CLI command**. For an immediate start, choose an available personal CLI and a model. **Default model** leaves the choice to the CLI. Model names appear as the runner reports them. **Create & start** may incur agent charges. A job can wait for an eligible runner or a repository. The demo keeps creation disabled.

For an empty workspace, use **Set up a board** to configure your first board. Choose **Health** to inspect runners and agent tools. Selecting a CLI shows the personal machines that reported it. This requests a tool and leaves runner matching to the queue. If Kugg cannot find a personal CLI, you can still create a card and start it later from your CLI.

**Inbox** on **Workspaces** covers all accessible workspaces. Inside a workspace, use **Jobs** for work in progress and recent results. Open **Inbox** in the sidebar for questions, failed jobs, stopped work, delayed contact, stalled agents and pending handoffs across its boards. Decisions come first, with older requests first within a priority. A question shows how long ago it was asked and is ordered by that age, even if advice or other events updated the card later. A delayed card names the decision that delayed it, such as *Scheduled for 21 Dec 2026, 14:05 after Approval: WAITING*. Open **Details** for the last observation, reported phases, runner contact when available and next action. In **Runs & cost**, hover the time of a running agent to see when it last did something; heartbeats do not count. Choosing a board in **Jobs** does not narrow **Inbox**.

Use **Jobs** or **Boards** on the workspace row for direct access. Selecting **Boards** in the sidebar clears the previous board, repository and search filters. A link from search or a job can still focus a specific board. In a new Enterprise workspace, UX Factory follows Orchestrator in the list. The routes on the board decide which jobs need a design preview. Existing workspaces keep their saved order. The header shows where you are. Click **Workspaces** there to switch. A link such as `/?workspace=demo-workspace#view-jobs` opens the same workspace in a new tab. If a link points to a missing workspace, choose another on the start page.

On large screens the menu starts expanded. Use the control at the bottom to remember a different desktop preference. On a phone, choose **Menu** to see the labels. **Jobs**, **Boards**, **Insights**, **Agents**, **Skills**, **Memory**, **Connections** and **Triggers** share the selected workspace. **New job** is the framed button at the top. **Harnesses** is the same in every workspace. **Guide** and **Settings** stay at the bottom. The guide lists this workspace’s boards and opens the flow map for the selected board when the choice is unambiguous.

Open **Health** to [diagnose stalled work](#read-workspace-health) and inspect connection and model errors. In **Agents**, the CLI choices follow **Run on**: local execution uses installed tools, personal and team execution use tools advertised by eligible online runners.

In **Jobs**, use **Finished jobs** to limit the list to the last 30, 90 or 365 days. The browser remembers the setting per workspace. Expand the line about hidden jobs to open an older result without resetting the date filter. **All dates** restores the list. This only changes visibility. Cards, evidence and Insights totals remain stored, and reopening a card makes it active again.

Select **Archived** to see the jobs that left the board: those you archived and those whose column was deleted. Open one to read its conversation, reports, files and cost. An archived job is read-only and cannot be resumed. Its cost still counts in Insights.

Use **Search** in the sidebar or press **⌘ K** on macOS and **Ctrl K** elsewhere. Search by card title, reference, board, skill or page. The arrows select a result, Enter opens it and Escape closes the list. Choose **New job** to open the form. Search for **Boards** to see the workflow or **Settings / Boards** to edit it. Words can appear in any order. Boards that share a name also show their board key. Search from **Workspaces** covers boards across accessible workspaces. Open a workspace to search its skills. **Activity** shows up to 100 matches, newest first. Filter by `decision`, `execution` or `configuration`. The latter includes the latest board file timestamp and up to 50 recent dashboard changes per workspace to boards, agents, connections and triggers. The local log stores operation, resource ID and time. It excludes credentials and document contents. Consecutive events for the same card share a heading. Use the back arrow to return to search. Open a row to inspect that card on its own board. Open a card to answer using its current controls. **Health** shows runner availability and queue size. Select **Runners** for [harnesses, capacity and waiting reasons](#understand-runners). An idle runner may lack access to your repository.

In **Changes**, use **Next unviewed** to continue reviewing. Select the private draft count to read or copy your notes for this revision. Copying sends nothing to the provider. Select a file from its folder or use J and K to move between files. On narrow screens, open the file list with the folder button. Use S to switch between unified and side-by-side layouts. Select a line number to write a private note on the old or new line. Choose **File note** for a general comment. Press N outside a text field to jump to the next draft. V toggles **Viewed**. When an old or new path looks like a test or CI file, select its name above the diff to inspect it. Path hints can miss custom checks and never determine approval. The count is personal progress only. The tab keeps drafts across reloads when browser storage is available and separates them by job, base branch, published revision, merge commit and visit. Check notes again if an unpublished working copy changes. In an answer, choose **Include private review notes** to append them. Check the draft before sending it. Nothing is posted to the PR.

In **Insights → Spending**, use **Estimate cost** with your own USD rates for a CLI and model. The token scenario covers attempts that report a single model, complete usage and no price. Runner time counts timed attempts separately, including overlapping work. This estimates a charge per attempt hour. For a reserved machine enter billed hours (including paid idle time) and the hourly rate as an alternative to attempt hours. For separately billed searches enter the provider count and rate per thousand. Estimates remain separate to avoid counting the same charge twice. Changing models clears the inputs. The dialog discards rates on close and changes no budgets. **Runs & cost** labels reported, calculated and estimated amounts. An attempt that used several models appears once under **Multiple models**. The cache share counts only attempts with known input, cache reads and cache writes. The dashboard shows coverage. MCP returns an unknown aggregate rate if any token report lacks these details. **Quality → Time to first agent** measures the median from card creation, including owner waits and earlier actions.

Under **Evaluations**, save a confirmed regression with its evidence and regression check. **Prepare a revert PR request** offers text to copy or **Draft a new job** for the current delivery. Check the destination, revision and evidence before submitting. Auto checkpoints stay off. An existing draft is preserved. Verify attribution before opening a PR. No branch or PR changes automatically.

In **Boards**, search by title, card number or reference. Right-click the card to open **Actions** at the pointer, or select **…** beside its status. Press Escape to close the menu. Search the menu to see what you can do next. **Copy card link** opens the same card for anyone with access to this workspace.

[![Actions for a card waiting for an answer](screenshots/card-actions.png)](screenshots/card-actions.png)

In this example, **Needs you** brings five jobs to the top. Choose **Respond** on #009 to [answer the question](#ask-an-agent-before-you-answer), or **Review** on #008 to inspect the change.

[![Jobs with Respond beside a specification question and Review beside a request to check test coverage](screenshots/jobs.png)](screenshots/jobs.png)

| View | How to use it |
| --- | --- |
| Jobs | Choose **New job** to [create a job](#start-a-job). A created job appears here. Jobs are grouped under **Needs you**, **Failed**, **Running** and **Finished**, newest first within each group. The bar on a row shows which of the board’s work columns the job is in. Choose **Respond** to answer in place or select the title to locate the card on its board. On phones, **More filters** reveals the remaining states. |
| Boards | Choose **All boards** to scroll vertically through the workspace. Each board grows to fit its busiest column. Select the board name to collapse or expand it. Its heading keeps the job counts visible, including work that needs you. Kugg remembers collapsed boards in this browser. Choose one board in the board filter to give it the full view. Both filters act on Boards only. The repository filter appears when cards use different repositories and shows how many jobs each one has. A job that uses several repositories is found under each of them. The row of [tags](#sort-jobs-by-tag) appears when a job has one. Choose **Edit board** to configure it. **Show all** clears the focus on a single card. On a phone, **Jump to column** navigates a single board. **Activity** follows the cards in view and starts collapsed when empty unless you saved another preference. |
| Insights | Use the arrow keys to move between **Overview**, **Improvements**, **Signals**, **Spending**, **Agents**, **Evaluations** and **Cards**. The last tab is remembered. **Jobs created** limits the reports outside **Signals** and **Improvements** to cards created in the last 7, 14 or 30 days, or all of them. **Deliveries per week**, **Lead time** and **Bugs fixed** use the cards that closed in the period instead. Overview shows eight measures in two rows, Delivery and Quality, each with its change against the previous period of the same length. Below them, **Where agents spent time** sums each run's duration per step and **Wasted spend** lists the cancelled and rejected cards that cost the most. **Spending** adds up reported cost and the input, cache and output tokens the CLIs reported. |
| Spending in Insights | **By board and repository** lists each board and repository, the most expensive first, with cost and active time per job. A plus sign means some runs reported no price. Reported prices and credit conversions contribute to known cost. Estimates, unpriced tokens and attempts without measurements are separate. A missing price is not zero. **Spend per day** has one bar per day of the period (the last 30 days for all time), days without spend included. **Models** has one row per CLI and model, marked with the model's maker: runs, tokens in and out, cache reads, cost, cost per run, median time and its share of the spend. Use it to see whether a cheaper model would do. |
| Figures in Insights | **Deliveries per week** counts cards that finished done in the period, with the merged pull requests of the cards that closed in it. **Change failure rate** is the share of followed-up deliveries with a confirmed miss, from [delivery follow-ups](#learning-from-card-history); it stays blank until one is recorded. **Rework** is change requests per card and **Bugs fixed** counts bug cards delivered in the period, out of the bug cards created or closed in it. **Lead time** is the median from creation to closure for the cards that closed in the period, rejections included. **First-pass yield** is the share of finished cards that never went back to an earlier step. **Wait for you** is the median time from a question to your answer. **Cost per delivery** divides the cost of every closed card, cancelled and rejected ones included, by the delivered cards. It stays blank if any closed card has an unpriced agent attempt. |
| Agents in Insights | The **Agents** tab: one row per agent across the cards in view, with the makers of the models it ran: runs, cost, median time, the outcomes it returned and how often it was stopped or failed, with the skills its runs were given. Use it to see which agent or skill set earns its cost. |
| Quality | Compare recorded failures, **Needs you**, rework and cost by day, week, board or board version. [How counts work](#quality-measurements). |
| Improvements | See problems that came back in several jobs, apply a small change to a skill and check later whether it helped. [How it works](#find-and-apply-improvements). |
| Evaluations | Open **Insights → Evaluations** and choose **Evaluate job** to check a finished job in detail. Compare whole jobs or individual step visits there. [How scores work](#learning-from-card-history). |
| Learning report | Open **Insights → Cards** and download the card's JSON report. The MCP tool `get_card` returns the same information under `learning`. Reports are generated from saved card history without an agent visit. |
| Card breakdown in Insights | The **Cards** tab lists cards longest first. **Step returns** counts repeat entries into a step on the same workspace. Change requests count visits with owner or route rework. For legacy cards this tab retains the old log counts, including `CHANGES`. A handoff keeps the card's history together on its current board. |
| Skills | Choose a board and search its active skills. **Overview** shows the instructions and settings. **Files** shows the Markdown source and companion files. **Used in** links to the steps and agents that use this version across published boards in this workspace. [Quality](#check-a-skill) checks the selected version and opens the optimizer. |
| Workspaces | See board and repository counts, running jobs and jobs that need you. The **GLOBAL** and **REPO** badges show where definitions live. Choose **New workspace** to create one or open an existing repo workspace. Drag a workspace to reorder it, or focus its name and use Alt+↑ or Alt+↓. |
| Settings › Overview | The list holds the workspace, its boards and its repositories. Choose one to see and change it. **How jobs move** shows which boards hand jobs to each other, drawn from their routes. Pause the moving dots with the button in its corner. A board shows where its jobs come from and go. A repository shows its [ignore file](#keep-files-out-of-git). **Edit workspace** changes the name and controls template updates for both storage types. For **GLOBAL**, manage checkouts under **Repositories** or use **Delete workspace** to archive it. For **REPO**, use **Disconnect** to remove the local registration. In both cases the checkout stays on disk. Use **New board** in the list. Choose a board for **Edit board** and **Delete**. |
| Theme | At the top right of **Settings**. **System** follows the computer. **Light** and **Dark** stay the same whatever the computer uses. The choice is saved in this browser and also applies to the handbook. |
| Cards in Settings | Choose a board, select a card type, then select a field. Edit its label, description for the agent, icon, format or Markdown instruction reference. Add, remove or reorder fields and choose **Fill this field at step**. Choose the writer when the step has several agents. **Unassigned** leaves the field alone. Cards and Boards share a draft. Review the YAML in Boards, then publish to use it for new cards. |
| Memory | Choose a board and search its decisions by title, date, card, question or step. Create, edit or delete a decision. Every agent on that board is told to follow them. |
| Connections | [Connect a project](#connections-and-external-trigger-previews), test read access and see which rules use it. |
| Triggers | [Define and preview a trigger](#manage-workspace-triggers), then link it from a column. **Used by** shows published links and draft changes. |
| New job | **New job** on a selected board opens the **New job** page with that board chosen. The form creates a card in the column with the `dashboard` trigger. When the card says **Waiting for CLI**, select **Copy CLI command** and paste it into your agent CLI to take over. Tick the repositories or leave them unticked, and Kugg asks if the job needs one. With no checkout available, the form offers **Chosen in your CLI**. The picker is hidden when no enabled step can use Git. |
| Run log | In a card's **Runs & cost** tab, **log** next to a run opens what that agent did. Open it when a step failed or stalled. |
| Signals | Open **Insights → Signals** for the [live card map](#read-the-signals-map). It always shows every board in the workspace. Select a dot to inspect its connections, drag to pan, scroll or pinch to zoom and click the percentage to fit all boards. |

In **Board & skills**, each skill shows the agent and configured model preferences. **Inherit job model** means the model comes from the job or the agent tool's default. A box groups the members running in parallel or in sequence. A cross-board outcome connects to the selected step on the receiving board's row below. Select the handoff and choose **Follow to** to trace it. Shared destinations and cycles reuse the same board row. **Fit** shows the full network.

Open **Flow map** in the guide and select your board in the left menu. **Edit board** opens it in the board editor. Each numbered group shows a configured step. Skill nodes show the skills assigned to each agent in YAML. Select a skill to read its source. Agents without linked skills show their instructions file. Choose **Workflow routes** to see branches, returns and handoffs. The board lists each column file in display order. Select a step to see its agent instructions, referenced workspace skills, execution order, model choices, outcomes and approval rules, and what the board is for when the Board document references its purpose. Choose an outcome to trace its destination. The moving points show possible routes from the selected step. Drag the canvas to pan, scroll to zoom and choose **Fit** to see the entire board. Use **Explore agents** to follow connections from a step to its agents and their assigned workspace skills. Selecting a skill opens its source. **Workflow routes** returns to the workflow. The map is read-only. **Reload YAML** picks up local edits. If a file is invalid, the guide shows the error.

### Understand runners

A runner takes steps from the Kugg server and executes them on a computer. **Personal** runners handle work for their owner. **Team** runners take work assigned to the team. The harnesses listed on each card are the agent tools that runner reports, such as Claude Code or Codex.

**6 running** means the runner is handling six steps in this workspace. The card lists up to six of them with the job, the step and how long the agents have worked. A step can run several agents in parallel. Open **Jobs** for the details of a job. An online machine without work is **Idle**.

All runners default to unlimited steps and agents. To limit a manually started runner to three simultaneous steps, use `kugg runner --concurrency 3`. Its card then shows **2 / 3 running** when two steps are active in this workspace. Other workspaces can use the same runner.

**Connect a computer.** Run `kugg start` for a local server. To use a remote server, run `kugg server`, choose **Remote** and enable the personal runner. For a shared worker, see [Install a separate runner](runners.md#install-a-separate-runner) and use `--team`.

**No runner online** on a card means that the job cannot continue until a runner is back. On a local server the card shows the command that starts one. **Waiting for runner** means that one is online and has yet to take the step.

**Offline or waiting?** A runner stays online while polling or for two minutes after its last contact. Check that the computer is awake and run `kugg status` there to verify the server. If work stays queued, open [Health](#diagnose-a-queued-step) to check the required runner type, repository and harness.

### Read workspace health

Open **Health** to find out why a step cannot start. Checks cover the workspace. Select a row to read the explanation beside it, or immediately below it on a phone. Use the up and down arrows to change checks. The first warning opens automatically. Your selection stays open while the view refreshes.

Amber means the check found a problem. Green means the check found no current problem in the information it received. Gray means evidence is missing. Runner status refreshes every five seconds while this tab is visible. If the server cannot be reached, check the connection before trusting the queue. Use **Inbox** for decisions waiting for you and **Connections** for configured integrations.

### Diagnose a queued step

Read the job, step, harness and time in the queue. A team job needs a team runner. A personal runner cannot take it even if the right CLI is installed. If no runner matches, check the role, workspace access, checkout and CLI on the runner. A matching runner may still be busy. A step waiting for a target branch needs the preceding work on that branch to finish.

### Check runner availability

A runner is online while polling or within two minutes of its last contact. Compare running steps with the reported limit. Other workspaces can use the same slots. An online machine may lack the role or checkout a particular job needs. Open **Runners** for its active assignments.

### Check harness access

A harness is the CLI that runs an agent. Online runners report installed CLIs and may report sign-in status. Unknown means the CLI did not tell Kugg. If a runner reports signed out, sign in on that machine. If the latest attempt failed to connect, check that machine's access to the provider. Measurement support describes what the adapter can report, not what a run actually recorded.

### Check model requests

Compare the requested model and its source with the models reported by the latest attempt on each online harness. A rejection means the CLI could not use the requested model. Verify the model ID and account access on the runner. Missing model information leaves the actual model unknown. First activity measures time from launch to the first recorded activity. Medians separate the first attempt per harness in each job from later attempts. Counts in parentheses show how many timings were recorded.

### Check board configuration

Kugg lists boards that could not load and the configuration error for each one. Correct the reported file or reference and reload the board. A loaded board can still have work waiting for a runner.

### Read agent run history

Each mark represents one of the last 40 timestamped agent attempts in the workspace, oldest first. Tool runs are excluded. Select a mark to see the job, step, harness, time and model information. A red cross means a connection failure. An amber exclamation mark means the model was rejected. Gray means neither error was reported. It does not prove that the job succeeded. A retry can clear a current warning while the earlier error remains in history.

### Read the Signals map

The legend above the map identifies dots. The counters inside it explain the live activity. Open a job from **Jobs** or **Inbox** for its details. **Running cards** pulse out to the agent and back. Bug is red, Task turquoise, Issue orange and Story blue. Cards without a type get a temporary colour until classified.

A waiting card sends a one-way pulse through its column to its step or decision. A ring marks where it waits. Its state takes priority over its card type. A shared path can carry several colours. With reduced motion the paths stay lit.

| Signal | What it means | What to do |
| --- | --- | --- |
| Waiting for CLI · yellow | A new card needs a CLI to claim it. | Open the card and copy the takeover command. |
| Waiting for runner or PR · violet | A runner has yet to claim the step, or a pull request is pending. | Check **Runners** or the linked PR. |
| Needs you · amber | The board is waiting for an answer or approval. | Open the card to respond. |
| No contact · lime dotted line | The runner has not checked in for 30 seconds or its lease has expired. | Check the lease in the card. Only the server can release the assignment. A new check-in restores the active colour. |
| Stopped or interrupted · grey | Work has paused. | Check the last result before [resuming](#continue-on-another-computer). |
| Failed · red ring | A step failed. | Check the report before retrying. |

Finished cards, including Done, Merged and Rejected, stop pulsing immediately. The configured map remains visible. Dashed arrows between boards show configured transfers. Files light up when an agent reaches them.

### Start a job

A job is the work Kugg runs. Its card is how that job appears on the board, in the column of its current step.

1. Choose **New job** in the menu, on **Jobs** or on a board. Describe the request. Check the board, receiving column and repository if needed. Name an issue key or link in the text when there is one.
2. Attach files with the paperclip if they help.
3. Choose **Create job** or press Ctrl+Enter. If you have explicitly chosen a personal CLI, the same shortcut requests **Create & start**. **Jobs** opens and shows the new job. If creation cannot be confirmed, your text stays. Choose **Open Jobs** and check for the job before retrying.
4. For manual takeover, choose **Copy CLI command** and run it in a compatible agent CLI such as Codex in the target repository. A teammate with access to that workspace and repository can also take over. The card waits until someone starts it.

Here the text names the issue `SD-42` and no agent CLI is selected, so the job waits until someone starts it. A job from the dashboard pauses at every approval. To let one pass approvals configured as `unless-auto`, start it from the terminal with `--auto`. An `always` approval still pauses. **Board** appears below the request when several boards receive jobs, and **Repository** when the board has one attached. In the demo workspace the job enters **Orchestrator → Intake**.

[![New job for a truncated export row, with SD-42 named in the text](screenshots/new-card.png)](screenshots/new-card.png)

#### Attach files to a job

Add a screenshot, a PDF or a log when it explains the request better than words. On **New job**, choose the paper clip, drop files on the request or paste an image. Remove a file with its cross before you create the job. Afterwards the job shows its files under **Details**.

| Limit | Value |
| --- | --- |
| Types | PNG, JPEG, GIF, WebP, PDF and UTF-8 text (txt, log, md, csv, json, yaml) |
| Size | 8 MiB per file, 10 files and 20 MiB per job |

Every step gets the files, on any runner. The agent opens those it needs. The runner and the agent's model provider receive them, so leave out secrets. A model that cannot view images is told to say so in its report. Kugg does not add the files to your repository. They stay with the job when you archive it. An upload no job uses is removed after about a day.

From an agent CLI, name the file's path in `/factory`. The launcher uploads it with `kugg attach`. Your unfinished work in the folder can go along too. `/factory` shows it and asks before the job starts. With `kugg run` use `--own-work take` or `--own-work leave`. An image pasted into the chat has no path, so save it first or use **New job**. A link in the request stays a link. The agent can follow it only with web access and without a sign-in.

If live updates disconnect, the header shows the last successful refresh. Wait for reconnection before relying on the latest state.

### Sort jobs by tag

The type says what kind of work a job is, such as a story or a bug. A tag says what it is about, such as Security or Payments. A job can have up to ten.

| How the job came in | Where its tags come from |
| --- | --- |
| **New job** | The first step picks one or two when it decides whether the job is a story, bug, issue or task. |
| `/factory` or another agent CLI | Your agent picks one or two when it creates the job, or uses the ones you name. |
| Jira, Azure DevOps or GitHub | The labels of the ticket. A ticket without labels gets tags from the first step. |

The agent has read the request anyway, so this needs no extra run. It reuses names the board already has when they fit. Tags that come with the job are never changed. A job can end up without tags when no subject is clear, and that never holds it up.

On **Boards**, choose a tag above the columns to see only its jobs. Choose **All** to see every job again. A card shows two tags and the number of the rest. Tags only sort the board. They do not choose agents, routes or priority.

## Enterprise demo

A fresh **Demo Workspace** inherits the **Enterprise** template. Open **Boards › All boards** to see its four boards. To make your own copy, choose **New workspace › Start with › Enterprise template · 4 boards**. Leave **Inherit template updates** unchecked to keep your changes through upgrades.

Choose **Dark Factory**, **GitHub Factory**, **Bug Factory** or **UX Factory** for one board with its own intake. Standalone UX ends with an approved proposal. To send it to an existing delivery board, change the READY destination on Preview and feedback and keep the approval enabled. A standalone Bug Factory keeps diagnosis, repair, regression verification and PR review on the same board. Enterprise uses a shorter five-step delivery board with a single intake on Orchestrator. Removing a linked board requires redirecting its handoffs and preserving an entry trigger.

Open **Insights → Signals**. Follow the dashed arrows from **Orchestrator** to the three receiving boards. Zoom in on a board to inspect its steps.

Choose **New job**, or start a card from an agent CLI. Only **Orchestrator** accepts new cards. Its **Intake** checks scope, rejects duplicates and records the type. Supply a prefix such as `bug:` to set the type yourself. That same intake chooses the route. An unclear request pauses for an answer.

| Request | Where it goes | What the receiving team verifies |
| --- | --- | --- |
| `bug: The export truncates the last row` | Bug Factory → Diagnose | Reproduce the failure, show a failing regression test and verify the original trigger and a neighbouring case after the fix. |
| `issue: Export now uses twice the memory` | Bug Factory → Diagnose | Establish a baseline and repeat the measurement under the same conditions against an agreed target. |
| `story: Let API clients export selected rows` | Dark Factory → Plan | Define the user outcome and test each acceptance criterion. |
| `story: Add a screen to choose rows and a matching endpoint` | UX Factory → Design brief | Agree on a mockup, then send the same card to Dark Factory for the screen and endpoint. |
| `task: Expose an MCP tool or REST endpoint for export` | Dark Factory → Plan | Check inputs, permissions, responses and failure cases. |
| `Improve export` | Orchestrator → Needs you | Ask which interface and what outcome the owner wants before choosing a board. |
| `task: Update the export library` | Dark Factory → Plan | Specify the technical change and how to verify it. |
| `Add today's date under the README heading` | Dark Factory → Build & test | Check the agreed wording and examples. Independent review checks the same criteria on the published change. |

**Intake** can send a small, reversible task or story straight to **Build & test** with `DIRECT_BUILD`. It records the supplied acceptance criteria and verification method in `spec.md`. This includes decided wording changes. Unclear or risky work needs planning. The risk decision can require explicit owner approval even with automatic checkpoints.

**Bug Factory** asks for missing evidence before changing code. Elevated risk requires owner approval even with auto checkpoints enabled. After **Fix**, one read-only verifier checks the original trigger, a healthy case, required suites and any risk-based mutations. **CHANGES** returns the card to **Fix**. A verified correction enters **Dark Factory › Pull request** with its original worktree, specification, evidence and answers. The independent reviewer checks the trigger again against the published revision.

**UX Factory** develops a proposal for a planned interaction. A frontend in the repository alone does not trigger visual work. Existing defects still go through diagnosis. The [brief](../src/Kugg.Core/Boards/Skills/design/brief/GUIDE.md) records the relevant project rules, journey, states, sizes and constraints in `ux-brief.md`. The designer draws mockups with sample data, records the latest decisions in `ux-proposal.md` and keeps each revision’s images in `previews/`. Reviewers critique layout and behaviour before the [preview](../src/Kugg.Core/Boards/Skills/design/preview/GUIDE.md). The product stays unchanged.

A question can show a card-local PNG on a separate Markdown line such as `![Before at phone width](previews/before-390.png)`. Save the file in the card’s `previews` directory. Use a unique filename for each revision. The dashboard resolves the current card and accepts only local PNGs up to 8 MiB.

Open the card under **Needs you → Conversation**. Select an image for full size. Use **Request changes** to explain what to revise. The designer updates the proposal and returns it for another decision. Auto cannot skip approval. Write your feedback and choose **Approve** to accept the displayed version. Enterprise passes the same card, images, feedback and notes to **Dark Factory → Plan**. The writer turns the approved design into acceptance criteria. **Build & test** implements and checks the screen and any supporting endpoint. Standalone UX shows the result under **Approved**.

[![Comparison in the decision on a UX card](screenshots/ux-preview.png)](screenshots/ux-preview.png)

```mermaid
flowchart TD
    Intake -->|BUG or ISSUE| Diagnose
    Diagnose --> Fix --> Verify --> PR
    Intake -->|STORY or TASK| Spec["Dark Factory Plan"] --> Build["Build & test"]
    Intake -->|ASK| Clarify["Owner clarifies scope"] --> Intake
    Intake -->|DIRECT_BUILD| Build
    Intake -->|UX| Brief["Design brief and project rules"] --> Refine["Revise mockups and notes"]
    Refine --> Inspect["Visual and interaction critique"]
    Inspect -->|CHANGES| Refine
    Inspect -->|PASS| Preview["Independent preview check"]
    Preview -->|CHANGES| Refine
    Preview -->|READY| Decision{"Owner reviews mockups"}
    Decision -->|Request changes| Refine
    Decision -->|Approve| Spec
    Build --> PR --> Review
    Review -->|CHANGES| Build
    Review -->|PASS| Merge
```

**Dark Factory** has four work columns and six steps. **Plan** confirms the criteria. **Build & test** starts behaviour changes with a failing test, implements the change, updates documentation and verifies the result. **Pull request** opens or updates the same PR. **Review** runs five agents in parallel for code, security, tests, observability and Code Health. **Review decision** reads all five reports, checks each criterion and requires that Code Health found nothing that stops the change, and the necessary approvals. **Merge** verifies the exact revisions. For local Git the PR report identifies the branches without opening a hosted PR. The PR and merge skills also support Azure DevOps. A change request goes back through Build, publication and review. Use **Needs you** for unanswered questions.

**Build & test** applies the assigned test checks every time. The task and the actual diff determine which other guides to open. Changing an endpoint and its form can need API, UI and UX guidance together. A change to a README still needs its examples and links checked. Elevated risk calls for mutation checks. All mandatory repository checks still apply.

**Review** assigns each specialist a distinct question. Code checks design and affected user journeys or performance. Security checks access and data boundaries. Test checks whether the tests catch realistic faults. Observability checks how an operator would detect and explain failures. Code Health assesses the entire repository. Problems from before the change lower the score but do not stop it. After a correction all five review the new revision again.

For read-only Copilot assignments with a choice of outcomes, the runner accepts a completed final response with the outcome ID on its first line and the report below. It writes the two assigned files. A tool result or an incomplete reply cannot supply the outcome.

The packaged Code Health skill declares `reportProcessor: repository-score`. On the three built-in CLIs, the agent returns evidence for each changed checkout. The runner feeds the evidence to a private copy of the bundled scorer over standard input. The board assignment specifies the outcome IDs and whether earlier problems block delivery. The scorer rechecks the assignment, plans, file coverage and revisions before producing a combined result. An agent can ask for missing input. Its own grade cannot replace the score. Your edits to the skill's `SKILL.md` and `checks.md` apply. If the job's copy has other scorer scripts than the runner, the step stops before any agent starts and names the files. [Reusing the reviewer](../src/Kugg.Core/Boards/Skills/review/repository-health/GUIDE.md) describes the contract.

A primary skill can declare `revisionHeading` to validate an ordered list of source IDs on that line. A malformed claim triggers the existing one delivery retry. The check covers the heading only. When the original outcome calls for approval, correcting the report must preserve that outcome on the same visit. A conflicting replacement stops delivery. Reviewers must verify the live targets, policies and evidence separately.

**Review decision** owns the independent acceptance checks. It compares all five reports with the same revision, verifies cited evidence and investigates gaps or disagreements. Duplicate findings keep their references. If a question blocks a decision, the card asks you and keeps the known corrections visible. Otherwise unresolved corrections go back to Build. Missing or stale evidence cannot pass.

These boards perform real work when run with an agent. To explore the routes without changing a repository, open **Guide › Flow map** or use a demo card in the board editor.

## Default board routes

In the standalone Dark Factory template, a new card enters **Intake**. Intake sends a small, reversible change straight to **Implementation** when the card already specifies the expected behavior and how to verify it. Intake records those criteria in the card’s `spec.md`. A card that needs specification visits **Specification** and **Prepare** first. An independent critic checks [readiness](../src/Kugg.Core/Boards/Skills/review/readiness/GUIDE.md) against the repository. A gap returns to the author, who updates `spec.md` and the matching criteria for Build and verification. A missing owner decision pauses the card. Both paths use the same checks, review rules and merge steps. **Tests & scans** sends a change that touches only documentation, text or images straight to **Pull request** and then to **Text change health**. This skips mutation tests, acceptance, specialist review and documentation. Code Health still reads the full repository. Enterprise sends text changes through **Build & test**, **Pull request** and **Independent review** with the same acceptance criteria as other changes.

**The pull request comes before the review.** As soon as the checks and Acceptance pass, **Pull request** pushes the branch and opens a draft. Every reviewer then reads the same published revision, and a colleague can take over from it. Corrections go back to **Implementation** and update the same PR. The review decision keeps one comment on the PR with its result. When the review has passed, **Approval** marks the PR as ready, so required checks and reviews at the host can start. Low risk goes on to **Merge** without a person. A host or plan without drafts gets an ordinary PR.

Acceptance and Bug Factory's Verify choose a review scope for the entire change **after** verifying the requirements on the tested commit. **Pull request** passes that scope on. Previous evidence sets a minimum risk. Missing mandatory proof sends work back for correction.

Every scope includes an independent **Code Health** reviewer alongside the change reviewers below. It checks all committed production and test code. New code is measured against all existing code and the architecture, so a copy of something that already exists counts as new. Only problems the change introduced or made worse send the card back. Older ones are listed in the report and the review decision, so you can start separate jobs for them. See [the review guide](../src/Kugg.Core/Boards/Skills/review/repository-health/GUIDE.md). The reviewer uses Python 3.9+ to calculate the score and create a Markdown report. A problem that stops the change returns the card to Implementation and Tests & scans. Incomplete evidence requires an owner decision. A pass clears only this reviewer. A board that wants 10/10 for the whole repository removes `--since-base` from the Code Health instructions.

The runner owner can provision a dedicated Python environment with the [analyzer requirements](../src/Kugg.Core/Boards/Skills/review/repository-health/requirements.txt) before starting a job. Make its interpreter available as <code>python3</code> on the runner path. Check availability with isolated Python. Use `--details` for all measurements, including complexity and cohesion. Read unsupported formats directly. For local verification run `python3 -I -B tools/test-repository-health.py` and `python3 -I -B tools/test-review-reuse.py` from the Kugg root. Each review needs evidence per source file and a reason per exclusion. The scorer validates the records. Independent inspection is still needed to check the conclusions.

Review uses `--plan` to measure the whole tree locally. Every included file requires fresh evidence on the reviewed commit. Earlier findings remain visible for verification. See [review history and storage](../src/Kugg.Core/Boards/Skills/review/repository-health/GUIDE.md).

| Outcome | When it applies | Change reviewers |
| --- | --- | --- |
| `ROUTINE` | Contained, reversible work with ordinary risk and no specialist requirement | One reviewer checks behaviour, callers and regression coverage. |
| `SYSTEMS` | Risk confined to storage, concurrency, retries, recovery or a compatible API change in one subsystem, with a successful independent challenge and negative control | Two reviewers separately check design and failure coverage. |
| `PASS` | Sensitive, broad, uncertain or other changes outside those scopes | Security, code, tests and observability reviewers, plus UI and UX when configured. |

All reviewers finish before the decision agent reads their reports. It combines duplicate findings, checks each correction again in the code before it costs a rebuild and asks about unresolved questions while keeping any required corrections. With no open questions, it sends defects back for repair or advances the card when all checks pass.

A reviewer can return `BROADEN` to call in the full group. A concrete correction takes precedence. Approval checks that the actual review covers the highest credible risk. These rules live in the shipped YAML and skills. Other boards choose their own outcomes and routes.

```mermaid
flowchart TD
    Intake -->|DIRECT_BUILD| Build["Implementation"]
    Intake -->|ACCEPT| Spec["Specification"]
    Intake -->|REJECT| Decline{"Owner decision"}
    Decline -->|Answer| Intake
    Decline -->|Archive| Rejected([Archived])
    Spec -->|READY_TO_BUILD| Prepare
    Spec -->|OWNER_APPROVAL_REQUIRED| Owner{"Owner decision"}
    Owner -->|Approve| Prepare
    Prepare -->|PASS| Build
    Prepare -->|CHANGES| Spec
    Owner -->|Request changes| Spec
    Build --> Checks["Tests & scans"]
    Checks -->|FAIL| Build
    Checks -->|DOCS_ONLY| PR["Pull request"]
    PR -->|TEXT| TextHealth["Text change health"]
    TextHealth -->|PASS| Approval
    TextHealth -->|CHANGES| Build
    Checks -->|PASS| Acceptance
    Checks -->|HIGH_RISK| Mutation["Mutation tests"]
    Mutation -->|FAIL| Build
    Mutation -->|PASS or UNMEASURED| Acceptance
    Acceptance -->|CHANGES| Build
    Acceptance -->|ROUTINE, SYSTEMS or PASS| PR
    PR -->|ROUTINE| Change["Change review + Code Health"]
    PR -->|SYSTEMS| Systems["Systems review + Code Health"]
    PR -->|FULL| Review["Full review + Code Health"]
    Change --> ChangeDecision["Change review decision"]
    ChangeDecision -->|BROADEN| Review
    Systems --> SystemsDecision["Systems review decision"]
    SystemsDecision -->|BROADEN| Review
    ChangeDecision -->|CHANGES| Build
    SystemsDecision -->|CHANGES| Build
    ChangeDecision -->|PASS| Docs
    SystemsDecision -->|PASS| Docs
    Review --> ReviewDecision["Review decision"]
    ReviewDecision -->|CHANGES| Build
    ReviewDecision -->|PASS| Docs["Documentation"]
    Docs -->|UPDATED| Checks
    Docs -->|UNCHANGED| Approval
    Approval -->|CHANGES| Build
    Approval -->|WAITING · 15 min| Approval
    Approval -->|APPROVED| Merge["Merge · one per target"]
    Approval -->|UPDATE_REQUIRED| Refresh["Refresh clean branch"]
    Refresh -->|REFRESHED| UpdatedHealth["Refreshed branch health"]
    UpdatedHealth -->|PASS| Approval
    UpdatedHealth -->|CHANGES| Build
    Refresh -->|RECHECK| Recheck["Integration checks"]
    Refresh -->|CONFLICT| Update["Update card branch"]
    Approval -->|CONFLICT| Update
    Merge -->|CONFLICT| Update
    Merge -->|UPDATE_REQUIRED| Refresh
    Update -->|RESOLVED| Rebuild["Verify conflict resolution"]
    Rebuild --> Recheck
    Recheck -->|FAIL| Rebuild
    Recheck -->|HIGH_RISK| Mutation
    Recheck -->|PASS| Acceptance
    Update -->|ASK| Owner["Needs you"]
    Merge -->|REVIEW_REQUIRED| Approval
    Merge -->|MERGED| Merged([Merged])
    Merge -->|BLOCKED| Decision{"Owner decision"}
    Decision -->|Retry| Merge
    Decision -->|Request changes| Build
```

Diamonds show owner decisions on routes. An agent can also ask a question during a step. The **needs you** badge marks a question. The card moves to **Needs you** and resumes when the owner answers.

**When Review returns work**, each reviewer describes the location, consequence, expected correction and verification in their report. Code Health follows the same responsibilities across revisions and distinguishes existing, introduced, worsened and reopened risks. A finding first seen today can be older. A risk with unknown history counts as new.

The [builder](../src/Kugg.Core/Boards/Skills/workflow/build/GUIDE.md) reads all the reports from the returning visit. For a behaviour change, the builder runs a failing test first, implements the change and simplifies with the test passing. A rename or other cleanup starts with passing coverage. Each correction is linked to its verification. After two failed corrections of the same fault, the implementer tests a different explanation before editing again. Tests & scans verifies the build and results. [Acceptance](../src/Kugg.Core/Boards/Skills/workflow/acceptance/GUIDE.md) independently chooses a case that distinguishes correct and faulty behaviour.

Open **Edit board → Routes** for the current draft or **Guide → Flow map → Workflow routes** for the saved board. Select **Intake** to see its outgoing arrows and their conditions. Select **DIRECT_BUILD → Implementation** to follow the shortcut. **Download README** exports the selected board’s configured steps and routes as Mermaid.

## Read the boards from an agent CLI

The dashboard also serves the boards over MCP at `http://127.0.0.1:5171/mcp` while it runs. Run
`kugg` once and choose which of Claude Code, Codex and GitHub Copilot CLI to connect to `/factory` and the
auto-starting `kugg mcp` bridge — or add the HTTP endpoint by hand:

| CLI | Add the server |
| --- | --- |
| Claude Code | `claude mcp add --transport http kugg http://127.0.0.1:5171/mcp` |
| Codex | Under `[mcp_servers.kugg]` in `~/.codex/config.toml`: `url = "http://127.0.0.1:5171/mcp"` |
| GitHub Copilot CLI | `/mcp add` in a session, type **HTTP**, URL `http://127.0.0.1:5171/mcp` |

Run `kugg checkout` in the same folder as your chat. A project with no remote uses the absolute Git root, including from subfolders. Outside Git the repository and branch are empty. With external runners, `list_workspaces` shows workspace membership and `runner_status` shows runner availability. If your project is missing on your personal runner, run `kugg checkout --register` there. It writes only to the registry for the selected local or approved remote runner. For a standalone runner use `kugg-runner register <git-root>` in its environment. The launcher checks the chosen workspace before starting a card. If the project is missing, it asks whether to add it to that workspace. Declining leaves the workspace unchanged and creates no card. After approval, an administrator can use `attach_repository` with `confirmed: true` and either a server `path` or the online runner’s `runnerRepository` identity. Runner links have no server path. Use **Settings → Overview → Repositories → Remove** or `detach_repository` to remove a link and keep the checkout and existing cards.

| Tool | What it returns |
| --- | --- |
| `list_workspaces` | Workspaces and their attached repositories. The bundled `/factory` asks you to choose a workspace when several are available, then a board. Outside Git it starts without a repository and relays the question when a step needs one. |
| `list_boards` | Every board: its ID (`<workspace-id>/<board-id>`), repository, name, first work step, columns with their steps and triggers, and how many cards are in each stage. |
| `list_cards` | The cards on one board, newest first, with the question a card waits on. |
| `get_card` | One card: request, stage, note, branch, the actions it allows, its latest events and its report files. |
| `get_insights` | Costs, tokens and flow for one board or all visible boards. A card moving between boards counts once. |
| `get_step` | One step, including disabled status and the outcome followed while disabled: its agents with their models, skills, and where each outcome routes the card. |

If `list_cards` or `get_insights` reports a read error, check the named board even when viewing a different board in that workspace. Incoming cards stay in their original store. Retry once it is readable.

With `create_card`, `take_over_card`, `wait_card`, `answer_card`, `resume_card` and `stop_card`, the CLI starts, follows and answers cards directly over MCP: `/factory` creates the card and a worker runs its steps just as it would for a card started from Jobs. The session can be closed at any time and the card keeps running. While open, `/factory` calls `wait_card`, which streams live progress via MCP `notifications/progress` and returns step summaries, questions and the final result right in chat — no `curl` command and no separate terminal needed; you can also answer on the dashboard. See [Kugg over MCP](mcp.md). With another `--port`, use that port in the URL. Only this machine can connect, and a web page from another site is refused.

## What do I configure in YAML?

Open **Handbook → Edit YAML by hand** for a complete workspace and examples of all nine document kinds. Run `kugg lint .` inside the workspace folder or pass its folder or `workspace.yaml` path. From a repository root the command checks workspaces in `.kugg/workspaces/`. To check a standalone agent, pass its `agent.yaml` or a folder where that is the only YAML file. The command checks local files without publishing or starting the server. It exits with 0 on success or 1 on a failed check. Correct the first reported problem, repeat the check and restart the server to reload your files.

If a workspace fails to load, look for the warning on the Workspaces page or in **Settings → Overview**. Fix the original YAML file. A generated path such as `./steps/triage.yaml` refers to the Step document with ID `triage`. Keep `repository` inside the Step spec. A Board spec containing that key fails validation.

| What you want | What you configure | What the engine or guide supplies |
| --- | --- | --- |
| Ask before moving a card | Put `approval` on the relevant route. Set `mode: always` and optionally `question`. | When that outcome is selected, the card waits with the question. **Send answer** saves the reply and continues to the route's `to`. |
| Offer a way to send work back | Set `approval.onRework` to a step ID on the same board. | **Request changes** sends the feedback to that step. |
| Let an agent ask a question | Nothing. | Any agent can return `ASK` instead of an outcome. The card waits with the agent's question, and the answer resumes the step that asked. |
| Resume or cancel an interrupted run | In the waiting column’s YAML, include `stopped` in the column's `states` to choose where it appears. | The engine supplies the valid actions for the card. Renaming the column keeps those actions available. |
| Test a route before running a job | Use the existing `start`, `routes` and `approval` fields. | **Test a job** in the board editor moves a demo card through the draft. **Test this board** in the flow map does the same on the published board and follows handoffs to other boards. |
| See which skills were configured when a job ran | Assign the agent's primary `skill` or add to its `skills` list. | The job records the board version it ran on. The inspector combines that version with recorded visits, outcomes and reports. |

## Test a route on your board

In the board editor, choose **Test a job**. A demo card starts where a card from the dashboard enters (the column with the `dashboard` trigger) and is drawn on the board as a real card, with its path. Choose the outcome its members return at each step; a route that asks you shows the question, and **Request changes** follows `onRework`. The test reads the draft, so you can test a change before you publish it. The card stops at a handoff to another board.

To test the published board and follow handoffs, use the flow map:

1. Select your board and click **Test this board**. The demo card starts in the column with the `dashboard` trigger. **Use automatic approvals where allowed** lets you test an `unless-auto` route. An `always` route still pauses.
2. Pick a declared outcome at each step. In the [sensitive handoff example](#let-simple-jobs-proceed-and-stop-on-risky-ones), choosing `SENSITIVE` displays the configured question. **Request changes** returns the demo card to `check-issue`. Choose `SENSITIVE` again and **Continue** takes it to `handoff`. The demo card's history shows both paths.
3. Choose an outcome that sends the card to another board. For example, `to: workspace/brownfield/review` takes the demo card directly to `review` on the Brownfield board. **Exit test** returns to your original board.

You supply the outcome that a live agent would return. This tests the YAML routing without spending tokens, running checks, creating a job or merging code.

## Compare a step with a real job

Select a step and switch **Configuration** to a job in the inspector. **Configuration** reads today's workspace files. The job view reads the definition saved for that job and lists recorded runs, models when reported, visit reports and routing events. A referenced skill tells you what the saved instructions pointed to. Open the visit report to read what the agent reported doing.

If Review shows **No recorded visit to this step**, look at **Last recorded step on this board** and **Job status**. A cancelled job whose last step was the checks never produced a Review report.

A board made from the template gets a README with a Mermaid flowchart, stages, agents, skills and routes. After editing or copying a board, select it in the guide and use **Download README** for a fresh snapshot. The interactive link requires the local dashboard, while the snapshot can be read offline.

Open this handbook from a terminal with `kugg dashboard` and select **Guide**. Use `kugg --help` for the options.

| What do you want to do? | Start here |
| --- | --- |
| Understand what the engine does and what the files do | [How the pieces fit](#how-the-pieces-fit) |
| Build your first board and follow a card through it | [Create or copy a board](#create-or-copy-a-board) · [Build a board that asks for help](#build-a-board-that-asks-for-help) |
| Create or change a board without writing YAML | [Edit a board in the dashboard](#edit-a-board-in-the-dashboard) |
| Change the layout, colors or progress line | [Board and column fields](#board-and-column-fields) · [Choose an icon](#choose-an-icon) |
| Add a skill, pick models or run several agents | [Step and agent fields](#step-and-agent-fields) · [Add a reviewer to Dark Factory](#add-a-reviewer-to-dark-factory) |
| Skip a step, send work back or ask a person | [Route and approval fields](#route-and-approval-fields) |
| Change the checks, the acceptance rules or what approval means | [How the Dark Factory board is configured](#how-the-dark-factory-board-is-configured) · [Board settings](#board-settings) |
| Check a change or diagnose a misplaced card | [Try a board change](#try-a-board-change) |

## Open the default board

With the standalone Kugg CLI (`Kugg.Cli`), run `kugg dashboard` to open Workspaces. Start Docker or Podman first. The CLI starts the local server in a container and runs the worker separately on your computer. Running `kugg` alone opens the command menu.

```powershell
kugg dashboard
```

### Switch between your container and a team server

1. Run `kugg`, press **↓** and select **server → Remote**. Enter the team's HTTPS address, for example `https://kugg.example.internal`.
2. Decide whether this server can run jobs on your computer. Only allow this if you trust everyone who can reach it. **No** still gives you the dashboard and MCP.
3. Choose **dashboard**. The next time you open it, Kugg uses the saved server. The standard `/factory` setup follows the same choice. Reopen an existing agent session after first installation.
4. To change permission, open **server** and choose **Enable personal runner** or **Disable remote personal runner**. Choose **Local** to return to your container. Active steps finish on the original server.

The shortcuts are `kugg dashboard https://kugg.example.internal` and `kugg dashboard local`. See [personal runners](runners.md#choose-where-your-personal-runner-works) for checkout registration and live status.

Select the version beside **Kugg** to open **About Kugg**. Check the server address and version before comparing two dashboards. **External runners only** means a separate runner must pick up the work. **Built-in runner enabled** means this server can also run jobs itself. The number in the header belongs to the server. Check your installed CLI separately with `kugg --version`.

Run `kugg init` from any folder to choose which agent CLIs get the bundled `/factory` chat skill and MCP. Select a connected CLI to connect it again. `kugg init --cli claude` skips the question and `--cli all` takes every installed CLI. `kugg init --remove claude` removes Kugg's MCP entry and unedited `/factory` files from that CLI. Kugg remembers the choice, and `kugg dashboard` restores a chosen connection that has gone missing. Without a terminal, `kugg init` uses the saved choice or every installed CLI. Reopen the agent session afterwards. The launcher installs before the server check. Use `kugg init --no-start` to configure MCP offline. Explicit setup backs up changed files it cannot verify. Automatic refresh preserves local edits and backs up a legacy launcher when only its guide has a valid receipt. The container stores cards in a named volume. Existing native workspaces stay on disk and need a separate migration. For storage and native access, see [Architecture](architecture.md#the-server-in-a-container). Use `kugg down` to stop the local CLI server. Boards and cards stay on disk.

Open `http://localhost:5171/` unless you chose another port. Each workspace owns its boards. Two workspaces can use the same board key. For example, `demo-workspace/dark-factory` and `support/dark-factory` identify different boards. Use the full ID in CLI commands and MCP calls. A local workspace created empty stays empty until you add a board.

## Create or copy a board

Select a workspace on the start page, then choose **Settings › Overview › New board**. Start empty or choose Dark Factory, GitHub Factory, Bug Factory or UX Factory. Give the board an ID unique to that workspace.

A containerized server stores the board on its volume. Creating a board in the dashboard does not require access to your checkout. Use `/factory` from a connected agent CLI or start a card from **Jobs**.

[Build your first board without Git](#build-your-first-board-without-git) or [set up GitHub Factory](#github-factory).

### Build your first board without Git

Make a **Discovery** board that turns customer notes into a recommendation. You need a workspace and two steps. Both can stay in one column. No repository, GitHub account or YAML is needed.

1. Choose **New workspace → Global → Empty workspace**, or open a workspace you can edit. Go to **Settings → Boards → New board**. Name it **Discovery**, keep the suggested ID and select **One step and its end states**. Choose **Create board**.
2. Select the **Work** step. Leave **Repository** at **None · job folder**. Replace **Task instructions** with “Read the notes on the card. List the problems customers reported and quote the evidence for each. Flag anything that needs clarification.” Set **Result name** to **Research notes** and keep the text format.
3. In the same column choose **Add step → Agent**. Name it **Recommend**. Set **Repository** to **None**. In **Task instructions**, write “Read Research notes. Recommend one change, explain which evidence supports it and name the biggest uncertainty.” To reuse your own method, [assign a skill](#assign-skills-and-edit-their-source) under **Members**.
4. In **Recommend → Inputs → Use result from**, choose **Research notes**. The input selects the evidence. Check that **Work → Routes** shows **Next step → Recommend** and that **Recommend** leads to **Done**.
5. For a human decision, check **Require my approval before continuing** on the final route. Choose **Always** and send change requests back to **Recommend**. The decision belongs to this route. You can use the same skill elsewhere without the pause.
6. Select the **Work column** and enable **Dashboard** under **Triggers**. Confirm that **Work** is the first step in that column. Choose **Test a job** to trace both approval and rework. This previews routing without calling an agent or opening a PR. Choose **Publish → Yes, publish**. Existing cards keep their original board version.

When you are ready for real work, choose **New job** on **Discovery** and include the notes in the request. A connected runner and a working agent CLI are needed for agent steps. Open the card’s **Files** to read the reports. If the board is missing from New job, check the Dashboard trigger and publish the draft.

**Other uses.** For a UX proposal, have Work produce a brief and Recommend compare two designs. For an analysis report, use **Combine reports** to collect selected results without another agent call. A runner action needs all selected results on every route that reaches it. For a code change, see [GitHub Factory](#github-factory).

### GitHub Factory

Choose this board for one trusted GitHub repository. Connect the repository, [configure your personal runner](runners.md#enable-the-github-pull-request-action) with gh and enable strict branch protection. The runner needs separate permission for PR creation and merge.

1. **Confirm requirements** preserves a complete request in the assigned fields and copies those sections to `spec.md`. This step supplies the criterion IDs used at merge. Fill in missing details only when needed. Risky work waits for an owner decision.
2. **Build & test** writes a failing test before changing behaviour. It implements, updates examples and documentation, runs required checks and verifies each criterion. Text uses the same step. Include mutation checks for elevated risk.
3. **Open PR & check CI** uses the published branch and returns the PR and CI evidence. The board selects `github-open-checked-change`. Pending checks return here after five minutes without a model call. With Auto, a confirmed failure returns to Build for diagnosis on the same branch. Manual runs ask first. Build allows one automatic correction. Another correction requires your decision. A cancelled, timed-out or indeterminate check needs a decision. A failure by itself never proves a code defect. Only PASSED reaches Review. The original `github-open-change` remains available for boards that choose their own timing.
4. **Review** runs the code, security, test, observability and Code Health agents in parallel on each revision. Each reports its own findings and questions. The decision waits for all five.
5. **Review decision** reads every report and checks the live PR and each criterion, including that Code Health found nothing that stops the change, unresolved feedback and required approvals. Corrections go back to Build on the same branch. The next review must cover the new revisions. If CI has restarted, `CI_PENDING` returns to the PR action. Use ASK for pending human reviews.
6. **Merge** checks the receipt, the independent decision and the named Build evidence against the agreed criteria. It rechecks required CI results and strict branch protection, then verifies both parents of the merge commit. The GitHub actions use no model. If the target moved or the branch must be updated, nothing is merged in that repository and `STALE` returns the card to Build on the same branch. This uses the automatic correction that Build allows. The next one requires your decision. Other failed operations leave the card stopped for inspection. After a lost or late response the change may already be merged. Resume to reconcile the same PR. Changed revisions require fresh verification.

7. **Check merged revision** reads required checks on the actual merge commit using the **Verified merge** result. A pending check waits five minutes. A failed or unreadable check goes to Inbox for investigation and a recheck, even with Auto checkpoints. Check the comparison with the previous target. A failure alone does not establish a regression. Both CI loops ask for a decision before a thirteenth visit. If your repository only runs CI on PRs, configure checks on the target branch or explicitly change this board's route after Merge. For a job in several repositories it also checks the merge of a repository that was delivered before another had to be verified again. An unanswered question here concerns a change that is already merged. The board records verified delivery on PASSED.

**Timing.** In Details and Runs, a time beside a reported phase measures the interval until the next label in the same attempt. An omitted or delayed label can hide or extend an interval. Review requests labels around the repository assessment. Cost remains at attempt level.

**Inspect the evidence.** The supplied Build and Review assignments each write one table headed `## Build evidence <source SHA>` or `## Review evidence <source SHA>`, using the full commit ID. Include one row per scenario with columns `AC`, `Result` and `Evidence`. Use `pass`, `fail` or `unverified` and a concrete observation. The reviewer starts a passing decision with `Approved: <source SHA> <target SHA>`. The GitHub merge action with three inputs requires unique passing rows and nonempty evidence in both reports for every scenario on the card. A human or independent reviewer still has to judge the evidence. Two-input custom actions retain the PR receipt and decision contract. Enterprise can receive fixes directly at publication and carries their verification through the PR skill.

**Try a decision safely.** Set **When to ask** to **Trial** on the route leading into the operation you want to check. The current step runs. The card shows the proposed destination and waits even with Auto checkpoints. To try the merge decision, put Trial on the incoming route to Merge. Setting it on the outgoing route would pause after the merge.

**Wait for CI without a model.** Add **Check GitHub CI** and select the PR action's named result. Route the preceding step to it and choose where each outcome leads. Use a delayed self-route for PENDING, inspect FAILED and UNKNOWN, and continue only on PASSED. For a check after delivery use the named Verified merge result. This optional action uses the [runner permissions](runners.md#enable-the-github-pull-request-action) of its input. It never reverts code.

The standalone **Dark Factory** remains an advanced alternative with separate checks, specialist reviewers and provider-neutral PR preparation.

### Workspaces own the boards

Choose **New workspace › Guide me** for help setting up a workspace. The guide keeps the name and storage you entered. **Back to form** takes you back to the manual options, including opening or copying a workspace.

- **Use templates** lets you [choose one or more factories](#templates-and-updates) and review how jobs move before you create the workspace.
- **Build my own factory** creates a workspace and opens **New board** with one editable step. Cancel to leave the workspace empty.
- **Empty workspace** opens Overview. You can add boards later.

**Settings › Overview › Guide me** reopens the setup checks for an existing workspace. An empty workspace opens **New board** instead. Check which boards need a repository, which runners are online and which tools report a sign-in. **Check again** refreshes this information. Unknown means the runner has not confirmed the status. Choosing a runner when connecting a repository checks that it has that checkout. Other eligible runners can still run jobs.

**New job** opens the job form. You choose when to submit it. The guide does not run agents or verify job-specific permissions.

**Edit board** on a board in **Settings › Overview** opens the same editor as **Settings › Boards**. With one board the editor uses the full width and **New board** is in the toolbar. With several boards the editor’s sidebar lets you switch boards and drag them to change their order.

Choose **New workspace › Storage** on the start page. The **GLOBAL** or **REPO** badge shows where the workspace comes from.

- **Global · on this machine** is the default. Definitions live in `<factory-home>/workspaces/<id>/`. You can connect several repositories.
- **Repo · create in a Git repository** requires the absolute path to the main checkout on the machine running Kugg. Use an unassigned checkout or remove it from its previous workspace first. Kugg writes the workspace to `<checkout>/.kugg/workspaces/<id>/`. Its boards can use only this checkout for repository work. If you enable template updates, they write files in this checkout.
- **Repo · open existing workspace** takes the full path to that workspace folder, including the ID. Use it after cloning the repo on another machine. The ID must be free on that machine.

Kugg remembers the folder in a local registration and never scans your repositories for workspaces. To share the factory, commit its YAML, skills and generated `.gitignore`. Kugg rebuilds `.boards/` from the definitions. Cards and reports stay in the server's factory home. **Settings › Overview › Disconnect** removes the local link and leaves files in the checkout intact. After moving a checkout, disconnect the old path and open the new one. Card history is tied to the original path.

### Connect a repository

1. Open a global workspace and choose **Settings → Overview → Add repository**.
2. For **Online runner**, enter the exact identity from `kugg checkout` on a runner available to this workspace. For **Kugg server**, enter the absolute path to a checkout or a folder inside it on the server.
3. Check the workspace name before adding. A checkout can belong to one workspace at a time. Adding one that belongs to another global workspace moves its link.
4. Check the path under **Repositories**. Choose **Remove** to detach the link and leave the checkout on disk.

A repo workspace already uses its own checkout. For a step that only analyzes ideas, select **Repository → None** on that step.

### Remove a workspace, board, agent or card

Choose the item, check its ID or folder in the dialog and type the displayed name exactly, including capital letters and spaces. Archiving a job needs no typed name. **Cancel** or **Escape** leaves everything as it was. The dialog stays open while Kugg works and shows any problem there. The server checks the confirmation again. Stop active runs first.

- **Workspaces** and **Settings › Overview** offer **Delete** for a global workspace and **Disconnect** for a repo workspace. Both pause schedules. Kugg archives a global workspace and reserves its ID. Reopen a disconnected workspace with **New workspace › Repo · open existing workspace**.
- **Delete board** appears next to **Edit board** and in the board inspector. Kugg archives the board, cards and draft, removes the board from the manifest and removes its definitions from the workspace YAML. In a repo workspace, review the resulting Git diff. Remove incoming handoffs and resolve cards shared between boards first. Deleting an inherited board stops updates for that board, and later starts leave it out. When a template update replaces another inherited board, check its handoffs again, because the packaged routes can lead to the deleted board. To bring it back, select it again under **Edit workspace**. The other boards keep their own settings.
- **Agents › Delete** removes the agent, its schedule and its run history from the list. You can also delete it in the agent editor.
- Open a job and choose **Archive job**. Read it later under **Jobs › Archived**. Its job files, branch and worktree stay on disk. Kugg keeps old job numbers reserved.
- **Delete column** and **Delete step** in the board editor are draft changes. The editor refuses while something still points there, such as a route, an input, a card field or another board. It lists each place with a button that opens it. The column for waiting, failed, stopped and cancelled jobs stays until another column shows those states. If jobs are in the deleted column or can still reach it, publishing names them and archives them after you confirm. Stop a job that an agent is working on first.

Kugg has no undo button for archived items. **Delete instruction file** in the board editor is a draft change. You can discard it before publishing. Replace any remaining references to the file before you publish.

### Templates and updates

In **Guide me**, **Enterprise** installs four linked boards. Review the destinations before creating the workspace. **Choose individual factories** installs each selected board with its own intake. For example, UX Factory can finish after approval and Bug Factory handles its own delivery. Selecting both creates no handoff between them. The update choice applies to all selected boards at creation. Use **Edit workspace** to change which boards follow updates later.

Under **New workspace › Start with**, choose **Enterprise** for the four-board workflow used by the demo or **Dark Factory**, **GitHub Factory**, **Bug Factory** or **UX Factory** for a single board. To start without a template, choose **Empty workspace** or **Copy an existing workspace**. A copy of another workspace is always independent.

| Inherit template updates | What happens when Kugg starts |
| --- | --- |
| Off (default) | Your workspace owns the copy. Kugg loads your files and keeps your edits. |
| On | Kugg replaces a board's definition when its packaged version changes. Local edits to that inherited board can be lost. |

Choose a board in **Settings › Overview** to see whether it is **Inherited** or **Independent**. In **Edit workspace**, uncheck a board to keep its current version. For example, uncheck **Bug Factory** to customize it while **Orchestrator** and **Dark Factory** still receive updates. Clear **Inherit template updates** to keep all boards as they are. When you change templates, **Save workspace** installs the selected boards immediately and refreshes the list. Confirm replacements before saving. Boards outside the new template stay independent. Check handoffs when customizing one part of a shared workflow.

New boards use the server’s shared skills and guidelines. Importing a template creates the board definition. The first time you save a workspace or board copy in **Skills**, Kugg copies that skill’s whole folder, including its guide and scripts. See [Skills](#assign-skills-and-edit-their-source) for the order Kugg uses to choose a version.

At startup Kugg updates unchanged global files and restores missing packaged files. Keep `.kugg-package.json` with the global library. It records the hashes of the previous package so Kugg can preserve your edits. A local copy stays independent. Merge future changes into it yourself or delete that copy to resume inheritance. Jobs already started keep their saved instructions.

When upgrading a workspace where every board follows a template, Kugg removes complete, unchanged package copies only when the shared original is available. A changed guide, a missing helper or an extra file keeps the whole local skill. Existing workspaces with independent boards retain their local versions. When you turn off updates for a linked board, Kugg saves the global skills that board uses as board copies. They follow the same rules as other local copies. Board memory, repository registrations, cards, reports and history stay in place.

### Startup and storage

Set `KUGG_FACTORY_HOME` to choose the server data directory. It defaults to the operating system's local application data directory under `Kugg`. Containers use the server volume. The running server supplies the templates. Opening a dashboard does not trigger an update. Load errors appear in **Settings › Overview**.

The manifest uses `mode: local` for independent workspaces. When you enable updates, Kugg saves `mode: follow-template`, the chosen template in `templates` and the last installed revision of each selected board in `inheritedBoards`. Kugg manages the revisions automatically. On the demo, `templateSelected` records an explicit choice so the next upgrade keeps it.

The original untouched single-board demo upgrades to **Enterprise** at startup. Independent workspaces, explicitly selected templates and demos with cards, drafts or customized definitions keep their workflow. To switch manually, finish running cards, publish or discard any affected board drafts, then open **Settings › Overview › Edit workspace**. Enable **Inherit template updates**, choose **Enterprise**, confirm the replacement and select **Save workspace**. You should immediately see **Orchestrator**, **Bug Factory** and **Dark Factory**. If validation fails, the previous settings and boards stay in place.

The editor creates `workspace.yaml`. A workspace can also put its Workspace document in another YAML file at the workspace root. Workspace-scoped Connection and Trigger documents and board-scoped Board, Column, Step, CardType and File documents can follow it after `---`, or live in sibling YAML files. Connection and trigger IDs are unique per kind within a workspace. Kugg reads the kind from the document, regardless of the YAML filename. The combination of board, kind and resource ID identifies a board resource. Kugg materializes these documents in its private `.boards` directory for the runner. Existing board directories are still readable. Board and column lists set the order. The editor publishes changes to the workspace documents. The engine also builds the directory layout used by existing card snapshots. Skills use their normal SKILL.md and script layout.

For example, the following two resources belong to the same board. The column references the Step document with ID `triage`. Set `repository: none` in the Step document if it needs no Git checkout. Omitting it selects `required`.

```yaml
kind: Board
board: support
id: support
spec:
  id: support
  name: Support
  start: triage
  columns: [incoming, finished]
---
kind: Column
board: support
id: incoming
spec:
  name: Incoming
  steps: [triage]
  triggers: [dashboard]
```

The board editor and the [field reference](#board-and-column-fields) show the contents of each resource's `spec`. Markdown and other text referenced by instructions can travel in a `File` document whose ID is the board-relative path and whose spec is a YAML text block.

### Edit a board in the dashboard

In your workspace, choose **Settings › Overview › New board**. Give the board an ID unique to that workspace. Start with one step and its end states or copy Dark Factory, GitHub Factory, Bug Factory or UX Factory. Kugg writes the new definitions to `board-<id>.yaml` in the workspace folder.

The editor shows each step as a card listing its members and where each outcome leads. Select a column or a step to edit it in the panel. To return to board settings, click the space between or around the columns, or choose the board's name at the top of the panel. Drag the panel's edge to make it wider, or move the edge with the arrow keys.

The outline around **Orchestrator** means the board is selected. Choose the **Intake** column heading to change the column, or the **Intake** card below it to edit the step.

[![Board editor with Orchestrator selected, Needs you and Intake in the middle and board settings on the right](screenshots/board-editor.png)](screenshots/board-editor.png)

| Part | What you set |
| --- | --- |
| Board settings | Name, the step visits and the spend after which a card stops for you. |
| Column | Click a column heading or any blank space in the column to edit its name, appearance and shared instruction file. The step cards and **Add step** have their own actions. Drag it by its heading to move it, or use the arrows in the panel; delete it there. |
| Step | Name, ID, repository mode, whether its members run together or one after another, whether the step runs at all, and model preferences. Uncheck **Run this step** to switch it off: its card on the board gets a dashed frame and reads **off**, and a card that reaches it moves straight on by the route you choose under **While off, cards follow**. Each member has its own instructions, skills, models and icon. Its routes: outcome, when, where it leads, and whether to ask you first. Drag it within its column or to another one, or use the arrows and the column menu in the panel; delete it there. |

Select a board, column or step in **Board**, then choose **YAML** to open its file. For a column defined in `board.yaml`, the editor highlights its first line. You can also choose another file from the list, which marks changed files. Edits update the draft. If the parser cannot read the text, the panel identifies the line and the draft stays unchanged until you correct it.

Choose **Routes** to see the draft's flow map with every branch and return. **Test a job** moves a demo card through the draft without running agents.

Each change is saved as a draft, apart from the board's files, and checked by the same rules the engine uses when it loads the board. The first rule the draft breaks is shown at the top of the panel, with a button that selects the step it is about, and in short in the status line. Half-done work can stay as a draft for as long as you like: the board's files do not change.

Each save, publication and discard checks the revision of the draft you saw. If another tab changed it, copy any unsaved edits before reloading. Review the latest draft and reapply only the changes you still want.

**Publish** writes the draft into the board's YAML when it breaks no rule. Only the files that change are rewritten. A step file you did not touch keeps its own text and comments. A rewritten file loses its comments. Publishing is refused when someone changed the board's files after the draft was started: discard the draft and edit the board as it is now. A card that already started keeps the version of the board it started with. New cards use the published board.

Edit members in the board editor. Select **Open skill** on a member to read its active instructions and **Back to step** to return. You can also open **Skills** and **Memory** directly from the sidebar next to **Agents**. The editor stores an agent's task text in `agents/<name>.md`. To run a script, include it in a skill, describe when to use it in `SKILL.md`, and assign the skill to the agent.

## Build a board that asks for help

This small board checks whether a reported issue is common. A known issue goes straight to **Finished**. When evidence is missing, the agent asks, and the card moves to **Needs you** with the question. Answering sends the card back to the same step with your response.

```text
New card → Ask the neighbor ── CLASSIFIED → Finished
                 ↑      │
                 │   agent asks
                 │      ↓
                 └── Needs you
                    owner answers
```

For a complete file-based example, create a folder named `neighborhood` under the server's `KUGG_FACTORY_HOME/workspaces/`. Save this Workspace document and the six Board, Column, Step and File documents below in `workspace.yaml`, in order, separated by `---`. The board runs without a Git checkout. In the board editor you can build the same flow by creating a board in a local workspace and editing its columns, members and routes.

```yaml
kind: Workspace
name: Neighborhood
mode: local
boards: [neighbor]
```

**Board neighbor**

```yaml
kind: Board
board: neighbor
id: neighbor
spec:
  id: neighbor
  name: Neighborhood support
  start: check-issue
  columns:
    - check
    - waiting
    - finished
```

**Column check**

```yaml
kind: Column
board: neighbor
id: check
spec:
  name: Ask the neighbor
  description: Check whether the team has seen this issue before.
  icon: review
  steps: [check-issue]
  triggers: [mcp, dashboard]
```

Here `dashboard` sets the receiving column for Jobs and `mcp` marks the board as a preferred destination for `/factory`. See [Where new cards come in](#where-new-cards-come-in).

**Column waiting**

```yaml
kind: Column
board: neighbor
id: waiting
spec:
  name: Needs you
  icon: human
  color: var(--attn)
  highlight: true
  states: [needs-human, failed, stopped, rejected]
```

**Column finished**

```yaml
kind: Column
board: neighbor
id: finished
spec:
  name: Finished
  icon: done
  states: [done]
```

**Step check-issue**

```yaml
kind: Step
board: neighbor
id: check-issue
spec:
  id: check-issue
  name: Check issue history
  repository: none
  agents:
    - id: neighbor
      instructions: ./agents/neighbor.md
      icon: context
  routes:
    - outcome: CLASSIFIED
      when: The issue matches a known case, or the owner has confirmed how to classify it.
      to: done
```

**File agents/neighbor.md**

```yaml
kind: File
board: neighbor
id: agents/neighbor.md
spec: |
  Check whether this issue matches a known case in the card or in the owner's reply.
  Cite the evidence you found. If you need more information, lead with the question the owner can answer.
```

Restart the server to load files written by hand. Open `kugg dashboard`, select **Neighborhood** and open **Jobs**. Check that the destination shows **Neighborhood support**, enter “Check whether this timeout is a known issue” and select **Create**. Use **Copy CLI command** to take over the card.

Asking needs no route. The runner tells the agent to check the available evidence and earlier answers first. If another step can resolve the issue, the agent can choose the corresponding **When**. If only you can decide, the agent returns `ASK` and opens the report with the question. The card waits in **Needs you**. Your answer runs `check-issue` again with the response.

An agent can send a short assistant message such as `Phase: Verify totals` during an attempt. The dashboard keeps the last 20 distinct consecutive labels per attempt, up to 80 characters each. Use an ordinary progress message. A phase costs no additional Kugg invocation and cannot move a card or satisfy an acceptance criterion.

The runner gives the agent the card, its instructions and the outcome names and descriptions from `routes`. The agent writes its report and returns the selected outcome ID. For `CLASSIFIED`, the runner follows `to: done`. The prompt file can focus on the task because the runner supplies the response format.

To send the card to another working step, list its ID under a Column's `spec.steps` and set `to` to that step's `id` on the appropriate route. A route can point directly to any declared step, including one several columns away. Reordering `spec.columns` in the Board document changes its position on screen. Changing `to` changes where the card goes.

To ask for permission before moving to a different step, put `approval` on that route. In Dark Factory, the specification step has two routes to `prepare`. A low-risk, clear request can take `READY_TO_BUILD` immediately. The `OWNER_APPROVAL_REQUIRED` route uses `approval.mode: always`, supplies a fixed `question`, and sets `onRework: spec`. Answering continues to Prepare. **Request changes** returns the feedback to spec. [See the actual step YAML](../src/Kugg.Core/Boards/Template/step-spec.yaml).

### Insert a working column into this example

To give each classified issue a short handoff, add `handoff` to the Board's `spec.columns` immediately before `finished`. Add these resources to the workspace YAML:

```yaml
kind: Column
board: neighbor
id: handoff
spec:
  name: Write handoff
  icon: spec
  steps: [handoff]
---
kind: Step
board: neighbor
id: handoff
spec:
  id: handoff
  name: Write incident handoff
  agents:
    - id: writer
      instructions: ./agents/handoff.md
  routes:
    - outcome: completed
      to: done
---
kind: File
board: neighbor
id: agents/handoff.md
spec: |
  Write a two-sentence handoff with the classification and its supporting evidence.
  Read the earlier classification report and any owner response in the job folder.
```

In Step `check-issue`, change the destination of the `CLASSIFIED` route to `handoff`. Newly classified cards now visit **Write handoff** before **Finished**.

To rename a column, edit its `name`. To rename a step on screen, edit the step's `name`. If you change the step's `id`, update every `start`, `to` and `onRework` that refers to it. To remove a working step, redirect those references and remove its reference from `steps` in the owning column file.

## Manage workspace triggers

A **trigger** describes what can start a job. Open **Triggers** to see the available sources and their receiving columns under **Used by**. To select a source, open **Edit** on the receiving board and choose a column with steps.

| How a job starts | What to set up | Availability |
| --- | --- | --- |
| Someone creates a card in Jobs | Check **Dashboard** on the column. | Built-in |
| Someone uses `/factory` or MCP | Name any board and optionally a step. Mark one board **CLI / MCP** to make it the default. | Built-in |
| Someone uses `kugg run` | Check **CLI / MCP** on the board for the standalone CLI picker. | Built-in |
| An issue matches a filter | Save a connection, sign in to it, define a trigger and publish its column. | Checked while Kugg runs |
| A webhook arrives | An incoming endpoint will be needed. | Planned |
| A schedule fires | A job schedule will be needed. | Planned |

**Start manually.** Dashboard and CLI / MCP are always listed, even without connections. Their definitions are fixed. Check or uncheck them on each board and publish. Checking a source that enters another column on the same board offers to move it. You can cancel before changing the draft.

**Set up an issue trigger from a column.**

1. Open a board in **Edit** and select a column with steps, for example Intake.
2. Choose **Create new trigger → When an issue matches**. Select a saved project. If the workspace has none, choose **Set up a connection** and select Jira Cloud or Azure DevOps. Saving the project returns you to the trigger.
3. Enter a name such as **POS bugs**. Check the generated ID and set **Check every** to a whole number of minutes or hours, for example `5m` or `1h`. Optionally filter by item type, status and label.
4. Choose **Preview matches** to [check example IDs](#preview-external-triggers). Choose **Save and link to draft**. The workspace now owns the trigger. Only the checkbox selection belongs to the board draft.
5. Review the checked sources. Choose **Publish** to apply the links. Discarding the draft keeps the saved connection and trigger available for reuse.

**Set up the trigger first.** Choose **Triggers → Add trigger → When an issue matches**. The same form opens. Choose **Save trigger**, then check its name on a column when ready. **Unlinked** means no column has selected it yet. Choose **Link to column**, select a board and a receiving column, then **Show in draft**. Check the highlighted trigger and publish to apply the link. Opening a link alone leaves the draft unchanged.

[![Link POS bugs with Orchestrator as the board, Intake as the receiving column and Show in draft as the next action](screenshots/link-trigger.png)](screenshots/link-trigger.png)

**Draft from a match.** Select a saved trigger and choose **Preview matches**. Choose **Draft job** for one ID. **New job** opens with the ID in the text, and you write the rest. The job keeps the ID as its reference while the text names it. Check the destination and existing jobs before creating the card. The normal Dashboard entry rule applies. A preview credential is used for one read. Only the ID is copied to the request, never ticket content or credentials. The labels of the item follow along as [tags](#sort-jobs-by-tag).

**Preview in the dashboard.** Saving or publishing does not start a listener or create a card. Manual previews require authentication for each read. A local operator can opt into [receiving work](#receive-external-work) outside the dashboard.

**Where do I choose a repository?** Choose it for the job when needed. A trigger only describes the source. A board that performs analysis can work without a repository.

### Receive external work

Use `kugg receive` on the machine that owns the local workspace. This uses the local workspace store even when the interactive CLI is connected to another server. Use the workspace and board IDs. The default is a read-only preview. Under **Triggers**, select a published trigger and open **Receive from a local terminal** to see its command. Supply a credential on standard input from a trusted secret manager. Keep it out of arguments, board files and card instructions.

```sh
kugg receive retail support --trigger pos-bugs --method bearer
kugg receive retail support --trigger store-defects --method pat
kugg receive retail support --github example/shop
kugg receive retail support --schedule daily --request "Review yesterday's delivery report"
kugg receive retail support --event notification-752 --request "Check the verified notification"
```

- **Jira and Azure DevOps** use a published trigger link and its receiving column. Use bearer tokens, an Azure PAT or Jira `--method service-account --client-id ID` with its secret on standard input. The command checks the connection and trigger revisions again when accepting new work.
- **GitHub** reads up to ten recently updated open items, skipping PRs. Supply a bearer token on standard input for a private repository. Jira and Azure also return at most ten IDs. This is a bounded selection. An active project may need a narrower filter or a dedicated intake service to cover its backlog.
- **Schedule and event** take the trusted request supplied by the operator. Run from an existing scheduler or authenticated webhook receiver. Verify incoming events there. Keep the workspace, board and request fixed and pass a stable delivery ID. The daily key changes at midnight UTC. For issue polling, schedule the same trigger command at your chosen interval. A verified webhook may invoke it early. Kugg's own [checks](#let-kugg-check-for-matches) need none of this.
- GitHub, schedule and event imports require the board's Dashboard entry. Append `--accept` to queue cards for manual CLI takeover. No agent starts on import. The issue request contains only the reference and a prompt to assess it. A person still needs to confirm scope and access.
- Standard output reports one JSON receipt per distinct reference with workspace, board, reference, card ID and current stage. Preview has null ID and stage. Repeating an accepted import returns the existing card within its original board while the record is retained, even after a handoff or after you archive the job. To work on an archived request again, create a new job. If an archived job cannot be read and no other record matches, the import stops and names the file instead of risking a duplicate. Reusing an event ID with a changed request fails. Retry partial batches with the same IDs. A manual draft has no such key. Import itself sends no updates to the provider.

Labels on the issue become [tags](#sort-jobs-by-tag) on the job and are listed as `tags` in the receipt. The label that the trigger selects on is left out, since every job from it has that one. For Azure DevOps this takes one more read of the matching items, with the same access.

#### Send a status to the source issue

Use the original workspace, board and source. Replace the example ID with the imported card ID. Preview locally first.

    kugg receive retail support --github example/shop --feedback 042-assess
    kugg receive retail support --trigger pos-bugs --feedback 042-assess

To post the current status, repeat the command with `--send` and pipe a credential with read and comment access on standard input. For Azure DevOps PATs add `--method pat`. For Jira service accounts use `--method service-account --client-id ID`. The command checks the issue identity and project again, then posts only the job number and status. Status can change between preview and send. This is a manual acknowledgement. Workflow transitions, instructions and issue content are never synchronized automatically.

The local board retains one receipt per card and status. New receipts include the comment ID after checking the returned issue identity. Retrying a confirmed send returns the receipt. Earlier receipts can lack a comment ID. If delivery is uncertain, Kugg blocks another send for that status. Check the issue directly before taking further action. A repeated status after a later transition also reuses its receipt. Keep the local state with the workspace.

### Trigger YAML

Choose **Form** or **YAML** when creating or editing a trigger. The example uses the [jira-store connection](#connection-yaml). All filters are optional and must match together when supplied.

```yaml
kind: Trigger
id: pos-bugs
spec:
  name: POS bugs
  event: issue-matched
  connection: jira-store
  interval: 5m
  filter:
    issueType: Bug
    status: To Do
    label: kugg-pos
```

Inside the receiving Column spec, reference the trigger by ID. Built-in sources remain available alongside it.

```yaml
triggers:
  - dashboard
  - mcp
  - trigger: pos-bugs
```

`event` says what must happen for a job to come in. `issue-matched` is the only event today and covers issues and work items. It says nothing about how Kugg hears of it. Triggers that still say `type: polling` keep working and get the event the next time you save them. A Kugg version before that change cannot read a trigger saved after it, so update every computer that shares the workspace.

### Trigger FAQ

**What changes when I edit a trigger?** Saving updates the workspace definition immediately. Links keep their ID. Publishing a board changes the links on that board.

**Why is a choice unavailable?** A custom issue trigger can have one published receiver across the workspace. Each built-in source can enter one column per board. A column may have many triggers. To move one between boards, remove its old link and publish that board first. Then link it on the next board. Kugg checks again when you publish.

**How do I remove it?** Uncheck the source on the column, confirm **Remove trigger** and publish. **Removed in draft** means the published link still exists. Remove or discard any remaining draft links before using **Delete** under Triggers. Deleting a trigger leaves its connection and external items intact.

**What happens to my old rules?** Inline Jira and Azure DevOps rules remain editable on their columns. Kugg does not migrate or duplicate them automatically. If an older definition contains a repository hint, Kugg preserves it on disk for compatibility and ignores it for matching and job routing.

## Connections and external trigger previews

A **connection** tells Kugg which project to read. A [trigger](#manage-workspace-triggers) describes the items you want to see. Start with one project and one issue you can recognize.

[Set up Jira Cloud](#set-up-jira-cloud) · [Set up Azure DevOps](#set-up-azure-devops) · [Test access](#test-access-to-a-project) · [Preview matches](#preview-external-triggers) · [FAQ](#connection-faq) · [YAML](#connection-yaml)

Open **Connections → Add connection** in the workspace that will use the project. Save a separate connection for each site and project. Multiple boards in the workspace can use the same connection.

| Field | What to enter |
| --- | --- |
| Provider | Choose **Jira Cloud** or **Azure DevOps** to see the fields for that service. |
| Site or project link | Paste a link from your browser and choose **Use link** to fill in the fields below. Leave it empty for manual setup. |
| Connection name | A name your team will recognize in the trigger editor, such as **Store Development**. |
| Connection ID | A unique reference within the workspace, such as `store-dev`. Kugg suggests one from the name. You can change it before the first save. Rules use this ID even if you rename the connection. |
| Cloud ID | The ID of the Jira Cloud site. It is shared by projects on that site. |
| Project key | The part before the number in a Jira issue key. For `SD-42`, enter `SD`. |
| Organization and project name | The Azure DevOps organization and project that own the work items. |

### Set up Jira Cloud

1. Select **Jira Cloud**. Open an issue in the project you want to read and copy its link, for example `https://example.atlassian.net/browse/SD-42`.
2. Paste it into **Site or project link** and choose **Use link**. Kugg requests the Cloud ID using only the site name. It reads the project key from the link when available.
3. Check the Cloud ID and project key. If you pasted only the site address, type the key yourself. For manual setup, [find the Cloud ID](https://support.atlassian.com/jira/kb/retrieve-my-atlassian-sites-cloud-id/) by opening `/_edge/tenant_info` on your Jira site and copying the value of `cloudId`.
4. Check the name and ID, then choose **Save connection**. Continue to [Test access](#test-access-to-a-project).

In this example, the issue key `SD-42` gives you the project key `SD`. Use the Cloud ID returned for your own site. Enter credentials only when you sign in or test access.

[![Add connection for Jira Cloud showing an example issue link, connection ID store-dev and project key SD](screenshots/jira-cloud.png)](screenshots/jira-cloud.png)

### Set up Azure DevOps

1. Select **Azure DevOps** and paste a project link, for example `https://dev.azure.com/Example/Store%20Development`.
2. Choose **Use link**. The browser fills in **Organization** with `Example` and **Project name** with `Store Development`. You can also type those values directly.
3. Check the name and ID, then choose **Save connection**. Continue to [Test access](#test-access-to-a-project).

### Sign in to a connection

Select the saved connection and choose **Sign in**. Kugg reads the project once to check the sign-in and saves it only if that works. Published triggers on the connection are then [checked by themselves](#let-kugg-check-for-matches).

For Jira Cloud the simplest way is an API token. In your Atlassian account open **Security**, choose **Create API token with scopes**, select Jira and `read:jira-work`. Enter your email and the token in Kugg. Tokens expire after at most a year. Kugg then shows the error on the trigger and you sign in again.

The sign-in is encrypted and kept in Kugg's own folder, in the data volume when Kugg runs in a container. It is never saved in the workspace, exported or shown again. The encryption key lies in the same folder, so a person who can read all of Kugg's data on your computer can also use the sign-in. It belongs to one connection and site. Point the connection at another site and you sign in again. **Sign out** and **Disconnect** remove it. Revoke the token with the provider if it may have leaked. A shared server cannot save sign-ins yet.

### Test access to a project

Select the saved connection and choose **Test access**. It uses the saved sign-in, or asks for a credential when there is none. Verify the destination before entering a secret. Signing into a provider in another browser tab does not give Kugg access.

- **Jira Cloud** accepts your email with an [API token with scopes](https://support.atlassian.com/atlassian-account/docs/manage-api-tokens-for-your-atlassian-account/), an OAuth access token or a [service account client ID and secret](https://support.atlassian.com/user-management/docs/create-oauth-2-0-credential-for-service-accounts/). Ask your administrator for project read access with `read:jira-work`.- **Azure DevOps** accepts a Microsoft Entra access token for Azure DevOps or a [short-lived personal access token](https://learn.microsoft.com/en-us/azure/devops/organizations/accounts/use-personal-access-tokens-to-authenticate?view=azure-devops) scoped to the organization with **Work Items (Read)**.

Enter the secret only in the password field and confirm **Test access**. Kugg reads up to ten recent IDs. A credential entered here is used for that operation only. Keep secrets out of the connection fields, YAML and agent instructions.

[Preview a filter](#preview-external-triggers) · [Troubleshoot access](#connection-faq)

### Let Kugg check for matches

A trigger is checked when its connection is [signed in](#sign-in-to-a-connection) and it is linked to a published column. Kugg checks at once and then at the trigger's interval, for as long as Kugg runs on the computer. Every match becomes a job in that column and waits for you to start it. The same ticket never becomes a second job, also after you archive the first.

**Triggers** shows the time and result of the last check. After an error Kugg waits longer between tries, at most an hour or what the provider asks for. Changing the trigger or signing in again makes it try at once. One check reads up to 1,000 matches. The label must match exactly, unlike in the Azure preview.

The job names the ticket and carries its labels. The title and description are not copied. An agent reads the ticket only if it has its own access to the system.

### Preview external triggers

1. Open **Triggers → Add trigger → When an issue matches**, enter a name and choose the saved connection.
2. Leave filters empty, choose **Preview matches** and [authenticate for the read](#test-access-to-a-project). Check that you recognize the project.
3. Narrow the results using an existing status or state, label or tag, and optionally the issue or work item type. Preview again. The repository does not affect the search. Azure tag previews use a contains filter, so check for similar tags such as `kugg-pos` and `kugg-pos-api`.
4. Choose **Save trigger**. You can preview it again from the Triggers list even with no board. [Link it to a column](#manage-workspace-triggers) when ready.

### Connection FAQ

**Can I test before I have credentials?** You can set up the project and save a rule. Reading real items requires authentication each time. **Test access** is available on a local loopback dashboard with an in-process runner.

**Why did the link fail?** Select the matching provider. Jira lookup needs an `atlassian.net` site. Azure accepts `dev.azure.com` and `visualstudio.com` links. For manual setup, clear the link and enter the individual fields.

**What if I get HTTP 401 or 403?** Check the credential type, expiry, provider permissions and access to the selected project. Verify that the identity behind the token can read the items you expect.

**Why do I see no matches?** First run **Test access**. If it succeeds, clear all trigger filters and add them back one at a time. Check the project and the identity's visibility. A preview shows at most ten IDs, so older issues may be absent.

**Why can't I disconnect?** Check **Connections → Used by**. Reassign or delete triggers using this connection, including unlinked ones. Remove older inline rules from their columns and publish or discard any draft that introduced one. **Disconnect** removes the workspace definition. External projects and credentials stay intact.

### Connection YAML

Use **Form** and **YAML** to switch views while filling in a connection. The editor accepts incomplete fields during editing and checks required values on save. Keep one connection document in the dialog.

These example workspace resources can share a YAML file or live in separate files. Use your own project details.

```yaml
kind: Connection
id: jira-store
spec:
  name: Store Development
  provider: jira
  cloudId: aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa
  project: SD
---
kind: Connection
id: azure-store
spec:
  name: Store Operations
  provider: azure-devops
  organization: example
  project: Store Operations
```

Reference a connection ID in [Trigger YAML](#trigger-yaml). Older inline rules such as `- jira: { connection: jira-store, label: kugg-pos }` still work on the column.

Workspace copies include independent connection and trigger settings. Do not put credentials in any workspace document, repository file or agent instruction. Each read requires explicit authentication.

## Board and column fields

The following tables cover the YAML keys the loader accepts. Use the exact spelling and nesting shown. Unknown keys and duplicate mapping keys cause a configuration error. IDs are case-sensitive and begin with an ASCII letter, followed by letters, digits, hyphens or underscores. Display names and descriptions can contain spaces.

### Board spec

| Field | Type and default | What you set |
| --- | --- | --- |
| `id` | ID, required | The board's stable identifier. Use the same ID in the resource header and spec, e.g. `neighbor`. |
| `name` | Text, required | Display name in the board selector, e.g. `Neighborhood support`. |
| `color` | Text, optional | Tints the background of every column, e.g. `"#6f93c4"`, so boards shown together are told apart. A column with a `background` of its own keeps that. Omit for no tint. Set both with the colour picker in the board editor. |
| `start` | Step ID, required | The editor keeps this ID for older routes that named only a board. It must refer to an existing step. New handoffs specify both board and step. For new jobs, see [Where new cards come in](#where-new-cards-come-in). |
| `columns` | List of column IDs, required | One entry such as `build-and-test` per column, left to right. Existing inline column definitions still load. |
| `maxVisits` | Positive integer, default `60` | Safety limit on all step visits, including unmarked loops. The card pauses in Needs you before the next step. Answer to renew the allowance. Existing YAML limits still apply. |
| `questionColumn` | Legacy column name | A fallback for older boards without a column showing `needs-human`. In new boards select **Waiting for you** under **Cards shown here**. |
| `instructions` | Path to a Markdown file, optional | What the board is for, e.g. `./instructions.md`. Every agent on the board reads it first. See [Say what the board is for](#say-what-the-board-is-for). |

### Column spec

See the [Dark Factory column files](../src/Kugg.Core/Boards/Template/). The flow map groups steps and states by these files. Select a step to see the file and read its shared column instructions. The Routes tab uses the board editor’s draft. A job shows its saved version, including when you download its README.

| Field | Type and default | What the dashboard does |
| --- | --- | --- |
| `name` | Text, required | Shows this heading. Each column name must be unique on its board. |
| `steps` | List of step IDs | Places a card here while it is in any of these steps. Put one or more step IDs in this list, or use `states` instead. Each step ID can appear only once on the board. |
| `states` | List of state names | Places cards with any listed runtime state here. Use this on a column with no steps. A state can appear in only one column. |
| `description` | Text, optional | Subtitle under the column heading. Omit for no subtitle. |
| `emptyText` | Text, optional | Message inside an empty column, e.g. `No open questions`. Omit to leave the column empty. |
| `icon` | Icon name or emoji, optional | Symbol next to the heading and default symbol for this column's progress markers. Omit for a text-only heading. |
| `color` | Text, optional | Colour of the column's icon and of its frame when it is highlighted. Quote three- or six-digit hex colors, e.g. `"#d98224"`, because YAML treats a leading `#` as a comment. Use a token such as `var(--attn)` to reuse a dashboard colour. |
| `background` | Text, optional | Tints the column's background, in the same forms as `color`. Open **Appearance** and choose **Inherit** beside **Background** to remove this field and follow the board's `color`. |
| `instructions` | Markdown file, optional | Every agent in this column reads it after the board instructions. Set it in **Column instructions**. |
| `highlight` | Boolean, default `false` | Set to `true` to emphasize the heading and card outlines. Cards needing attention strengthen the highlight. |
| `compact` | Boolean, default `false` | Set on a working column to hide the progress line on its cards. The steps still execute. |
| `triggers` | List of sources, optional | Use `dashboard` for the receiving column and `mcp` for the preferred board. Use `trigger: pos-bugs` to link a saved source for preview or explicit local receipt. See [Where new cards come in](#where-new-cards-come-in). |

### Where new cards come in

Dashboard jobs enter the first step of the column marked `dashboard`. Local intake uses its named trigger link. For [MCP jobs](mcp.md), choose any accessible workspace and board, with an optional step. When several workspaces are visible, `/factory` asks which one unless you specify it. Within the workspace it uses your chosen board, the only board or the sole board marked `mcp`. Otherwise it asks. Without a step, MCP starts at the first work step in board order, skipping state columns. Each subsequent move follows a saved route.

```yaml
# Column intake, inside spec
name: Intake
steps: [intake]
triggers:
  - mcp          # preferred board for /factory
  - dashboard    # New job in the dashboard
```

| Rule | What happens |
| --- | --- |
| No column lists a source | Dashboard needs its trigger. MCP can address any board directly. |
| Two columns list the same source | The board does not load. Keep the trigger on one column. |
| A column with triggers has no step | The board does not load: a states column cannot receive new cards. |
| You move the Dashboard trigger | New Dashboard jobs enter there. Existing jobs stay where they are. |

To start new Dashboard jobs in Spec instead of Intake, move the `dashboard` trigger to the `spec` Column document. In the board editor, select the receiving column, check the source under **Triggers** and confirm the move. Uncheck a source to remove its link.

#### How a trigger works

Kugg resolves the entry step when creating the card. [Workspace triggers](#manage-workspace-triggers) are separate definitions for previewing external items.

```mermaid
flowchart TD
    Page["New job in the selected workspace"] -- "POST /api/workspace/run (JSON)" --> Dash["source: dashboard"]
    CLI["/factory or kugg run<br/>Full board ID"] -- "MCP: POST /mcp, tools/call create_card" --> Mcp["source: mcp"]
    Dash --> Entry{"Which column lists<br/>this source under triggers?"}
    Mcp --> Direct["Selected step or first work step on the chosen board"]
    Entry -- "one column" --> Card["New card at that column's first step"]
    Entry -- "none" --> Refused["Refused: add triggers: [source]<br/>to the column that should"]
```

| Source | What makes the card | Protocol | Who then runs its agents |
| --- | --- | --- | --- |
| `dashboard` | **Create job** on the **New job** page | `POST /api/workspace/run` sends the full board ID in `workspace`, the request and any repository, reference and checkpoint choice. The page receives the card ID. | The card waits for CLI takeover when created without a CLI. The worker that leases the step runs the agent. |
| `mcp` | `create_card` from `/factory` or `kugg run` | MCP's Streamable HTTP transport at `/mcp`: JSON-RPC 2.0 `tools/call` requests over HTTP POST, stateless. The [MCP guide](mcp.md) describes the initial response and subsequent waits. | The worker that leases the step starts the requested CLI. |
| `trigger: ID` | [Local issue intake](#receive-external-work) | `kugg receive` with a published trigger and explicit `--accept` | Manual CLI takeover. |

No built-in poller or webhook listener starts automatically. Existing settings such as `- jira: { project: UNI }` are preserved. The names `github`, `webhook` and `agent` remain reserved.

### States available to a column

| State | When a card appears here | Can a route use it as `to`? |
| --- | --- | --- |
| `needs-human` | An agent asked a question, an approval or a route paused the card, or the card reached a board limit. | Yes. An answer to a direct `to: needs-human` reruns the step that paused. An agent's question needs no route. |
| `failed` | The runner recorded an error, such as an agent that delivered no report. | Assigned by the runner. **Resume** on the card retries it. |
| `stopped` | Work was interrupted and its runner is no longer active. | Assigned for display. **Resume** on the card continues it. |
| `done` | The process finished successfully. | Yes. Use for a workflow that finishes with a report. |
| `rejected` | The request was declined or the job was cancelled. | Yes. The shipped boards ask you first: answer to have the job looked at again, or archive it. |
| `merged` | The board records the job as merged. | Yes. Entering the state only changes the board record. To merge the branch, run the merge agent in the step that routes here. |

Declare destination states in a column. The columns must also show `needs-human`, `failed`, `stopped` and `rejected`, because Kugg puts jobs there without a route. A board with a `questionColumn` can leave out `needs-human`. The editor and `kugg lint` refuse a board that lacks one of them.

Every job is shown in a column. On a board that is already in use and lacks a state, the job is shown with the ones that wait for you, or else in the last column.

When several boards are visible, columns with the same name share a lane. The first visible board supplies its column order and descriptions. Other boards add their own distinct column names. Each card follows the step or state mapping of its source board. To see the exact published layout of a board you are editing, select it in the board filter on **Boards**.

### Choose an icon

Start the dashboard with `kugg start` and open the gallery to see each icon beside its exact YAML name. If you chose another port, open `/icons` on that port. [Browse the icon gallery](http://localhost:5171/icons).

In the editor, click **Icon** to see the symbols and their names. Search by name or use the arrow keys and press Enter to select. Press Escape to cancel. The first option clears the override and shows the inherited icon and its source when one applies.

The same icon names and emoji work in these places.

| Where | YAML field | Example |
| --- | --- | --- |
| Column heading | `icon` in the column’s YAML | `icon: review` |
| Card progress line | `marker` in a step file | `marker: { label: check, icon: "🔎" }` |
| Agent status | `icon` on an entry in a step's `agents` list | `icon: context` |
| Card field | `icon` on a field in a card type | `icon: ui` |

**Approval · 2/5** shows the step's position among the enabled steps of the current column. Each appears once in column order. Hover over an icon for its name and status. **Members** shows the participants in the current step when it has several. Columns that only hold states have no step icons. Open **Reports** for all visits, including repeated work.

The short bar shows the card type. Its highlight moves while work is running. A yellow frame marks a request for your input in the column holding `needs-human`. **Waiting for CLI** means the card awaits takeover. Choose **Copy CLI command** and paste it into your agent CLI to start.

Open dashboards receive a SignalR notification when the layout changes and load the saved layout. When you open the board, cards appear with their columns. The entrance takes at most 196 ms and respects reduced motion.

Opening a card brings up a centred dialog. Expand it for more space. On phones it fills the screen. Cards normally open on **Details**, which shows the card fields or the original request when available. Cards awaiting an answer and failed cards open on **Conversation**.

Select the speech bubble on the left to go straight to **Conversation**. The number counts questions, including the open one. A question and its response count once. The runner keeps questions in the job folder as `question-<visit>.md`. Select **Respond** to see the question, earlier answers and the answer form.

A card waiting for your answer names the step that asked, for example **Asked in Build & test**. The open card shows it under **On this card → Step**. The time on the right of the board card measures elapsed time since the card was created.

Select the initials to open **Timeline**. Kugg records who started the card, took over, answered, requested changes or selected a repository. The current runner owner can change without replacing these entries. Actions without a recorded name show **Unknown**. Earlier cards can lack this history.

Open **Reports** for each step visit and its agent reports, including repeated work. Expand a report for the model, duration and log. Members still at work have a row without a report. **Runs & cost** and **Timeline** include the raw CLI output.

## Skill guides

Choose a skill to see its inputs, decisions and examples. The [board’s routes](#route-and-approval-fields) decide where each result sends the card.

For example, see why the [PR approver](../src/Kugg.Core/Boards/Skills/workflow/pr-approve/GUIDE.md) treats a typo in VAT help text differently from a change to the calculation.

These guides describe the shipped defaults. For your board’s copy, open **Skills → select a skill → Guide**. Check **Used in** before you [edit a skill](#assign-skills-and-edit-their-source).

[Browse all skill guides by task](skills.md)

## Set up harnesses

A harness is an agent CLI that runs jobs: Claude Code, Codex or GitHub Copilot. Open **Harnesses** in the menu. The list is the same in every workspace on this server. Each card says whether the harness is ready, which runners have the CLI installed and whether its latest run connected and used the requested model. Each CLI signs in with its own login on the runner, so Kugg stores no keys.

On **New job**, select a CLI to see the models it lists on online runners. Choose a version to send its exact model ID with the job, or leave **Default model** selected to let the CLI decide. Switching CLIs resets the model choice. **Harnesses** shows where each CLI is ready and how to sign in if needed. See [harness reports](runners.md#harness-reports).

Choose **Remove** to stop offering a harness. New jobs no longer list it. Choose **Add** under **Available to add** to bring it back. The list applies to every workspace, so on a [shared server](architecture.md#shared-access) only an administrator can change it.

## Standalone agents

Choose **Agents → New agent** in a workspace. Write the task and the expected report in `AGENT.md`. Pick the CLI and model, or use `automatic` for the CLI default. Switch between **Settings** and **YAML** to inspect or edit the definition. Save, then choose **Run now**. **History** shows the last ten runs and their reports, up to 32,000 characters per report.

In **Agents → Edit → Run on**, choose where the task runs. Use trusted instructions. A separate working directory gives the CLI access to the tools and credentials of the execution host and provides no operating system sandbox.

- **Personal runner** uses one of your online runners with the chosen CLI. If several match, choose **Machine**. The optional YAML field `runner` stores its routing ID. A manual run resolves the machine when you start it. Check the machine name when confirming a run or schedule. If the selection changes before saving, refresh Agents and confirm again. If that machine disconnects, scheduled work waits for it. To move the schedule, edit and confirm it again.
- **Team runner** queues the task for any compatible team worker in this workspace. Existing prompt agents with `execution: remote` keep this behavior. The editor saves `execution: team`.
- **Local server** runs directly on the dashboard host when local execution is available.

Open **Runners** to see who is online, how many steps are running in this workspace and what is queued. Check the CLI and the runner type if nothing matches. Direct local agent runs appear in **Agents → History**. The one-hour limit includes queue time. Stop an active task on the server that started it.

Kugg keeps `agent.yaml`, `AGENT.md` and local run state in the directory shown under Agents, below `workspaces/.agents/` in Kugg's home folder. Keep Agent documents separate from board YAML. A checkout alone cannot enable unattended execution. If you edit the files on disk, open the editor and save again to authorize the changed schedule. Disconnecting a repo workspace pauses its schedules.

```yaml
kind: Agent
id: morning-digest
spec:
  name: Morning digest
  task: prompt
  instructions: ./AGENT.md
  execution: local
  cli: codex
  model: automatic
  schedule:
    enabled: false
    cron: "0 8 * * 1-5"
    timeZone: Europe/Stockholm
```

Omit `schedule` for a manual agent. The five cron fields are minute, hour, day of month, month and weekday. This example means 08:00 Monday through Friday in Stockholm. The editor previews the next occurrence in the browser's time zone. Kugg uses Cronos, including its daylight-saving behavior and its requirement that both day fields match if both are constrained.

Enabling a schedule keeps a local background dashboard running after tabs close. The server checks every ten seconds. An occurrence that overlaps another run of the agent or is at least one minute late is skipped. A stopped server or sleeping computer cannot start agents. Restart the server to resume future schedules. A process interruption is recorded and the unfinished task is never automatically replayed. A manual run leaves the schedule unchanged.

### Review workspace card metrics

Enterprise includes **AI Optimization Review** under **Agents**. New copies use **Personal runner** by default. Existing configurations stay unchanged. Its Monday 08:00 UTC schedule starts paused. Choose **Edit** to inspect the instructions, CLI and model. Choose **Run now** and confirm to try one report without enabling the schedule. Read **History**. To repeat it, select **Edit → Enable unattended runs**, save and confirm. **Delete** removes the agent and its history from the list. Template refreshes preserve your edits and deletion on this host.

Any prompt agent can select **Include workspace job metrics** (`input: card-metrics`). Kugg puts a JSON summary in `feature.md` in the run folder. It selects up to 20 cards closed in the past 30 days with recorded attempts, newest first. Each card includes totals, evidence counts across attempts and up to six recent attempts. The reader can reconstruct older activity from saved events. Recovered observations stay separate from the original job totals. The input lists eligible and included counts because a size limit can shorten the sample. No eligible cards means no model call. A new run can cover the same cards again.

The selected CLI, model provider and the selected runner can receive card numbers, dates, types, board, version, step, member, model and assigned skill IDs, repository group numbers, quality, cost, token and tool counts. The summary omits titles, file paths, file contents, prompts and transcripts. Missing measurements are unknown. A missing trace can leave file counts unavailable even when tokens are known. Check truncated traces and opaque shell calls on the card. Model calls can incur charges.

The example asks for up to three experiments covering code, skills, workflow or context. Check cited cards and alternative explanations before creating a follow-up. For example, two reads before a write might cover different ranges. Compare similar cards after one change and check first pass yield and rework alongside tokens per verified delivery. The report alone changes no code or instructions. [SkillOpt](#optimize-a-skill) uses separate CLI sessions.

Choose **Draft improvement job** in the report to open an editable request when the workspace accepts dashboard cards. Keep one experiment, check the board and repository, then create the card yourself. The action leaves any existing draft intact.

### Check a skill

Open **Skills → Quality**. Saving a skill refreshes its header checks, relative Markdown links in the instructions and declared skill dependencies. The board determines which dependencies are visible. A version still uses its own companion files when you inspect an override. The estimate uses roughly four characters per token in the instruction body. Actual model usage varies by language, tokenizer and additional context. These checks need no model or Python.

**Security** uses [NVIDIA SkillSpector 2.13.0](https://github.com/NVIDIA/SkillSpector/tree/v2.13.0). Installing or updating the Kugg CLI leaves the scanner optional. To enable it locally, run the following commands as the user who hosts the dashboard, then reopen Skills.

```sh
kugg skillspector install
kugg skillspector check
```

Installation needs Git and either uv or Python 3.10+ with venv and pip. Kugg downloads a private scanner environment under its tools directory, using uv to obtain Python 3.13 when needed. Run `kugg skillspector remove` to remove that version's environment. External installations, skill files and saved reports stay in place.

- **Scan** checks the selected skill folder. **Scan all** checks the entire selected source, including rows hidden by search. The default source scans one active copy per ID for the chosen board.
- **Upload files** and **Upload file** start a scan of each affected skill when a server scanner is available. The scan is advisory. You can cancel it. Leaving Skills stops the batch. Files already saved remain on disk. Use Scan to retry.
- The scanner reads a disposable copy with `--no-llm`. Scans use no model tokens. The dependency check can send package names and versions to OSV.dev. Restrict outbound access for offline deployments and expect reduced dependency coverage.
- The server keeps summaries and up to 100 findings per folder under `quality/scans` in the Kugg home. Treat findings as potentially sensitive. Changing a file, its name or the scanner invalidates the displayed result. Linked files, more than 1,000 entries or more than 16 MiB per skill prevent scanning. An incomplete report leaves some content unchecked. A completed scan can still miss problems.
- On an external-runner server the administrator can set `KUGG_SKILLSPECTOR` to an absolute path outside writable workspace data. The stock container has no scanner. If the server has none, install the scanner on your personal runner host and reopen **Skills → Quality**. Select the machine and confirm **Scan** or **Scan all** to send the entire selected folders, including companion files. Uploads do not trigger this transfer. The runner receives a maximum of 8 MiB per encoded folder. It uses its own pinned executable. A report must match the requested folder fingerprint. Runner results are cached separately by machine and scanner revision.

Kugg’s GitHub Actions workflow scans the packaged skills in a separate advisory job. The **skill-scan** artifact contains a summary and JSON reports. **New** counts findings without an exact reviewed match, including findings reopened by an edit. **Reviewed** counts matches against the CI baseline. Partial and failed scans remain visible even if there are no new findings. Dashboard scans still show the raw findings.

To review a recurring false positive, inspect the referenced code and its callers. Use the pinned SkillSpector version and `skillspector baseline <skill-folder> --no-llm -o <temporary-file>`. Copy only the verified fingerprints with a reason for each into `.skillspector/` under the same relative path as the folder under `src/Kugg.Core/Boards`, with `.yaml` appended. Keep rules empty. Run `python3 -I tools/scan-skills.py` from the repository root and check coverage as well as both counts. A changed source file or scanner version requires fresh review.

### Optimize a skill

Open **Skills → Quality → Optimize** for the selected skill or choose **Agents → Optimize**. The default **Kugg · factory jobs** uses `task: optimize` and `skill`. Choose a runner, CLI and model. No transcript access, checkout or Python installation is required. The MCP tool `optimize_skill` defaults to this source. With external runners it uses a matching personal runner.

**Save & run** asks before sharing the current instructions and measurements from up to 20 matching closed workspace cards from the last 30 days. This includes ratings and **Suggested improvement** text, which can contain sensitive information. The runner and model provider may receive this data. Card totals include work by other skills. Missing measurements stay unknown. A run with no eligible attempts skips the model call. Scheduled runs require separate approval. Board copies and global copies overridden by the workspace cannot be targeted here.

Review the reasoning and the removed and added lines in **Agents → History**. The proposal can replace the entire instruction body. Approve only changes supported by the evidence. **Agents → Skill versions** keeps the previous instructions separately, even after deleting the agent. Undo requires the applied file to be unchanged. Compare equivalent work using [paired board versions](skill-evaluation.md#compare-board-versions) and check quality as well as tokens, time and cost. A proposal alone establishes no savings.

**Optional CLI sessions.** Select **SkillOpt · CLI sessions** to analyze transcripts. Install Microsoft SkillOpt Sleep on the dashboard host using **Install SkillOpt** or `kugg skillopt install`. This creates an isolated Python environment under Kugg's tools directory and downloads a tested release and dependencies from PyPI. Python 3.10+ with venv is needed only for this feature. No separate daemon is needed. Interactive `kugg` checks PyPI at most daily after installation. `kugg update` and `kugg skillopt check` request a fresh check. Use `kugg skillopt update` to install the version supported by this Kugg build. A newer upstream release waits for a compatible Kugg version.

From your agent CLI you can ask for the same thing, for example `/factory optimize the skill workflow/spec in workspace demo-workspace`. `/factory` tells you what the run reads and may cost, starts one run over MCP with the CLI your session uses, shows what it suggests and asks before it changes the skill. The board knows nothing about CLIs: the one that asks is the one that evaluates.

To configure an optimizer in **Agents**, use **Optimize**. You can leave the schedule off. For CLI sessions the agent uses `task: skillopt`, `repository`, `skill` (for example `workflow/spec`) and `source` (`codex` or `claude`) in place of `instructions`. A workspace copy of a skill takes precedence over a global one.

For **Personal** or **Team**, run `kugg skillopt install` on the intended runner host and start the updated runner with `KUGG_RUNNER_SKILLOPT=1`. Connect the repository there. Select the Git identity in the agent editor. Kugg matches a runner advertising that identity, SkillOpt and the CLI. Use **Personal** for sessions on a specific machine. **Team** reads sessions on whichever eligible worker takes the job. Local execution uses the absolute checkout path on the dashboard host. The explicit MCP transcript command runs locally and appears under **Agents** as `optimize-<skill>`. A manual MCP request cannot replace a scheduled agent or an agent assigned to a runner. If the ID is taken, open the existing agent in **Agents**.

**Review the data and cost before enabling runs.** SkillOpt 0.2.0 reads archived Codex sessions or Claude Code project history on the execution host. Kugg selects the exact project directory, up to five recent sessions over 72 hours and up to four tasks per run. Sessions may include other work mentioned in the same conversation. Session excerpts, the skill body and project context such as `CLAUDE.md` may go to the model provider. These are CLI sessions, separate from Kugg's card metrics. Runs can incur multiple model calls, outside board cost limits. Repeated runs can analyze the same sessions.

The optimizer compares proposed edits with the starting instructions. Open the run history to see the scores and proposed edits when available. With no usable history, a run can finish without a proposal. Treat all output as a suggestion. The optimizer receives a temporary copy of the skill body without the permissions header, and a run changes no skill.

A run that proposes edits keeps the full proposed instructions with its report. In **Agents → History**, open **Proposed instructions** to read them and choose **Apply to this workspace**. Kugg writes them to the workspace's own copy of the skill and keeps the skill's header, so access and tools stay as declared. Global skills and other workspaces are not changed. **Undo** puts the skill back as it was. Kugg refuses to undo when you edited the skill after applying, and refuses to apply a suggestion made from instructions that have changed since: run the optimizer again. From an agent CLI, ask `/factory` for the suggestions: it lists them with `list_skill_proposals` and applies one after you agree.

Applying a suggestion makes that skill file a local edit. Template updates keep it. Review and merge future upstream changes to that file yourself.

## Step and agent fields

Select a step in the board editor. **Step defaults** applies to all its agents. Under **Agents**, use **Add agent** to choose an icon, a name and a primary skill. Select an existing agent to edit or remove it. **Cancel** discards your changes to that agent.

**Run in parallel** starts independent agents together. Clear it to run them in order. Each agent starts its own session with its assigned instructions and inputs. **Inherit** controls harness and model selection. It does not reuse a conversation. For one combined decision, connect every outcome to a following step and include the first step’s ID in its `inputs` so it receives all reports.

Every file referenced by a column's `steps` list has the same structure. Pick a name for the work, give it at least one member and declare where its results go. The name has no effect on what happens: a step named `review` can write a summary. Choose agents for judgement or a runner action for a fixed operation.

### Connect steps in the editor

1. Select **Add step** and name the work. Choose **Agent** to write a task or assign a skill, **Combine reports** for a Markdown report, or **Open or reuse GitHub PR** for a published change. An empty board starts with an agent in the card folder. New agent steps start there too. Existing boards keep their repository settings.
2. Give the source a **Result name**, such as **Research notes**. In the next step choose it under **Use result from**. **All reports** includes every member of that step. A named result selects one member. On a step with multiple members, name results on the individual members.
3. Check how the card gets there. If the source simply ends the job, choose **Connect from** to continue to the new step. **Disconnect** can return that route to Done. Changing the route keeps the input. For branching flows use **Routes → Leads to**. Selecting an input alone never schedules work.
4. Use **Require my approval before continuing** on the route that needs a decision. To approve an external write before it happens, choose the route leading into that action.
5. Check the draft, then publish. Change the step ID in the editor to update links. Removing or disabling a source leaves its input invalid until you replace or remove the link. Removing the last input restores the usual history for an agent.

For a UX proposal, use the card folder for sketches and return alternatives in the member reports. For an inventory of an existing system, give the reader a read-only skill and an independently restricted data source. For outcome analysis, ask the source to report the period, coverage and gaps. Inputs provide references. They grant no credentials and impose no file access boundary. Access to a running system still depends on the configured tool and its account.

**Repository** is the only Git choice in the agent step form. Choose when the card needs Git. A queued runner publishes commits to an available origin by default. Direct execution stays local. Use the Step YAML for advanced policies. Editing the name or instructions preserves those policies.

Use `publication: local` to require a checkout without an origin or `publication: origin` to require a publishing runner with an origin. A mismatch stops the step before agent execution. Neither option creates commits, restricts the network tools of an agent or creates a PR. With an optional repository these checks apply only when the job uses Git. Use a separate local checkout for unpublished work.

**Result format** defaults to a report. Select **JSON object** for structured data. Give the agent the required fields in its task. Kugg checks for one object with unique keys, without imposing a business schema. An owner question remains text. Named results are reconstructed from the latest saved receipts and the pinned board definition for each visit. The receiving agent gets a path to `<member>.inputs.json`, keyed by the exact result names. An agent can read `"Design brief"` there without knowing the source step, agent or report path. All-reports inputs keep their original receipt links. The original task, owner feedback, shared instructions and step settings still apply.

The following step combines reports from two steps on this board, then asks the owner to accept them.

```yaml
id: options
name: Proposal
repository: none
inputs: [research, sketch]
agents:
  - id: result
    action: collect-reports
    output: Proposal
routes:
  - outcome: completed
    to: done
    approval:
      mode: always
```

An action runs as the only member with a single `completed` route, unless it declares other outcomes. **Merge reviewed GitHub PR** can also return `STALE` when the target moved or the branch must be updated. Add that route in YAML beside `completed` and lead it to the step that updates the branch. Mark it with `measurement: { rework: true }` and set `maxReworkAttempts` on the receiving step to limit repeated moves. Without the route the step stops as before. Keep branch retention on. Omit agent settings, skills and step instructions. The runner records the report without starting a model. Normal runner selection, card ownership and retry rules still apply. The action does not evaluate the quality of the source reports.

**For GitHub**, route a successful build and verification to a step with `repository: required` and `action: github-open-change`. Use a personal runner with authenticated `gh` and set `KUGG_GITHUB_PR_REPOSITORY` on that runner to one exact address such as `github.com/acme/demo`. Enable this only for a trusted board and repository. With an origin, the runner has published the card's commits before the action starts. For a job in several repositories it opens one PR in each that changed. The action requires that published branch, a clean matching checkout and the current base revision. It uses github.com, accepts ordinary branch names using ASCII letters, digits, dots, underscores, slashes and hyphens, and checks for existing PRs before creating one. A closed, ambiguous or mismatched result stops the step. The provider can change during a request. A failed check after creation may leave an open PR. Resume checks the branch again when there is no saved receipt.

The editor names the result **Pull request** by default. Choose this result on the reviewer and ask it to check the PR and diff against the recorded source and target. The selected object has keys `number`, `url`, `state`, `Repository`, `Branch`, `Head`, `Base` and `Target`. The two relevant parts of the step files look like this.

```yaml
# On the publishing step, with a completed route to the reviewer
agents:
  - id: result
    action: github-open-change
    output: Pull request
---
# On the reviewer
inputs: ['result:Pull request']
```

**For automatic GitHub merge**, use a read-only reviewer with the PR result as input. Name the review result **Decision**. A PASS report must start with `Approved: <source SHA> <target SHA>` using full commit IDs. Choose **Merge reviewed GitHub PR** and select **Pull request** then **Decision** under **Use result from**. The editor sets `exclusiveTarget: true` for this merge action. This action needs a trusted board and the separate merge permission in the [runner setup](runners.md#enable-the-github-pull-request-action).

For an older step with ID `share`, `inputs: [share]` still links all its receipts. A receipt records an observation. Verify both revisions again before delivery and route changes back through review. No action approves or merges. Existing boards such as Enterprise keep their own delivery instructions.

### Top level of a step file

| Field | Type and default | What the runner or dashboard does |
| --- | --- | --- |
| `id` | ID, required | Key used by `start` and incoming routes. Use a unique ID across the board. The six runtime state names are reserved. |
| `name` | Text, required | Human-readable step name in progress and run history. |
| `instructions` | Board-relative Markdown file, optional | Every agent in the step receives this text after the column instructions and before its own assignment. |
| `marker` | Object, optional | Customizes the symbol for this step. |
| `marker.label` | Text, required inside `marker` | Short marker label. The board card displays the step name and counts each enabled step separately. |
| `marker.icon` | Icon name or emoji, optional | Overrides the progress symbol. The fallback is the shared member icon, then the column icon. |
| `inputs` | Ordered list, optional | Use `'result:Name'` for one named value or a step ID for all member receipts. Each reference must be unique and point to another enabled step on this board. Only the latest prior visit counts. Missing, incomplete or mismatched results stop the step. Selected inputs replace the summary and recent reports. Earlier members of a sequential step still apply. |
| `publication` | `local` or `origin`, optional | Require a local checkout without origin or a publishing runner with origin. Omit for existing behaviour. Only available on Git steps. |
| `agents` | List of members, required | The members to run on each visit to the step. A step needs at least one. |
| `execution` | `parallel` or `sequential`, default `parallel` | Parallel starts the members together and waits for all of them. Sequential runs them in YAML order, in the listed order. The prompt of a later agent names the reports of the members that ran before it in the step and tells it to read them first. |
| `harness` | `claude`, `codex`, `copilot` or `inherit`, default `inherit` | The agent CLI the step's agents run on. `inherit` uses the job's. See [choose a harness](#choose-a-harness-per-step). |
| `skills` | Optional list of skill IDs | Shared supporting skills for all agents in this step. |
| `models` | Ordered list of model IDs, default inherited | Model preferences shared by agents in this step. Applies to agents only. |
| `disabled` | `true` or `false`, default `false` | Switches the step off without removing it. Its members run nothing. A card that reaches it is recorded as skipped and follows the route named by `whenDisabled`, including any approval on that route. |
| `repository` | `none`, `optional` or `required`. Defaults to `required` | Choose the card folder, use an existing repository when available, or require a checkout. See the [factory contract](#factory-contract). |
| `exclusiveTarget` | Boolean, default false | When enabled, runs one opted-in step at a time for the same repository and base on this server. |
| `maxReworkAttempts` | Nonnegative integer, optional | **Maximum automatic rework attempts** per card at this step. Leave blank for no rework limit. Zero pauses before the first marked return. |
| `askAfterVisits` | Positive integer, older boards | Setting a rework limit replaces this setting. Use only one. Ask the owner before automatic routing to this step after this many reported visits on this board and card. A reply permits another visit. |
| `retainBranch` | `true` or `false`, default `true` | When enabled, protects the remote card branch once the step starts. Kugg still releases a clean worktree. See the [factory contract](#factory-contract). |
| `whenDisabled` | One of the step's outcomes, optional | The outcome a card follows while the step is off. Required when a step that is off has several routes. A step with one route follows that route. |
| `routes` | Nonempty ordered list of route objects, required | Declares the possible exits. The runner follows one route after the step produces its outcome. |

### One entry under `agents`

Each member runs an agent with a primary skill, instructions, or both. A skill can describe a command and ship scripts for the agent to execute.

| Field | Type and default | What you set |
| --- | --- | --- |
| `skill` | Primary skill ID, optional | Loads role instructions and defaults from the library, e.g. `workflow/spec`. |
| `name`, `description`, `access` | Optional | Display name, purpose and worktree access (`read-only` or `write`). |
| `instructions` | Board-relative Markdown file | This agent's own instructions. Reuse the same path from another step. Shared step instructions also reach this member. |
| `output` | Result name, optional | A unique name on the board, up to 80 letters, digits, spaces, hyphens or underscores. Keep it stable when replacing the implementation. |
| `format` | `text` or `object`, optional | A named agent result defaults to text. Each runner action defines its format. |
| `action` | Registered runner action, optional | Choose one [runner action](#connect-steps-in-the-editor) instead of an agent. The result uses the member ID. |
| `id` | ID, required unless `skill` is set | Member name for status and reports, e.g. `accessibility`. Defaults to the primary skill name. Must be unique within this step. |
| `skills` | Optional list of skill IDs | Assign skills to this entry, for example `skills: [review/design-review, review/performance-review]`. Resolution checks board, workspace and global skills in that order. |
| `harness` | `claude`, `codex`, `copilot` or `inherit`, default `inherit` | The agent CLI this member runs on. `inherit` uses the step's, then the job's. |
| `models` | Ordered list of model IDs, default inherited | First choice followed by fallbacks. An empty list inherits the step's preferences. |
| `icon` | Icon name or emoji, optional | Symbol for this member's status. An entry without one uses the dashboard's default symbol. |

On a Git-backed board, the runner restores the worktree after a step whose members are all read-only. Their reports stay in the card directory. Put read-only reviewers in their own step if you want that guarantee. An assignment can set `access` explicitly or inherit it from its primary skill. With no separate primary skill, `instructions: ./skills/<id>/SKILL.md` loads the same access and tools as that board-local skill. A skill never chooses a model: the step and member do.

A saved board version resolves skills only from the files frozen with it. Adding a global skill with the same short name cannot change the permissions of a card in progress. The editor shows inherited access without writing it into the member when you edit a different field.

Declare `access: read-only` or `access: write` on the member or skill when the tools have no known default, for example `tools: Read, apply_patch`. Legacy skills that only use Read, Grep and Glob keep read-only access. Existing declarations of known write tools retain write access.

### Expert skills for consultations

Choose a step's members and their shared instructions in the workspace’s **Boards** tab. For advice on a waiting card, add an expert in the skill library under `experts/<id>/SKILL.md`. The dashboard lists these experts in **Get advice**. For example, the packaged `experts/architect` skill declares:

```yaml
name: Architect
description: Advises on system boundaries, contracts and recorded decisions.
icon: spec
access: read-only
skills: [review/design-review, docs/to-adr]
```

Place these fields between `---` lines at the top of `SKILL.md`, followed by the expert's instructions. The `skills` entries reference other library skills. Scripts can travel alongside `SKILL.md`. A skill's optional `tools` header describes provider tools. Set `pushes: true` in a skill that needs the job's branch on the Git server, such as one that opens a pull request. Kugg then [checks and pushes](#when-kugg-pushes) before that skill starts. There is no separate tool list to configure on the board.

### Choose models and control execution order

The following fragment configures two members of the same step. The job is using the Claude CLI in this example. Use model IDs or aliases accepted by the CLI and account running your job.

```yaml
execution: sequential
models: [sonnet]
agents:
  - id: inspect
    instructions: ./agents/neighbor.md
    models: [opus, sonnet]
  - id: summarize
    instructions: ./agents/handoff.md
```

`inspect` requests `opus` first. If the CLI reports that model unavailable before any work starts, the runner tries `sonnet`. An ordinary task failure follows the failure path. `summarize` starts after `inspect` finishes and inherits the step's `sonnet`. A member uses its own list first, then the step's. Removing every model list makes both agents inherit the job's starting model. With no starting model, the selected tool uses its default. Set `execution: parallel` when each agent can work independently.

Model IDs start with a letter or digit and may contain letters, digits, dots, underscores, colons, slashes and hyphens. Changing models keeps the step's harness. Use a model ID the harness understands.

### Choose a harness per step

A job gets its harness and model from where it starts. On **New job** they are the harness and model you choose. Choose **Default model** to let the harness decide. This is the **Automatic** setting in Harnesses. Through `/factory` they are the CLI you run in and its session model. **Inherit** uses the job’s settings for the step and the step’s settings for each agent. Select **Automatic** under **Model** to choose within that harness at run time. The harness selector lists tools added in **Harnesses**. The model selector lists models for the selected harness. When the harness depends on the job, you can choose from the added harnesses’ models. Kugg checks availability when the agent runs.

Omitting `harness` and `models` is equivalent to `harness: inherit` and `models: [inherit]`.

With **Automatic**, the Codex and Claude adapters look up the latest listed Sol or Sonnet version. High or Max reasoning, or a job using several repositories where the agent writes or receives multiple report references, prefers Astra or Opus. A missing family leaves the choice to the CLI. This rule estimates the work from the assignment. It makes no prediction about actual cost or accuracy. Pin an exact ID for a reproducible model request.

Copilot uses native Auto when reasoning is inherited. An explicit level requires a model advertised for that level by the signed-in account. The adapter checks the SDK catalog because the static CLI help can include unavailable models. If the adapter cannot confirm any model supporting High, it runs native Auto with inherited reasoning. The card events and run log explain that High was requested and omitted. This exception applies only to Copilot Automatic with High. The log records how Automatic resolved. The reported model still comes from the session.

**Reasoning** controls how much effort the selected model can spend on the task. Choose **Inherit**, **Low**, **Medium**, **High** or **Max** on a step or agent. In YAML, omit `effort` for Inherit. An agent's explicit value takes precedence over its primary skill's default, then the step's value. With no preference the CLI uses its own settings. Available levels depend on the CLI and model.

The supplied review and review decision steps inherit the job’s harness. Both the steps and their agents explicitly set `models: [automatic]`. Changing a step’s model leaves each explicit agent selection in place. Choose **Inherit** on an agent to follow the step’s model. Copilot receives `--model auto`. Claude Code and Codex use their configured defaults. The security reviewer alone requests `effort: high`. Changing effort keeps the same model selection rules. When a linked template upgrades from the previous review defaults, locally edited review steps keep their settings.

In the job's runs table, compare the model and reasoning level reported by the CLI with the settings requested for that run. **Not reported** means the CLI supplied no matching evidence. For Codex, Kugg also checks the matching local session header for that thread and working directory. The run log records the requested and reported values separately. A configured level cannot confirm how much reasoning took place.

```yaml
agents:
  - id: security
    harness: codex
    models: [gpt-6.2-sol]
  - id: summary
    models: [sonnet]
```

`security` always runs on Codex with `gpt-6.2-sol`, wherever the job started. `summary` runs on the job's harness with `sonnet`. A pin applies even when New job chooses another harness or model.

- **A model the harness does not list.** When the runner lists the harness's models, Kugg skips models the harness does not offer. If none is left, the member runs on **Automatic**. A runner that lists no models tries the model as written. A model the CLI rejects then falls back as usual.
- **An inherited model on another harness.** Kugg keeps the job’s model if the selected harness also offers it. Otherwise the agent uses Automatic. For example, an agent pinned to Codex cannot inherit Opus from Claude Code.
- **A harness not added in Harnesses.** The member runs on the job's harness with Automatic. If the harness is added but no runner has it online, the step waits for one.

The run shows the harness, the model and the reason, such as **from job**, **pinned on step** or **Automatic: Claude Code does not offer gpt-6.2-sol**. A fallback is also logged on the card. The editor offers only added harnesses and suggests their models. It warns when a pinned harness does not list a model. In **Harnesses**, the removal dialog lists the steps that pin that harness.

### Assign skills and edit their source

For an ordinary change, assign `docs/documentation-workflow` to the author. It covers both where the answer belongs and what needs updating. If a reader would do nothing differently and the examples still work, leave the guide alone. The approval step checks the reviewed revision. Send missing documentation back for correction before approval.

New boards use `workflow/intake` for classification and `workflow/build` for agreed wording changes. Existing assignments to `workflow/triage`, `workflow/text-edit` or `docs/suggest-doc-modules` can still load their original instructions, tools and outcomes. Local copies keep priority. Saved card versions keep their own files.

**Global** means shared inside this Kugg installation. Start a card with `/factory` in your usual chat. Once the runner takes over, the job uses the skills supplied by Kugg, including board and workspace overrides and declared dependencies. Personal skills, CLI bundles and skills discovered in the checkout stay out of the job's skill list. This applies to both `agentTools: all` and `lean`.

Claude Code runs with slash commands disabled. Codex runs with plugins disabled. Copilot gets a temporary profile with account information and leaves personal settings, plugins and MCP configuration behind. If the runner cannot verify that other Copilot skills are disabled, the run stops before sending the prompt. Update the CLI if it does not support `copilot skill list --json`.

Skill selection is separate from file access. Repository instructions such as `AGENTS.md` still apply, and a shell with access to the runner's files can still read them.

Choose **Add skill** under **Shared skills** to give every agent in the step the same supporting skill. For a single agent, open it and choose **Add skill** under **Supporting skills**. Search by name or ID. Removing an assignment keeps the skill in the library.

To understand a skill you inherited, select it in **Skills** and open **Guide**. Start with the question at the top. The diagram shows what the skill checks and how it reaches its result. The example explains what that means for an actual request. Technical details cover the evidence, files or tools involved. Use **Used in** to find assignments on your boards.

Open **Skills** in the sidebar and choose a board. **Active** shows the version the board would use for each skill ID. **Used in** shows actual assignments. The list identifies each source. **Source** switches between versions. The path above the title follows the selected file. Shared dashboards show paths relative to Kugg home or the repository.

Here, **Orchestrator** is selected, but **Design brief** is a global skill that every workspace shares. Check **Source** and the path before editing a file other boards share.

[![Skills showing the global Design brief skill and its path under ~/.kugg/skills](screenshots/skills.png)](screenshots/skills.png)

| Source in priority order | Who uses this version? |
| --- | --- |
| Board | Only the selected board. A board copy takes priority over every other version. |
| Workspace | Boards in this workspace without their own copy. |
| Global | Any board without a board or workspace copy. Editing this file can affect several workspaces. |

For a change on just one board, open the active skill, choose **Edit skill**, select the board under **Save to** and check its name and the path. **Save copy** copies the entire skill folder, including companion files, and applies your edit to the new copy. **Cancel** leaves no copy. For a global skill with no workspace version, the editor selects the workspace. To update an existing copy, select it under **Source** first. New jobs pick up changes when they snapshot the board.

**Form** shows the name, when to use the skill, its access and its tools as fields, with the instructions beside a preview. Changing a field rewrites only that part of the header. Choose **Source** to edit the whole file, including keys the form does not show. Text such as `{{job_dir}}` is highlighted because Kugg fills it in when the skill runs.

Turn off template updates for a board before customizing its inherited YAML. Local skill edits and board-specific skill copies survive refreshes. In a repository workspace, the generated `.boards/` directory is ignored by Git by default. Use workspace skills for changes you want to share through Git.

Choose **New skill** to select a destination and folder, or **Upload files** to import Markdown skills. To add a script or reference to an existing skill, open **Files** and choose **Upload file**. Uploads replace matching files. Select a companion file to edit or delete it. **Delete skill** removes the selected version and all its companion files after confirmation. A lower-priority version can then become active.

To assign a skill, add its ID to the agent in the step file.

```yaml
agents:
  - id: code
    skill: review/design-review
    skills: [review/performance-review]
```

**Board & skills** groups steps under their board column. Skill nodes show explicit assignments, including a skill used directly as the agent's instructions. The inspector lists additional references found in role Markdown separately. Installed skills stay in the library until assigned or referenced. The map describes configuration. To see what an agent actually did, open its job report.

### Document a reusable skill

The shipped workspace skills include an optional `GUIDE.md` alongside `SKILL.md`. This is the reader's guide shown in the **Guide** tab. The selected version's own files determine what is shown. You can add or edit this Markdown file through **Files**. Keep the guide with the skill when changing its purpose or returning different results.

Use the skill's own `SKILL.md` as the source for its guide. A reader opening **Guide** should be able to answer these questions:

| Question | What the skill explains |
| --- | --- |
| When would I use it? | Its task and scope, with a short description in the frontmatter. |
| What does it need? | The request, files, evidence or tools it uses. Name any required input and explain how to handle its absence when that affects the result. |
| How does it decide? | Show each meaningful fork in a short diagram. Label the branches with conditions a reader can recognize. For a skill that follows one path, show the steps in order. |
| When does someone need to respond? | If the skill needs a decision, say who decides, what they are asked and what evidence or options they receive. Give a realistic example. |
| What comes out? | The report, change or other deliverable, including the meaning of any verdicts and what remains uncertain. |

Use a small decision table or Mermaid diagram when conditions produce different results and prose is hard to follow. Put longer examples and diagrams beside the skill and link them with a relative Markdown link. Update the linked material when the decision changes. A short skill can fit entirely in its entry file.

For example, a mutation check can report that a fault survived, all relevant faults were caught, or the measurement could not finish. Its diagram ends at that judgment. A board that uses the skill assigns the member and maps its reported outcome to a destination or approval in the step YAML. A second board can consume the same judgment differently. The board's **Routes** map shows those transitions.

### Follow a skill's references

Select an assigned skill in **Board & skills** to open its reference explorer. The source pane shows the exact file for the selected board, or for the board version a selected job ran on. **Referenced here** lists local files linked from that document. Follow a file to inspect its own references. Use the breadcrumb to go back, or close the explorer to return to the same step.

For example, the observability agent is assigned `observability-review` in YAML. Its `SKILL.md` links to `signal-bars.md`. The explorer shows that file alongside the table's description. The agent's separate instruction to consult `add-feature` appears in the step inspector under **References from observability instructions**.

In a skill document, use a relative Markdown link such as `[Checklist](references/checklist.md)`, or write an existing local file path in inline code. To link another workspace skill use `[Test conventions](../add-test/SKILL.md)`. The explorer follows references to supported text files within installed workspace skills. A reference describes guidance available to the agent. The job report records what the agent says it consulted.

### Say what the board is for

A step's instructions say what to do in that step. Nothing in them says why the board exists, so an intake agent cannot tell a request that belongs here from one that does not, and a reviewer cannot tell which trade-offs the board accepts. Keep the purpose in a File resource and reference it under `instructions` in the Board spec.

```yaml
id: support
name: Support triage
start: triage
instructions: ./instructions.md
```

```markdown
This board fixes customer-reported bugs in the order service.
In scope: bug fixes with a failing test that shows the fault.
Out of scope: new features and changes to the public API. Reject them at intake.
Done means: the fix is merged and the test that showed the fault passes.
```

The runner puts the text at the start of every agent's prompt on the board, followed by the column instructions, shared step instructions and the agent's assignment. The step's instructions win where they are more specific. The file can use `{{include:<agent>}}` and `{{skill:<name>}}` like a task file. In the dashboard, write it under **What this board is for** when you create a board, or in the board's panel in the editor. In the guide's **Flow map**, every step shows it under **What this board is for**. A card keeps the text it started with.

Keep it to a few lines: it is in every prompt, on every visit. Agents read project files and the repository's own coding conventions. Put how reports are written in `presentation.md`, and a decision you make on a card in `memory/`.

### Set presentation conventions once

Edit the File resource with ID `presentation.md` on this board. The runner adds it to each agent's prompt on this board. Use it for user stories, acceptance evidence and the wording of questions that appear on cards. Keep domain checks in the assigned skill. The dashboard renders the resulting Markdown.

### What to put in an agent's instructions

Describe the work, the evidence to examine and what to include in the report. The runner adds a section to every prompt with the facts of the run:

* the request file `feature.md`, the job folder, the worktree, the card's branch and the branch it started from
* the card's latest visits: which members ran, what each returned and where its report is
* in a sequential step, the reports of the members that ran before this agent in the same step
* the owner's answers and instructions for this step (`response-*.md` and `instructions-*.md` in the job folder)
* the file to write the report to
* the step's outcome IDs with their `when` text, and the file to write the chosen ID in
* how to ask the owner: write `ASK` as the outcome and open the report with the question

See [card titles and fields](#write-card-titles-and-fields) and [task placeholders](#task-placeholders) for the values an agent can read and write.

### Write card titles and fields

An agent can name the card and say what kind of work it is. The request can be a paragraph, and a card needs a title and a type to be told apart on the board. Both are files next to the report, and the shipped intake agent writes both.

| File | What the agent writes | What the runner does |
| --- | --- | --- |
| `<report>.title` | One line of at most 140 characters. | Replaces the card's title. |
| `<report>.type` | One CardType ID from the saved board, for example `shipment`. | Sets the card's type when it has none. A request prefix such as `shipment: Fill basket` sets the type first. |

To use the same check as Intake, include `kugg_decide(card-type)` in the primary skill's
`tools` list. On a single-agent entry step with an untyped card, the runner offers the
types that collect fields there. If none collect fields there, it offers all types on
the saved board. The step's selected model chooses one ID and writes it to
`<report>.type`. The runner checks the ID against that list before applying the fields.
Use `ASK` and omit the file when the owner needs to clarify the request. The board's
route outcome stays separate. A type the owner has already supplied takes precedence.

This report channel works with MCP disabled. Other clients can use
[`kugg_decide`](mcp.md#validate-a-choice) for any question with a fixed set of options.
Both paths validate the current model's answer locally without calling another model.

Exact IDs take precedence over shorthand. The shipped board accepts `story`,
`bug`, `issue` and `task`, plus the aliases `feature`, `feat`, `fix`, `defect`,
`improvement`, `debt`, `chore` and `refactor`. In a CardType spec, set
`aliases: [repair, amend]` or enter comma-separated names in **Aliases**.
Aliases are case-insensitive. Use `aliases: []` to disable shorthand.
Set `starter: "Fix the bug where [what goes wrong]"` or fill in **Starter** to offer
that text on New job. Brackets mark what the owner replaces. A starter is one line of at most 300 characters.
Leave it out to offer none.
Omitted lists keep compatible defaults for legacy IDs. A board without any
CardType definitions retains the original shortcuts. Unknown prefixes stay in the request.

The type selects the card's colour, icon and field definition. The shipped board keeps each definition
in a CardType resource identified by the type ID. For example, a story has an **Intent** field and a bug has
**Reproduction and expected behaviour**. All four include acceptance criteria.

Each field has a stable `id`, a display `label`, a `type` (text, markdown or scenarios), a
`description` and an optional `icon`. Use `instructions: ./card-types/scenarios.md` to supply
longer guidance. The title is shared by all cards and intake writes it.

Assign a field to a step and one of its agents in the field definition. For example, an Approval agent can write a summary:

```yaml
- id: summary
  label: Approval summary
  type: markdown
  description: Explain the decision and cite the verification evidence.
  fillAt: approve
  writer: approver
```

At that step the writer receives the field description and any referenced Markdown. The runner reads the matching heading from that agent’s report and saves the field on the card. Other fields keep their values. Omit `fillAt` and `writer` to leave the field unassigned. **Details** shows the fields above the conversation. Each scenario keeps its AC ID and the visit that wrote its field determines which acceptance reports count.

### Task placeholders

A task file can use these placeholders. The runner fills them in before the agent starts. An unknown placeholder is left as written, so a typo shows up in the prompt.

| Placeholder | Becomes |
| --- | --- |
| `{{job_id}}` | The card's ID. |
| `{{card_title}}` | The current title of the card. |
| `{{job_dir}}` | The job folder: the request, the visit folders with reports, and the owner's answers. |
| `{{card}}` | The request file, `feature.md` in the job folder. |
| `{{config}}` | The board's settings in `config.md`. |
| `{{repo_root}}` | The main checkout of the repository. |
| `{{worktree}}` | The card's worktree. It is the agent's working directory. |
| `{{branch}}` and `{{base}}` | The card's branch, and the name of the branch it started from. In Git commands, compare with the commit the prompt points out. The runner fetches the base branch from `origin` and does not move a local branch of that name. |
| `{{output}}` | The report file this member must write. `{{output}}.title` names the card and `{{output}}.type` sets its type. |
| `{{member}}` | This member's ID in the step. |
| `{{ref}}` | The card's reference: the ticket it came from. Empty when the card has none. Enter it in the optional reference field when creating a job. |
| `{{stall_minutes}}` | The `stallTimeoutMinutes` setting from the repository's settings. |
| `{{include:<name>}}` | The text of `agents/<name>.md`, without its header. |
| `{{skill:<name>}}` | The path to the board's `skills/<name>` folder. |

For a custom role, place shared instruction text in its referenced File resource or reference a skill by its library ID. Keep the scripts and references it uses alongside `SKILL.md`.

## Add a reviewer to Dark Factory

Create `skills/accessibility/SKILL.md` in the workspace with the review instructions, then append this entry to the existing `agents` list in the `review` Step document:

```yaml
  - id: accessibility
    skill: accessibility
    access: read-only
    icon: ui
```

The reviewer receives the shared Review instructions and its own accessibility checklist. Reuse the same checklist by selecting its path on another assignment.

The new reviewer uses the same `CHANGES` and `PASS` routes as the other reviewers, and it can ask the owner like any agent. Keep `execution: parallel` on the step to run them together, or set `execution: sequential` to run them in list order. To choose a model for this reviewer, add `models` to its agent entry. Leaving it out inherits the step's model preferences, then the job's starting model or tool default.

## Route and approval fields

Routes describe work outcomes: what the step found or produced, and where the card goes next. A question for the owner is not a route. Any agent can ask at any step.

**Leads to** defaults to **Next step** on new steps and routes. The line below shows the current destination. The card goes down the column, then to the first step of the next work column, skipping state columns. After the last work step it goes to **Done**.

Moving a step or column updates these destinations in the draft. Select a named step to keep a route fixed. Each **When** can have its own destination. Publishing keeps jobs already in progress on their original board version.

### One entry under `routes`

| Field | Type and default | What it controls |
| --- | --- | --- |
| `outcome` | ID, required | Exact result that selects this route. Each outcome is unique within the step. For an agent decision, choose names that describe your process, e.g. `CLASSIFIED` and `SENSITIVE`.|
| `when` | Text, required for every outcome except `completed` | For an agent decision, describes when to choose this ID. Write an instruction in ordinary language.|
| `to` | Required | Use `to: '@next'` for **Next step**, a step ID or a declared state for a fixed destination, or `workspace/<board>/<step>` for a handoff. An approval on the route takes place before the move. |
| `delaySeconds` | Integer from 1 to 86400, optional | Earliest start of a step on this board, measured from route selection. The card stores the UTC deadline across server restarts. An owner checkpoint may delay it further. Requesting rework clears the deadline. The wait holds no agent or runner assignment. Each actual visit counts towards limits. Omit for immediate execution. |
| `measurement.result` | Optional | `passed` or `failed` for a check, `neutral` for ordinary progress or a planned wait, `unknown` for an inconclusive check. Omission leaves the decision unclassified. |
| `measurement.rework` | Boolean, default false | **Counts as rework** tracks corrective work for Insights and counts toward the receiving step’s automatic rework limit. |
| `measurement.question` | Optional | Reason if this route pauses for a person. Choose `approval`, `clarification`, `missing-input`, `quality`, `technical` or `unknown`. Active approval checkpoints default to `approval`. |
| `measurement.delivery` | Optional | Mark the outcome `delivered` or `declined` if it ends the job. |
| `approval` | Object, optional | Requests a human checkpoint on this route. Without it the runner proceeds unless the destination is `needs-human`, the card has reached a board limit, or the route returns to a workspace the run already visited. |
| `approval.mode` | `always`, `trial` or `unless-auto`, required inside `approval` | `trial` shows the proposed destination and waits. `always` pauses every time this route is selected. `unless-auto` pauses on ordinary runs and proceeds when the job was started with **Auto checkpoints** enabled. |
| `approval.question` | Text, optional | Fixed prompt to show. Omit it to show the reports of the members that chose the outcome. When they wrote nothing, the runner asks whether to continue. |
| `approval.onRework` | Step ID, optional | Enables **Request changes** and sends the feedback to this step. Without it the person can still answer the question. |

### Who returns the outcome?

* **A task with one automatic exit.** Use a single route `{ outcome: completed, to: done }` and omit `when`. After a successful report, an absent or empty outcome means `completed`. Explicit `completed` and `ASK` are accepted. Any other outcome on this automatic route gets one retry, then the card fails at this step. A skill whose only job is “write a summary” can use this form.
* **An agent deciding between named outcomes.** The runner adds the configured outcome IDs, their `when` text and the return format to the prompt. The agent writes its report and the chosen ID in a separate `.outcome` file. Your skill can focus on how to check the issue. The runner matches the ID without regard to case. An agent that finishes without a valid ID gets one more run with the format repeated. The report it wrote stays in place for that run, so it only has to finish it. A second miss fails the step.
* **An agent asking the owner.** The agent checks existing answers and available evidence first. An issue that another step can resolve follows the matching route. When the owner needs to decide or provide information, the agent writes `ASK` and opens the report with the question and options. **Send answer** runs the asking step again with your reply. In a sequential step, later agents wait. A planned approval follows its route instead.
* **An existing route named `ASK`.** The route keeps its condition, priority, destination and approval. For this step the runner supplies `@ask` for questions to the owner. Kugg handles the distinction automatically. For a new internal route, pick a descriptive outcome such as `UNCLEAR` and write its **When** in plain language.
* **Several members deciding.** Parallel agents finish their reports. A question for the owner takes priority. Otherwise the first route in list order chosen by any member wins. In the full Dark Factory review, `UNCLEAR`, `CHANGES` and `PASS` all reach Review decision. That step reads every finding and sends any unresolved owner decision to **Needs you**.

The `when` text is guidance for an agent. The runner never evaluates it.

### Let simple jobs proceed and stop on risky ones

Put the checkpoint on the route that needs a decision. For the [Write handoff example](#build-a-board-that-asks-for-help), replace **only** the `routes` section in the `check-issue` Step document with this version to require approval for a sensitive handoff.

```yaml
routes:
  - outcome: SENSITIVE
    when: The issue is classified but the handoff would disclose customer information.
    to: handoff
    approval:
      mode: always
      question: May the writer prepare this handoff using the proposed scope?
      onRework: check-issue
  - outcome: CLASSIFIED
    when: The issue is classified and the handoff contains no sensitive information.
    to: handoff
```

| What the agent returns | What the person sees | What happens next |
| --- | --- | --- |
| `CLASSIFIED` | The card moves to **Write handoff**. | The writer runs immediately, even on an ordinary run. |
| `ASK` (no route) | **Needs you** shows that an answer is required. Opening the card shows the agent's own question. | **Send answer** saves the response and reruns `check-issue`. |
| `SENSITIVE` | The fixed approval question appears when the person opens the waiting card. | **Send answer** continues to `handoff`. **Request changes** sends feedback to `check-issue`. |

The two pauses do different jobs. An agent asks when it cannot finish its work without a decision. An `approval` is a checkpoint the board's owner wants on a route, whatever the agent thinks.

The action selects the destination. Typing “please revise” into **Send answer** still follows `to`. Use **Request changes** to follow `onRework`. A route to `rejected` with `onRework` is a suggestion to turn the job down. Any answer to it, from the dashboard, `kugg answer` or `answer_card`, follows `onRework` so the job is looked at again. Cancel or archive the job to accept the rejection. The engine saves the text for the destination step in both cases.

## Run and resume

Open the card to see its available actions. Over MCP, `get_card` lists them.

| Card condition | Available actions |
| --- | --- |
| Waiting for a response | **Send answer** follows the pending destination. For an agent's question that is the step that asked. **Request changes** appears when the checkpoint has a rework destination. **Get advice** asks an agent first. **Cancel job** closes the card. |
| Interrupted in a working step | **Resume** continues the step. Members that already delivered their report in that visit are not run again. **Resume with instructions** starts a fresh visit to the same step with your message. **Cancel job** preserves the branch and closes the card. |
| Failed with a recorded step to retry | **Resume** retries that step. **Resume with instructions** retries it with your message. **Cancel job** closes the card. |
| Running | **Stop run** stops the card wherever it runs: in a terminal, in the dashboard or on a consultation. The dashboard first shows which agents stop and asks you to confirm. The card becomes interrupted, stays in its step and keeps its work. |
| Ended | No actions are offered. History is still available. |

**Stop run** and **Cancel job** are different. Stopping interrupts the agents that run now: the card stays on the board in the same step, and you continue it later with **Resume**. Nothing is started again from intake. Cancelling closes the card for good. Both ask for confirmation in the dashboard.

To get a card out of a step it cannot finish, stop it. Then choose **Resume with instructions** to tell the agent what to do differently, or **Cancel job** to close the card. The runner stops within a few seconds and ends its agent processes.

At a human checkpoint, **Send answer** records your text as feedback and immediately follows the pending route. A reply such as `A` is feedback for that route. The dashboard refuses an answer shorter than two characters, so write `A.` or `option A`. An answer is always text for the agent: the word `cancel` in an answer does not cancel the card. To end the job, choose **Cancel job**. Cancellation closes the card in the `rejected` state with a **cancelled** decision, preserves its worktree and starts no further agent.

If an owner cannot be inspected after a machine changes names, Kugg checks the exclusive card lock at startup and when you stop the run. A free lock on recognized local storage lets Kugg mark the card interrupted. On shared or unrecognized storage, choose **Stop run** and confirm **Release job** only after verifying that the previous runner stopped.

### Continue on another computer

Both computers must use the **same server**. A local container on the first laptop cannot
serve the second one when the laptop is asleep. On the other computer, open Kugg in the
checkout, select **server → Remote**, enter the same private HTTPS address and enable personal
execution only if you trust everyone with access. Use the same Git name and install the
agent CLI used by the card. Steps running without Git need no checkout.

1. Open **Runners**. Check the computer name, available CLIs, runner type and online status for this workspace. Two workers on one computer can have different six-character suffixes. A renamed computer keeps its [first name](runners.md#dashboard-handoff).
2. On an active job, select the runner name. If contact stops, the card shows the remaining time on the lease. Leave it alone while reconnecting. After expiry a matching runner can retry automatically. Closing a chat window alone normally leaves the background runner working.
3. On an interrupted or failed personal job, choose **Resume in CLI**. Copy the command and paste it into your agent CLI on computer B. The bundled `/factory` skill checks the original card, then asks this computer's personal runner to retry that step. The server checks the copied address and interruption time. If either has changed, verify the server and get a new command. No job starts by copying alone.
4. To resume directly in the dashboard, choose **Resume…**. The default is **Automatic**. To select a machine, expand **Advanced options → Resume on**. **Refresh** checks again after starting a runner. Confirm the named destination with **Resume** or **Resume with instructions**.
5. If the chosen machine goes away before claiming the step, the card waits. Use **Stop run** and choose again once it has stopped. A successful claim consumes the selection. Later steps use normal matching.

**Resume in CLI** keeps the agent, repository, owner and card. The personal runner reports
the result to the same server and the board decides what happens next. Use **Take over in CLI**
to claim waiting work when the assignment itself needs to change. A personal retry does not
grant a colleague access.

A different computer can recover accepted commits from the shared Git remote, plus files and
reports already delivered to Kugg. [Encrypted recovery](#recover-unfinished-code) can also restore the last saved
file changes on a paired personal runner. Newer edits and the previous chat remain local. **Auto checkpoints** controls approvals and makes no file backups.

### When an agent gets stuck

The runner watches every agent run the same way, whichever CLI runs it. No model is involved.

| What happens | What the runner does |
| --- | --- |
| The agent makes the same call, or the same two calls in turn, `repeatLimit` times in a row | Stops the run and starts it once more, telling the agent what it was repeating. A second stop fails the card with that reason. |
| The agent produces nothing for `stallTimeoutMinutes` | Stops the run and starts it once more. A second stop fails the card with that reason. |
| A run takes longer than `--timeout` | Stops the run and fails the card with that reason. |
| The agent finishes without its report or without a valid outcome | Starts it once more with the format repeated. A report that only lacks its outcome is kept for that run. A second miss fails the card. |
| The card keeps moving between steps | Pauses at `maxVisits` and asks you. |

An agent gets one extra run, not one per reason. A card that failed this way shows the reason and the agent's last action. Choose **Resume with instructions** to tell the agent what to do differently, or **Cancel job**. You can also stop any running card yourself with **Stop job**.

### Remember a decision

When you answer a question whose answer holds for every card, tick **Remember this decision for future cards on this board**. The runner saves your decision as a file in the board's `memory/` folder. The file's header records where the decision came from.

| Header field | What it holds |
| --- | --- |
| `card` | The card the decision was made on. |
| `step` | The step that asked. |
| `date` | The day you answered. |
| `asked` | The question, shortened to one line. The **Memory** view shows it. |

Only the text below the header reaches agents. The question stays in the header because an agent wrote it, and it must not reach other agents as your word. Write the decision so it can be read without the question.

Every agent on that board is told to follow the remembered decisions and not to ask about them again. They are read from the board's folder, so a decision saved now reaches cards that are already running. Open **Memory** in the dashboard to read, edit, add or delete them. They are plain Markdown files. The header is optional. A file you edited by hand whose header is broken is read as plain text, header included, so a slip never stops the agents of a board.

Memory belongs to a board, not to a step. Write the decision so it says when it applies. Keep the list short: every entry is part of every prompt.

### Ask an agent before you answer

Experts use the card’s starting model. If the card has no starting model, the selected runner uses its default.

In **Jobs**, choose **Respond** to open the card's **Conversation**. Expand **Not sure? Get advice from an expert first**, choose an expert such as the architect and select **Get advice**. No agent is chosen for you, and you do not need to write anything first. The agent reads the card, the question and the change so far, and writes `consult-<visit>-<agent>.md` in the job folder with a recommendation, the options and a draft answer. The section shows that the agent is being asked, lets you stop it, and shows the advice when it arrives. You can close the window meanwhile: the advice is saved on the card. **Use as draft answer** puts the draft into your answer for you to edit, below anything you already wrote.

[![Conversation on #009 with the specification question, an architect consultation, the answer field and the People panel](screenshots/respond.png)](screenshots/respond.png)

The advice never moves the card. You still choose **Send answer** or **Request changes**. The agent runs read-only with its own models, comes from the board as it is now, and its run counts in the card's cost. One question takes at most three consultations.

The expert's skill supplies its role. The shared `workflow/consult` skill supplies the advice format and can refer to `{{question}}`. Kugg uses its built-in consultation instructions when that skill is absent.

If you ask the same agent on every card of a kind, add it to the board as a step.


Choose **Respond** and then **Send answer**, or answer through `/factory` (`answer_card`). Select **Request changes** when the route allows it. **Resume** retries a failed or interrupted run. A paused question remains paused. Each active step is leased to a worker. Open the card to see its current state, reports and available actions.

## How the Dark Factory board is configured

The Dark Factory board comes from the template shipped in the CLI. It is an example of configuration, not engine behaviour: steps with skill-driven agents. Every rule described here is text in a file of your board, and you can change it there. [Open the shipped steps](../src/Kugg.Core/Boards/Template/).

```text
intake → spec → build → gate → [mutation for elevated risk] → acceptance → pr → review → docs → approve → merge → merged
```

In the demo, #006 is running **Merge** in **Deliver**. Card #001 is waiting in **Needs you**. Choose **Respond** or select the speech bubble to open its question.

Hover over the icon before a card title to see where the job started. The board icon means **Dashboard**. A CLI icon identifies the client reported at creation, even after another agent takes over. A robot means the CLI/MCP request did not identify a client. Select the initials for the people involved.

[![Dark Factory showing #006 running in Deliver and #001 awaiting an answer in Needs you](screenshots/board.png)](screenshots/board.png)

**Needs you** is the first column on Kugg’s own boards. Boards that follow a template get this order on upgrade. A board you edit yourself keeps its order. Drag the column header in the board editor to move it.

**When does a card move to Needs you?** A question, an approval checkpoint or a pull request requiring human action moves the card to **Needs you**. Use **Open pull request** for a decision on the provider. A pull request waiting only for automated checks stays in **Approve**. Answering an agent resumes that step. Approving follows the route. **Request changes** follows its rework destination.

In the board editor, **Cards shown here** controls which cards a column displays. **Waiting for you** corresponds to `needs-human`. Earlier boards without that state use the board’s `questionColumn`. Kugg still reads older files with a step-level `questionColumn` or `resumeAfterQuestion` for compatibility. These settings no longer redirect new questions or replies. A card already waiting keeps its saved answer destination.

An accepted card needs verifiable criteria. A small change can carry them directly from intake. A failed check or a change request goes back for correction. Documentation that creates a commit returns to checks so the resulting revision is tested, accepted, published to the same PR and reviewed before approval.

### Portable project skills

Dark Factory and the Enterprise delivery boards assign [project-stack](../src/Kugg.Core/Boards/Guidelines/project-stack/GUIDE.md) for implementation and checks. It looks at the repository on the card. The agent reads applicable guides for .NET, JavaScript/TypeScript, Python, JVM, Go and Rust on demand. A mixed change may need several. Other stacks use repository instructions, manifests and CI. The C# guide applies only to C#.

For your own board, add `guidelines/project-stack` to a member's supporting `skills` and direct the member to use it for the affected paths. You control your own instructions and optimizations. Keep helpers beside their skill and declare supporting skills in frontmatter so the version on the card includes dependencies. The CLI, server and worker packages carry the defaults. New cards use the resolved version of the workspace. A running card keeps its snapshot.

The helpers use Python 3.9+ with its standard library. The detector and commit index also use Git. Kugg does not install these tools. Without them inspect the project, results and receipts directly and disclose any checks that cannot be verified. The optional JUnit/TRX summary and commit index help locate gaps. Always verify the original evidence. Run `python3 -B tools/test-skill-scripts.py` from Kugg for offline fixtures.

### Let a project bring its own rules

Put the rules a project always follows in its `AGENTS.md`: structure, libraries, logging, error handling, test framework and test levels. Link longer guides, decision records and skill files from there with a relative path and say when each one applies.

```markdown
- Adding an endpoint: read [add-endpoint](.agents/skills/add-endpoint/SKILL.md) first.
- Decisions: see [docs/adr](docs/adr).
```

The shipped Specification, Build, Test review and Observability review skills read that file and the links that fit the task. The project's choices come before Kugg's general guides. They never widen the agent's access or the agreed scope. Skills found in the checkout still stay out of the job's skill list, so a skill file without a link may go unread. Add a `CLAUDE.md` with the line `@AGENTS.md` for Claude Code.

When neither the rules, existing tests nor an earlier answer say how to test, the job asks which framework and levels to use and what runs as Regression and Smoke. Answer **ok** to accept the recommendations. The builder saves the decision in the repository. Changed behaviour without saved tests goes back for correction unless you declined the tests in that answer. Bug Factory asks the same questions before it adds a regression test.

Services, APIs, workers and scheduled jobs get error handling, structured logs, traces and metrics as standard. OpenTelemetry is used when the project has not chosen something else. In an existing service that lacks them, the job asks whether to add them now or in a separate job. The Observability reviewer holds new and changed code to the same rules as the builder: record an error once, log what someone can act on, put spans around meaningful work, tag metrics only with a small set of values and avoid tags with the same meaning. Libraries, scripts, documents and static pages get only what applies to them.

### Change health and report comparisons

Checks compare the Git merge base with the tested commit. Use target repository architecture tests, cycle and duplication analysis and the [optional scanner](../src/Kugg.Core/Boards/Skills/review/code-health/measure.py). Run it from a checkout with Python 3.9 or later and the name of the base branch as its single argument. It uses the later merge base of the fetched `origin` branch and the local one. Run `python3 tools/test-change-health.py` from Kugg to verify the scanner with isolated Git fixtures. The [guide](../src/Kugg.Core/Boards/Skills/review/code-health/GUIDE.md) defines the counts and the optional baseline file for forbidden .NET project references. Project tools supply semantic measures including cohesion and cyclomatic complexity. Record missing results with a cause, consequence and next check. A required check that cannot run blocks success.

Any workflow can append a single comparison to the end of the report selected for the step outcome. The optional last line starts with `Comparison: `, followed by two full lowercase Git IDs and one to sixteen distinct space-separated pairs such as `lines=100/108 cycles=0/0 boundaries=?/?`. Names use lowercase letters, digits or hyphens, start with a letter and have at most 24 characters. Counts use up to ten unsigned decimal digits or a question mark for unknown. The engine keeps a well-formed comparison on the corresponding event without changing routing. The learning report carries the comparison with each decision. These values are reported observations, unsuitable for authorizing a merge.

### Mutation tests

Dark Factory and Bug Factory use `HIGH_RISK` after otherwise successful checks to exercise sensitive changed decisions. Ordinary changes proceed directly to independent verification. The mutation skill uses an existing project tool in isolation. An observable survivor or uncovered fault returns the card for a fix. Missing tools, empty samples, disabled steps and incomplete measurements leave a gap. Mandatory gaps block acceptance. Optional gaps require explicit disclosure, a fresh independent challenge and an owner decision for elevated risk.

Acceptance designs a fresh scenario after implementation and before reading proposed tests. Elevated risk requires executing it with a negative control and recording revision, expected and actual results. After rework, repeat the known failure and generate another case. This separates the tasks in time. Shared card files do not provide a private test vault.

Approval checks the publication against each applicable report and its full commit ID. A text-only shortcut must account for its omissions. Merge checks the approved source again, using the provider's expected-head condition or a local immutable commit. These are instructions for the assigned agents. Repository policies enforce merge restrictions.

### How acceptance criteria are verified

The specification carries the rule for its own verification. In the `workflow/spec` skill, each acceptance criterion states a fact that is true when the work is done, followed by a `Verify:` line that says how to show it.

```markdown
## Acceptance criteria
- AC-1 **Given** a protected endpoint
  **When** a request arrives without a token
  **Then** the endpoint responds with 401.
  Verify: integration test — the endpoint returns 401 when the Authorization header is missing
- AC-2 **Given** the updated project
  **When** its package reference is inspected
  **Then** the version is 2.4.0.
  Verify: inspection — Version in src/Shop.Api/Shop.Api.csproj
```

| `Verify:` rule | Use it for | What the builder does | What the acceptance agent does |
| --- | --- | --- | --- |
| unit test | A rule, a calculation or an error path inside one class or handler. | Writes that test. | Finds the test, reads its assertions, runs just that test and reads the result. |
| integration test | A flow across parts: endpoint to handler to store, wiring, serialization, the authorization pipeline. | Writes that test, at that level. | The same. A unit test does not satisfy this rule. |
| command | Something a tool shows: the build, a lint, the package list. The command exits with 0 when the criterion holds. | Writes no test. | Runs the exact command and reads its output. |
| inspection | Something reading shows: a version, a setting, a document, a mapping. | Writes no test. | Reads the files and follows the flow. |

The spec writer picks the cheapest rule that proves the criterion. The builder reports how it showed each criterion. The acceptance agent treats that report as a claim and follows the rule itself. Its report has one row per criterion, `verified` or `gap`. It returns `PASS` only when every row is verified. One gap is `CHANGES`, and the card returns to build with what is missing. The test reviewer checks that the tests sit at the level each rule names, and the approver checks the acceptance report before it approves.

The runner checks that the specification supplies the configured fields and each scenario has a unique AC ID and a verification rule. The acceptance agent checks the evidence. To change the scenario instructions, edit `card-types/scenarios.md`. Edit the workspace copies of `workflow/spec`, `workflow/build` and `workflow/acceptance` to change how their agents specify, implement and verify those criteria.

### Human review on a pull request

The delivery templates publish the pull request before the review and **Approval**. One approver checks the diff, current evidence, applicable rules and live feedback. A verified README wording change with no outstanding obligation goes straight to **Merge**. Hosting the PR creates no review requirement by itself. A risk trigger, earlier correction or repository rule can require human review. When only the risk calls for a person, the job asks you and your yes is enough. It covers that commit alone. When the repository requires a review on the PR, or you list reviewers for it, that review is still needed.

For a hosted PR, give the runner authenticated provider access. Branch protection and required checks at the provider are recommended. Use policy-required reviewers or list trusted reviewers under `## PR reviewers` in the board's `config.md`, one bullet per provider, repository and stable account ID. The skills read this list as instructions. Missing access, unknown identity or an unclear blocker goes to the owner.

1. **Approval** requests independent review on the existing PR only when required. For a confirmed pending decision, `WAITING` schedules another visit to the same step after 900 seconds. [Scheduled observations](#scheduled-observations) can reduce agent calls. Visits still count toward the card limit. Change the interval on that route. No webhook is required.
2. A trusted reviewer can request a specific correction on the current revision. For comments without a revision, use `/kugg fix <full-current-SHA> <requested behaviour>`. Questions, prior revisions, duplicate requests and automated replies alone do not trigger work.
3. **Build** addresses the accepted items. Checks and acceptance run again, the same PR is updated and the review runs on the new revision. **Approval** replies with evidence and requests a fresh decision. Reviewers retain control of resolution.
4. **Approval** verifies decisions on the exact revision. Late objections at **Merge** return to **Approval**. The provider must enforce merge permissions and the expected source revision. Boards that assign review requests and feedback separately can still use the standalone skills.

### Scheduled observations

This optimization is off by default. Enable it only on trusted runners for trusted workspaces. To use it for the shipped approver on a local or remote worker, follow these steps.

1. Independently review [review_snapshot.py](../src/Kugg.Core/Boards/Skills/workflow/pr-approve/review_snapshot.py). Place an identical copy in an absolute, operator-controlled directory outside the checkout, board, job files and other agent-writable paths. Protect the directory, interpreter and PATH from modification by jobs. Set `KUGG_OBSERVER_DIRECTORY` to this directory in the worker environment. Review updates separately.
2. Set `KUGG_REVIEW_SCOPE` to a comma-separated list of exact repository roots such as `https://github.com/acme/cart,https://dev.azure.com/acme/demo/_git/cart`. Use no spaces or trailing slashes. Provide Python 3.9+ as `python3` and authenticated read access through `gh` or `az` on that worker. The script uses [GitHub GraphQL](https://docs.github.com/en/graphql/reference/pulls) or Azure Repos [PR](https://learn.microsoft.com/en-us/rest/api/azure/devops/git/pull-requests/get-pull-request?view=azure-devops-rest-7.1) and [thread](https://learn.microsoft.com/en-us/rest/api/azure/devops/git/pull-request-threads/list?view=azure-devops-rest-7.1) data. Unsupported URL forms require agent inspection.
3. Restart the configured worker. The first visit always uses the agent. Only a verified pending review may begin its report with the URL and digest captured before full inspection. A later unchanged check appears as a tool visit. Changes, incomplete reads, missing tools and script mismatches fall back to the agent. After three consecutive repeats the next visit always uses the agent. Policy changes outside the observed data may therefore take longer to surface. Approval and merge require fresh checks.

The helper forwards GitHub CLI configuration and GitHub tokens only to `gh`. It uses the signed-in Azure CLI profile and `AZURE_CONFIG_DIR` for `az`. After a helper update, review and refresh the operator copy. If the copies differ, Kugg falls back to agent inspection.

For a custom primary skill declare `observer: <id>` in frontmatter and include `<id>.py` beside it. Only a single read-only member on a delayed route back to itself can repeat a wait. The previous receipt must start with `Observation: <key> <digest>`. Use a non-secret key of 1–400 ASCII letters, digits or `._:/-` and a lowercase SHA-256 digest. The runner checks the frozen script against its approved copy, then runs the approved copy with `python3 -I -B` in the operator directory. Treat `KUGG_OBSERVE_KEY` as untrusted input. Validate the resource and return only the digest on stdout within 40 seconds. An observer cannot select a different outcome.

### Pull request metrics

`get_insights.pullRequests` uses the selected cards' creation dates. Count each canonical hosted PR URL once across retries, pushes, handoffs and selected cards. **PRs created** counts confirmed creations. A linked PR can contribute to the review and timing totals even if the factory did not create it. A local merge has no PR. Historic links alone supply neither a creation nor a review mode. Kugg reads reported evidence, without polling the provider or reconstructing missing history.

Human review includes required reviews still pending and actual independent decisions. A human requirement at any point takes precedence over automatic completion. An owner decision that the risk required counts as human too. Other owner questions do not. Missing evidence leaves the mode unknown. Elapsed time runs from provider opening to confirmed merge or closure, including all corrections. Missing or reversed dates are excluded from medians. Active time combines recorded run intervals inside that window, counting overlap once. Other time includes review, queues and gaps in coverage. It cannot be attributed entirely to a reviewer.

#### Record a milestone

A board can add up to eight consecutive lines at the end of the report selected for the step outcome. Each line uses `Milestone: <name> <resource> <UTC-time-or-?>`. For example, a shipping board could report the following observation.

```text
Milestone: parcel.sent https://example.invalid/parcels/123 2026-01-15T10:00:00Z
```

Names start with a lowercase ASCII letter and contain up to 40 lowercase letters, digits, dots or hyphens. Use a canonical HTTPS URL without user information, query parameters, fragments or secrets. Use UTC with seconds, optional fractional seconds and a trailing Z. Use `?` when no timestamp is known. The card retains up to 64 distinct name and resource pairs outside its rolling events. The first occurrence counts once. A later report may fill a missing timestamp. These observations never grant permission or choose routes.

The example PR skills use `pr.created` and `pr.linked` with the original opening time, `pr.human`, `pr.changes` or `pr.automatic` with `?`, and `pr.merged` or `pr.closed` with completion time. Review claims and timestamps come from the reporting agents. Verify important findings against the provider.

### Inspect files on a card

Open a card's **Files** tab. Each row is a file and each dot a use: green in the prompt at launch, blue read, yellow changed, orange searched. **All runs** gives each run a column of equal width with its name and duration. Dots follow the time within that run. A red ring marks a read of a file the run had already read before changing anything, which is a sign of an unnecessary call. Choose a run to zoom in on it, and hover a dot for the time and member. Paths outside the repository are withheld. A read request shows an attempt to open a path. None proves the agent followed the guidance. Check **Changes** for the actual Git diff.

Kugg saves a bounded activity log alongside each CLI log when the attempt ends. It records relative paths and timing without command text or file contents. Up to 2,048 observations fit within 500,000 bytes. Live, older, truncated or unavailable traces fall back to the recent activity on the run. Simple shell reads and searches are inferred. Opaque commands may touch more files. Missing observations cannot demonstrate zero activity.

The optional `guidelines/ai-native-code` skill covers eight principles for finding, changing and verifying a behaviour. The shipped template assigns it for specification, implementation and design review. In an existing customized board, assign the workspace guideline as a supporting skill where applicable. Compare similar cards before and after the change.

### Quality measurements

Select **Counts as rework** on each route that sends work back for correction. On the receiving step, set **Maximum automatic rework attempts**. The first run does not count. In Dark Factory, **Build & test** allows two automatic returns across all marked routes, including its own FAIL and CHANGES from Review decision. Before a third return, the card waits in **Needs you**. An answer permits one more run. WAITING, skipped steps, technical retries and returns that require approval do not spend this allowance. The board safety limit still covers unmarked loops.

For other classifications expand **Quality measurements** on each route. For example, a failed test run or a review that requires fixes can use `measurement: { result: failed, rework: true }`. Classify the successful check as `passed`. Each visit contributes one chosen decision regardless of the number of reviewers or individual assertions. Skipped steps contribute none.

`get_insights` and the template optimization agents use these decisions. They count pauses separately from failures, technical errors, retries and owner stops. First pass yield requires a known delivery outcome and counts deliveries without a failed check or rework. Failure averages require fully classified decisions and at least one check. A dash means unknown or inapplicable. Older cards lack this history.

Rework starts with the next visit and includes the next passing check on the same board and step. Owner requests run through the next decision at that step. Overlapping intervals count once per job. Time measures active runs. Cost uses reported prices for those attempts. Unresolved intervals and missing prices leave the corresponding totals unknown. These figures describe work in the interval, which can include unrelated work.

**Verified delivery** uses a classified delivery with a passing last non-neutral check and no unresolved rework. It depends on what the board checks. Tokens and cost per verified delivery divide the totals for eligible closed jobs, including unsuccessful ones, by verified deliveries in the same sample. Incomplete token or price data leaves the corresponding group ratio unknown. Check the coverage count. Compare agent starts per job and median time from creation to verified delivery across board versions. Tokens include cache once. Rework tokens use the same visits as rework time.

For an older card, analyse its saved attempts offline, see [saved attempts](runners.md#saved-attempts).

### Find and apply improvements

Answer **Did this job turn out well?** on a finished card. The answer is kept beside the board state and can be changed or removed. After **No** you can say what went wrong.

**Insights → Improvements → Look for improvements** runs the agent `find-improvements` (`task: improve`) after you confirm and choose a period. It covers jobs that finished in that period on every board in the workspace. A job counts as having a problem when work went back, an attempt failed or was repeated, or you answered **No**. With fewer than two such jobs, and no single job with three failed or repeated attempts, no model is called.

The agent gets up to 12 jobs with problems and 8 without: numbers, types, steps, attempts, time, cost, your answers, Kugg’s reason for a repeated attempt and excerpts from the reports that sent work back. It also gets the full text of the skills those jobs used, within a size limit. Kugg does not send job titles, but a report can mention them. Reports and answers can contain sensitive information, and the model provider may receive them.

Kugg checks the answer before showing it. At most three suggestions remain. A change to a skill must cite two jobs with problems that used it and consist of short edits that fit the current text and can be taken out again. A cause in one repository, in Kugg or in the request is shown without a change to apply. A change that removes text about tests, security, review or approval carries a warning.

**Apply selected** writes the edits to the workspace’s own copy of the skill. Every board that uses that copy gets the change in new jobs. Memory and global skills stay as they are. **Undo** takes out only that change and keeps later edits elsewhere in the skill. If the changed passage was edited or removed afterwards, the row says **Changed since** and you can take it off the list.

Under **Applied**, Kugg compares similar jobs: the same skill and job types, up to 20 that ended before the change and up to 20 created after it. **Too early to tell** remains until there are five on each side. **Better** or **Worse** requires a difference that chance alone would give less than one time in ten. Other changes made at the same time can still be the reason. Suggestions also start from an unusually bad period, so some improvement can come by itself. Set a schedule under **Agents → Find improvements → Edit**. Scheduled runs only leave suggestions.

### Learning from card history

On a card, open **Timeline → Trace** and choose **Eval** beside a run to start with that step visit selected. The visit includes all its members and attempts. If the step ran again later, choose the row for the visit you want.

**Evaluate job → Whole job → Delivery follow-up** is optional. It appears when the saved delivery identifies one merge revision. Check the commit and any linked PR. Choose an outcome and give evidence or an issue link. Enter the local observation time within the first 14 days after job completion, or leave it blank for now. A confirmed miss also needs a regression check describing how to reproduce it and what should happen. Open the saved evaluation to copy the check.

A new request does not count as a defect. Confirm a clean delivery only after the 14 days have elapsed. **Insights → Evaluations** counts each identified revision once. Missing follow-up stays unknown. Saving only a follow-up preserves earlier ratings. Kugg relies on your confirmation and does not poll issue trackers.

**Evaluate job** opens a local preview for a completed, failed or stopped job. Choose the whole job or a numbered visit. Expand the request, member reports and attempt logs to check the evidence. **Attempts completed** counts attempts with status done, including retries in the denominator. **Report match** compares the member, outcome and exact report text with the stored delivery receipt. Missing or unreadable evidence stays unknown. Matching a receipt says nothing about whether the conclusion was right.

Rate any of the six human criteria as met (1), partly met (0.5) or missed (0). Leave unsupported ratings unknown. Explain your ratings and optionally suggest an improvement. **Save evaluation** keeps a separate assessment beside the board state. It runs no model, changes no workflow decision and sends nothing to SkillOpt. **Cancel** discards the preview. Select an entry in **Evaluation history** and choose **Delete evaluation** to remove only that assessment after confirmation.

**Insights → Evaluations** uses the board and card creation filters. Select whole jobs or step visits and one measure. Trends group by completion day in UTC. For a resumable failure or stop, Kugg uses the last update until the job finishes again. Each scope contributes its latest v1 assessment for the current completion. Unknown values are excluded from averages. The history includes older assessments. Compare visits by step, board or the sets of members, models and skills involved. A set score applies to the visit as a whole. Use **Refresh evaluations** to fetch changes from another tab.

A learning report is an on-demand snapshot. It includes the outcome, board versions, run history, skills, models, timings, reported costs, stops, questions, change requests, PRs and retained decisions with code health comparisons. Inspect `unpricedAgentRuns`, `eventHistoryAtLimit` and `milestonesTruncated` before comparing cards. Repeated scheduled visits to the same step count as visits without adding rework. The rolling history holds 200 events. Deleted cards have no report.

Use `workflow/retrospective` to compare recurring problems against similar successful jobs, including failed and interrupted work in the sample. Follow visit and member IDs to the original report files to establish causes. Each proposal should identify a measurable improvement, a reproducing case and a separate control case. Owner approval is required before recording memory. Downloads and retrospective analysis do not automatically change skills or start new jobs.

### Parallel pull requests

The delivery templates build cards and open PRs in parallel. **Approval**, **Refresh clean branch** and **Merge** share one turn for a repository and target branch while the card can continue immediately. **Runners** shows when a target is busy. A changed target needs a new decision against the combined result. A hosted merge reads the source and target again right before it submits and stops when either has changed. Without an up-to-date rule or merge queue at the host, another change can still land in those seconds. The merge report then names the untested combination. A queued provider request remains unconfirmed until the provider reports completion.

A verified conflict releases the queue. **Update card branch** can combine independent changes on the card branch. The builder verifies the resolution. **Integration checks** has no documentation shortcut. Passing changes continue through acceptance, the same PR, review and approval again. A clean branch update goes to **Refresh clean branch**. Code, shared paths, changed inputs or incomplete evidence require fresh verification starting at **Integration checks**. Only an unchanged, independent, low-risk wording edit with new local checks may use **Refreshed branch health** before **Approval**. It keeps its place in the target queue and requires complete Code Health on the new revision. The approver still checks the exact published head, target, required CI and reviews. Competing requirements go to **Needs you**. After two conflict resolution visits, the owner must decide before another attempt. Clean updates do not count against this limit. A failed check or policy block alone never authorizes conflict resolution.

### Change what approve means

The shipped merge skill reports the PR URL and resulting commit once the provider confirms the merge. Its route ends the card in `merged`. Pull changes into your own checkout when you are ready. The [runner](runners.md#code-handoff-and-cleanup) fetches the target from `origin` for the next new job.

* **Change when the approver asks you.** The [Approval guide](../src/Kugg.Core/Boards/Skills/workflow/pr-approve/GUIDE.md) distinguishes low, medium, high and critical impact. High and critical changes require independent verification and a negative control. Critical changes such as VAT rounding or payment retries always require human approval. When only the risk calls for a person, the job asks you, and your yes covers that commit. A review that the repository or your reviewer list requires is still needed on the PR. The skill also asks about high-risk local changes and unresolved business decisions. Trusted project guidelines can add critical operations. Edit `workflow/pr-approve` in a local workspace to change its decision criteria.
* **Approve every merge yourself.** Put an approval on the `APPROVED` route of the `approve` Step document. The card then waits for you between the approver and the merge, and shows the approver's report as the question.

  ```yaml
  - outcome: APPROVED
    when: All required reviews and checks are current.
    to: merge
    approval:
      mode: always
      onRework: build
  ```

* **Do something other than merge.** Point `APPROVED` at a different step. With `to: done` the card ends after approval and nothing is merged: the branch keeps its commits, and `pr.md` in the job folder describes the change. To act on the approval in another way, assign a pull request skill to an agent and set `to` to that step's ID.

  ```yaml
  id: open-pr
  name: Open pull request
  agents:
    - skill: workflow/pr-create
  routes:
    - outcome: completed
      to: done
  ```

* **Change what a blocked merge does.** Edit the `BLOCKED` route of the `merge` Step document. With `to: build` and no `approval`, a refused merge goes straight back to the builder without waiting for you.

## Board settings

Agents discover build and test commands in the repository selected for the card. The board’s own `config.md` holds runner settings and any explicit requirements shared by its cards. Older installations may have a `kugg.md` in the checkout. Move any custom runner settings or protected paths you want to keep to the board’s `config.md`.

| Location in `config.md` | What to change |
| --- | --- |
| `## Test commands` | List the repository's test commands as Markdown bullets. Use this for additional commands that apply to every repository using this board. |
| `## Protected paths` | List patterns for files the checks should protect against modification or deletion. A wildcard `*` can match across directories. |
| `## Out of scope` | List what this board must never build, one bullet each. Intake rejects a request that is on the list and quotes the entry, however reasonable the request is. Write entries someone would plausibly ask for. |
| `## Conventions` | Point agents to repository guidance to read while working. |
| `## Settings` → `agentTools` | Omit for the default (all), or choose all or lean. Invalid values stop the run. Lean requires a compatible CLI. Claude and Copilot support restricted tool sets. Codex lacks an equivalent list, so an explicit lean request fails. With all, Codex logs a warning for a skill tool list and runs normally. Claude never gets its scheduling, remote-trigger or worktree-switching tools, whichever you choose. Tool selection is independent of worktree restoration. |
| `## Settings` → `stallWarningSeconds` | Default `300`. Seconds without agent output before the dashboard warns. |
| `## Settings` → `stallTimeoutMinutes` | Default `20`. Minutes without agent output before the runner stops the stalled call. |
| `## Settings` → `repeatLimit` | Default `12`. Identical calls in a row before the runner stops an agent as going in circles. `0` turns the check off. |

## Try a board change

1. Publish the draft from the board editor, or save the YAML documents in a local workspace and restart the service. Select the workspace and board in the dashboard. Check column order and labels before starting a job.
2. Create a card “Check a known issue” on `neighbor` from **Jobs** and take it over from your CLI. Open it to inspect the actual agent runs, reports, events and destination. Exercise a second request that needs a decision to check your question and answer path.
3. For a YAML error, use the reported path to check the field and its nesting. For `Unknown start` or `Unknown destination`, compare the value with the step IDs loaded by `columns` and the declared state names. For a file error, resolve the `./` reference from the board's folder.
4. If a column stays empty, verify that an incoming route points to a step in the column or the column accepts the relevant trigger.

## Move a card to another board

In **Settings → Boards**, select the sending board and click the step the card will leave. Under **Routes**, find the outcome that should send it on. In **Leads to**, choose **Board name / Step name**, then **Publish**. New cards follow that route when the step produces that outcome. For example, if Support and Delivery both have a Review step, choosing **Delivery / Review** sends the card directly to Review on Delivery.

Both boards must belong to the same workspace. If you need a destination board, create it with **New board**. To configure the same rule in YAML, set `to` on the sending step's route. For example, send the card to Review on Brownfield.

```yaml
- outcome: EXISTING_SYSTEM
  when: The request changes an existing service that needs the Brownfield workflow.
  to: workspace/brownfield/review
```

`brownfield` is the destination board's ID: its folder under the workspace's `boards/`. The destination must be in the same workspace. In the **Leads to** list, choose **Board name / Step name** to enter a particular step, including one in the middle of a column. For example, `to: workspace/brownfield/review` goes directly to `review`. Existing routes saved as `workspace/brownfield` keep using the receiving board’s saved `start` until you replace them. Handoffs bypass new-card triggers. The same form works with `outcome: completed` on a single unconditional route, and with the usual `approval` fields. `approval.onRework` names a step on the sending board.

The card appears once, on the receiving board. Its event history records the move and its reports and human answers travel with it. The receiving board's `maxVisits` applies from the move. A receiving board can have its own card with the same number and slug. For an incoming card, use the reference returned by MCP, for example `001-update~dark-factory`. The suffix identifies the board where the card originated.

A card runs on a version of each board it visits: the board's YAML, agents, instructions, skills as they were when the card started there. A version is saved once, under the hash of its content, in the board's card store (`cards/<hash>/versions/<version>/`), and the card records only its ID, like a commit. A change to the board reaches new cards; a card that has started keeps its version. A running card reads the board’s current settings and remembered decisions from the board’s folder. If the first handoff encounters a missing or invalid destination, the card stays on the sender with the error. Fix the destination and resume there to retry the handoff. A route that revisits a board during the same uninterrupted run pauses for confirmation.

In **Flow map**, select the outcome leading to **Other workspaces**, then open the destination at the step named by the route.

Edit a local board in the board editor or edit the YAML documents in the workspace folder and restart the service. Card data, board versions and worktrees live separately in the factory folder. A card that reaches an end state gives its worktree back. Its branch stays when it has commits the base branch lacks, and a worktree with uncommitted changes is kept. A cancelled card keeps both. Resuming an existing card uses its saved board version, even if the dashboard now shows an edited layout.

To run an isolated factory, set `KUGG_FACTORY_HOME` to a separate absolute directory for both the CLI and its dashboard. This isolates global definitions, registrations and cards. Repo workspace definitions stay in the checkout. Use a separate clone if edits must also be isolated.
