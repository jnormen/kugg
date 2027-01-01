# Incidents

Each entry is a fault that happened while building or running Kugg, its cause and the rule it left behind. Read this before you simplify a check or remove a rule: most of them are here because something broke.

Add an entry when a fault reaches the owner, or when a test catches a change that would have broken a rule. Keep it short: what happened, the cause, the rule. Newest first.

## A click on the workspace overview was lost during a refresh

The overview waited for a held press before it read the workspaces, but not after the read, and then replaced the link under the pointer. A test failed about once in thirty runs on a busy computer and alone it always passed. Wait for the release right before drawing, after every read. Repeat an unstable test under load before calling it bad luck.

## Jobs waited forever after the computer had slept

The local runner stopped for good after 11 minutes without a valid answer. A sleeping computer wakes for seconds at a time, and during those seconds the server refused the runner, most likely because the clock of its virtual machine was behind. The seconds added up over hours. The next job looked active while nothing ran it, and `kugg status` still said "Automatic". A missing answer must never end a worker that the owner has not stopped, and a status must describe what runs, not what is configured.

## A failed start locked the owner out of the running local server

The CLI saved a new key before the container started. When the old server still held the name, the start failed and the saved key no longer matched the server that kept running. The CLI and the runner got 401 until `kugg down` and `kugg start`. Save a secret only after the process that uses it has started.

## A card said that no report was written when Kugg had refused it

A review was delivered and refused, but the card, Reports and the timeline all said that there was no report. The runner knew the reason and used it only for the retry. When a check refuses a result, say so everywhere the result is missing, with the reason the check gave.

## A review was refused again and again without a reason

The scorer knew what was wrong, but the agent got the same general advice every time, because raw error text must not enter its instructions. Seven refused attempts in one job cost about $2.30. Kugg now passes on the cause in its own words, with numbers only. When you hide a message for safety, replace it with a safe one that still says what to correct.

## A merged job said it changed no file

After a local merge the branch and its base were the same commit. The changes were read again after the last step and an empty comparison replaced the real one. The same job was reported as unpushed work, because only origin counted as delivered. Test what a job shows after its merge, also in a repository without a remote.

## A click did nothing when the page refreshed under it

A live refresh between press and release replaced the button, and the browser sends a click only when both land on the same element. Refreshes now wait for the release, at most two seconds. Test a control with separate press and release and a refresh in between.

## Insights Overview asked the server hundreds of times a second

Each drawing outside the Evaluations tab dropped the follow-ups that Overview had just read, so every answer started a new read and the change failure rate never appeared. The demo skips that request and an unstable test looked like bad luck. A view must not drop data it shows while drawing. Count the requests of a view that stays open and find the cause of an unstable test.

## An installed agent CLI stayed missing on Windows

The background runner looked in the PATH it started with, and restarting `kugg` keeps a runner of the same version. Windows gives a new PATH to new processes only. Read the machine's and the user's PATH again when looking for a tool, and pass it on to the tool.

## The first question in kugg init was invisible

Spectre draws a live display on its first refresh, and the menu waited for a key before that. Its tests drew the menu directly. Test what is on the screen when the first key is read.

## New tests passed only on a computer with a Git identity

Five regression tests made commits in a bare repository without a name and stopped the release build. The author's computer supplied the name, and smoke does not include them. Give every test commit its own identity. Push new Git tests with the level that runs them in the CI image.

## A team could change harnesses for every workspace

The shared list was guarded only by the same-origin check, so any operator could edit it. A server-wide change must check for an administrator.

## Insights always showed falling deliveries

Outcomes were selected by when a job was created, so recent jobs still open pulled the figures down. Select an outcome by when it happened.

## One damaged archive file hid every archived job

A read error was caught for the whole archive. Isolate read errors to the file, log it and count it where totals are shown.

## Every refresh carried the whole archive

The snapshot included each archived job and grew without end. Send live jobs in the snapshot and load history when a view needs it.

## A push the server never heard of blocked the job

Origin moved before the only report, which was sent once and dropped on Stop. Every resume then refused the job's own commit. Record the intended commit before an external change and accept only that commit afterwards.

## Renaming a computer stranded its work

The runner's identity was the current hostname, so unpushed work waited for a computer that no longer existed. Save an identity at first use and tell copies of the folder apart.

## A rewritten main stopped every job on that checkout

The base branch was fetched with the job branch's strict rule. Origin decides what the base is. Only the job branch needs protected history.

## Cleanup depended on the person's checkout

`git branch -d` compares with the branch that is checked out, and a missing or old local main counted as the truth. Compare with the job's base, here and on origin, and never with the job's own remote branch.

## Checks blamed a job for other people's commits

The runner starts from the fetched branch, but skills compared with a local branch that nothing updates. Compare with the later merge base of the two and test with a clone that is behind.

## An edited reviewer failed after the whole review was paid for

The plan covered the owner's documents while grading used the packaged ones. Grade with the runner's scripts and the job's documents. Refuse other scripts before any agent starts.

## A closing plan update erased a finished answer

Every Codex item counted as new work. Only new work or a failed turn makes an answer outdated. Unknown items count as work.

## A moved target left GitHub Factory stuck at Merge

The merge action had only a success outcome, so every resume failed the same way. An expected refusal that new work can solve must be an outcome the board can route.

## A slow GitHub reply looked like an owner stop

The time limit and the stop shared one cancellation, so nothing was reported. Turn your own time limit into a failure where it is set.

## The check after merge could not pass after a partial delivery

It compared the number of receipts with the number of repositories. Test every later step with one repository delivered earlier.

## A cancelled job could not be archived or stopped

Cancel ended the card but kept its runner assignment. Every way to end a card must release its runner.

## An answer closed the job it was meant to reopen

Only the dashboard turned an answer to a suggested rejection into rework. The CLI and MCP followed the route to rejected. Put the meaning of an answer in the shared card code and test shipped questions through a plain answer.

## A deleted board returned at startup

A missing UX Factory was read as an older installation, and the removal test covered only Orchestrator. An upgrade must tell never installed from removed. Test removal of every board an upgrade can add.

## Archiving an import allowed a duplicate

The duplicate check read only live jobs. Check every place a job can be kept and stop when a record cannot be read.

## Concurrent branch tests waited for an automatic third correction

Multiple branches moved the target. Review sent the same card back to Build more than twice and the test runner kept polling after the card paused. Check the first two returns, assert the exact checkpoint on later returns and answer it through the normal owner API. Keep conflict handling and final Git checks independent.

## UX approvals waited outside Needs you

UX Factory placed the preview decision in Approve through a step override. Review also used ASK for an internal handoff. Show waiting cards in the board's waiting column, resume the asking step for new questions and keep approval destinations on their routes. Exercise both an existing ASK route and a question from the same step.

## MCP could ignore the requested destination

The chat skill inferred the workspace from a checkout. The server required an MCP trigger even for an explicit board and ignored unknown step arguments. Ask when the workspace or board is ambiguous and validate the step against the saved board version before creating a card.

## The handoff picker offered the same step twice

The editor listed a board default alongside the named step it pointed to. Changing Start step on the receiving board could redirect a handoff without editing the sending route. Require a board and step for new handoffs in both the picker and YAML editor. Preserve the destinations of older routes.

## WebKit ran the Code Health fixture without Python

The standalone WebKit job in run 51861442996 skipped the shared test tools. The local push check already installed Python for other suites, masking the missing dependency. In a clean SDK container all three delivery scenarios exited 134 without a report. Installing Python alone made all three pass. Use the same test tools in both browser jobs.

## The delivery fixture supplied its own Code Health grades

The full push check caught twelve browser scenarios that still wrote grades directly and one editor check that expected an inherited Security model. The scripted reviewer now plans against the checkout and submits evidence through the CLI stream. The runner must calculate both grades across the repair. The editor check verifies Automatic and High before changing the model.

## A report repair changed an approval request to PASS

In a four-repository replay, the first decision requested owner approval for a public JSON contract. The retry fixed the IDs but withdrew the approval request. The isolated trial stopped before merge. A correction now retains the declared approval outcome for that member and visit, including on recovery. A conflicting replacement fails before a receipt or route can be committed. A fresh visit can reassess after the owner responds.

## A decision copied the right sources into a table and a broken ID into its evidence heading

Copilot transcribed one source incorrectly and shortened two targets in a four-repository owner question. Checking for the presence of four commits anywhere in the report missed the broken heading. Compare a declared revision heading against the ordered job revisions, preserve the existing one-retry limit and check both sides of each pair against the live publication before approval.

## A failed turn left an earlier message available for delivery

A stream test returned an earlier evidence block after a failed Codex turn. Clear the reply on failure. Only a terminal successful response can supply an agent report.

## The CLI help listed a model the signed-in account could not use

The four-repository replay selected a model from Copilot's configuration help. The account rejected it before any model turn. Check enabled models and supported reasoning through the account catalog before supplying an explicit model to Automatic. Keep the requested level and the observed level separate in logs.

## A hand-written Code Health verdict survived failed scoring

Copilot interpreted embedded JSON in shell commands as file paths. Nine denials prevented scoring, yet the agent wrote PASS. Deliver the evidence through standard input to the packaged scorer. Validate the complete repository set, plans and actual commits. Reject an agent verdict even if a report file exists.

## Copilot could not complete the Automatic review panel

Copilot CLI 1.0.121 rejected Automatic with High reasoning before the security model started. Three other reviewers returned text without the required report files even though the CLI arguments included create. The lab limit blocked their automatic retries. Check the combination with the installed CLI, distinguish rejected requests from measured runs and verify both report files before counting a reviewer as complete.

## A comparison run posted four review comments

The Codex decision in the three-harness comparison posted the hosted review summary on each private test PR. The lab relied on a read-only gh wrapper on PATH. The decision ran gh from a login shell and the wrapper did not prevent the writes. For read-only trials, explicitly disable publication in the task and use read-only provider credentials or a local provider fixture. Verify comment counts as well as PR heads and merge status.

## Review agents showed Inherit when the owner asked for Automatic

Setting Automatic only on the step gave the intended initial result but left each agent on Inherit. Changing the step could then change every reviewer’s model. Verify the step and each agent separately in the installed YAML, the editor and the model selection plan.

## A review default replaced a custom model in an upgrade test

A template revision change replaced a linked board and lost the owner's model, effort and custom step name. Match the previous package revision and update only unchanged step documents. Exercise both edited and untouched steps in the same workspace.

## Review sent the same receipt change back three times

Code Health flagged a copied VAT rule. A passing test review described a rounding error that the tests would miss. The first decision shared only the rate and accepted a comparison between two totals. The second shared the calculation, so both totals could then agree on a wrong answer. Only the third required a fixed expected amount. Before requesting rework, check each proposed repair against concrete examples in every report, including passing ones. Verify that the tests can distinguish agreement from correctness. See the [receipt trial](spec-delad-server.html#ecc-review).

## A person working alone could not approve a risky change

A trial job changed how VAT is calculated, passed every check and then asked for a second person with access to the repository. The owner was the only one, and the approver refused an answer in the job although the repository required no review. The skill treated a risk trigger like a review the provider requires. Keep the two apart. A required review needs a reviewer on the PR, and a risk alone needs a decision from the owner. Try the high-risk path with one account when approval rules change.

## Dark Factory reviewed work that nobody else could see

The board opened the pull request after the review, although GitHub Factory and Enterprise already did it before. A stopped computer during the review meant starting over, and the findings never reached the PR. Merge then stopped at every repository without branch protection, so an approved, low-risk change still waited for a person. The owner found it by asking how others work. Publish as soon as the change is built and verified, and let the risk decision alone decide when a person is needed. When boards solve the same task, compare their order.

## The Code Health review covered only the first repository

A job that changed two repositories got a Code Health score for the first one, so the review decision stopped and asked the owner to accept the gap. Several repositories per job were added to the push and pull request skills, but the review skill and its scorer still assumed one. Scripted agents never run the scorer, so every test passed. A trial with real agents found it. The scorer now gives no outcome until every changed repository is reviewed at its current commit. When a job gains a new shape, check every shipped skill that reads the checkout, and run one real job.

## New settings made the workspace page hard to read

Release 0.2.131 added never-pushed files as more rows and buttons on **Settings › Overview**. The owner could no longer see how the workspace, its boards and its repositories belong together. The screens were built before the owner had seen them, and every test passed. Show a changed page before it is built, also when the work behind it is approved. A new setting must earn its place on the page it lands on. Here the repository's own `.gitignore` already did the job.

## GitHub Factory could not pass its own checks

The server accepted only `completed` from an action and refused `PASSED`, `PENDING`, `FAILED` and `UNKNOWN`. The action tests ran the action alone, so none saw the server refuse its report. A code review found it. Test a new kind of step through the runner API, with every outcome it declares.

## A job started from a branch only the owner's computer had

Without a base branch the runner used the one its checkout stood on. When that branch was not pushed, the job failed before its first step. A test caught it. A job starts from what origin has. Never read the start from someone's folder without checking it against origin.

## One unreadable file stopped work elsewhere

A code review found five places where one problem reached work it had nothing to do with. No one had reported them. An unreadable checkout ended the runner's poll loop, and the server's own runner said nothing about it. An unreadable board blocked the queue for every other board, because the earlier fix covered only the step's input files. A damaged `~/.kugg/config.json` counted as no settings, so the CLI switched to Local and the next save replaced the owner's choices. The answer to a model question went to the step in `resumeAfterQuestion`. A slow reply on one job removed the answer being written on another.

Set aside only the item that failed, log it and retry. A loop that nobody restarts must survive unexpected errors. Use defaults only when a file is missing, never when it cannot be read. When fixing such a fault, check every read on the same path.

## A model question followed the step's own ASK route

Kugg's question about a missing model used the outcome `ASK`. A review step with its own `ASK` route sent the card on, and the next step stopped on the incomplete report. A question from Kugg itself must never depend on the routes of a step.

## A calmer Jobs page hid what needed the owner

The redesign in 0.2.127 put all jobs in quiet boxes and removed the pulsing frames. The owner could no longer see at a glance which jobs waited, and the job card had too little space around its text. The preview had been approved from still pictures of tidy demo data, and a test required that waiting rows stood still. Judge a list by what stands out in two seconds, compare it with the version it replaces and show motion as motion. Tests now require a breathing frame on jobs that work or wait and none on finished jobs.

More space in the card then pushed private review notes under the sticky bar in **Changes**. A sticky child stops at its scroller's padding, so `--doc-top` now follows that padding.

## Pre-push tested the computer instead of the CI image

Smoke failed on Windows because the hook ran on the host, without `python3` and with CRLF in a test fixture. The same tree passed in the pinned Ubuntu image. The hook now builds and tests in that image. Never write fixtures with the platform's line endings.

The first push after that still failed in Actions. Spectre adds ANSI codes when `GITHUB_ACTIONS` is set, and a runner test read logs for its failure message while a successful runner deleted them. The hook now sets the CI variables, and `all` runs the CI test commands including WebKit and PostgreSQL. Build failure details only after a failure.

## Setup connected every agent CLI except the missing one

The owner expected to choose which agent CLIs to connect. Setup wrote Codex and Copilot settings without checking that they were installed, and never noticed a missing Claude Code registration. A test encoded the all-or-nothing rule. Treat each CLI separately, store the choice and verify that the others stay untouched. Test reconnecting one, removing one and opening the dashboard again.

## Structure measurements filled the owner's PATH

Each measurement gave dotnet a temporary `DOTNET_CLI_HOME`. On Windows its first run added that folder to the saved user PATH, about 30 times. Set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0` wherever a tool or test uses a temporary CLI home. Compare the saved user PATH before and after.

## GHCR uploads stopped three releases on unknown blob

Releases 0.2.117 through 0.2.119 needed manual retries after Docker reported
`unknown blob`. The same tested images succeeded on retry. The registry cause
remains unconfirmed. Retry only the affected push after 10, 30 and 60 seconds
when its final line matches that error. Stop on any other failure or after four
failed attempts. Publish the combined manifest only after both pushes succeed.

## Smoke missed restart failures and a fresh advisory feed lacked the YAML warning

Smoke selected 24 regression cases and omitted the affected restart and skill assignment cases. A cold local NuGet cache still received data without GHSA-r5w3-c3gf-w53h. Include those cases in smoke, inspect the resolved parser version for each executable and test a rollback on a disposable copy. Keep the clean CI restore and registry verification.

During verification a Docker observer check started while a separate native smoke run was still active. Both passed in isolated directories. Wait for the active test command to exit before starting another, including across containers.

## Restart tests still expected workspace copies

Build 113 found three restart cases that looked for the test reviewer's files in the workspace after confirming they were in the assignment. For a fresh template, compare both the skill and guide in the frozen assignment with the packaged originals. Exercise restart and reassignment when changing skill storage.

## A clean release restore caught two vulnerable YAML dependencies

Build 112 stopped on NU1903 after local smoke passed. Core referenced YamlDotNet 18.1.1 and the Aspire host resolved 18.1.0 independently. Check every failing project in the clean restore log and keep package auditing enabled. Both projects now use 18.1.2.

## Updating review assignments could replace owner settings

The upgrade test lost custom YAML when a changed template revision triggered a full board replacement. Match the earlier package and update only unchanged assignment lines. Exercise both delivery templates with local skills, model pins and comments. On a copied 0.2.111 installation, restarting the old server also restored older workspace skills over the global instructions. Verify the effective prompts before and after restart and again on upgrade.

## Retiring an old assignment could remove its instructions

An upgrade test left a customized guide without its skill and an older board could no longer load its text editor. Retire only complete, unmodified packages. Check an existing board, an owner override and a frozen card with the old permissions and outcomes. A change to one supporting skill must preserve unrelated YAML edits.

## Runner CLIs added skills outside the board

Local test requests included personal and repository skills alongside Kugg's instructions. Restricting tools alone left skill discovery enabled. Keep the chat launcher separate from job execution. Check outgoing requests with distinct personal and project skills, including explicit skill mentions in replay text, after changing adapters or upgrading SkillOpt.

## Browser runs exhausted the local Podman machine

Concurrent browser checks and package installation left Docker and SSH unresponsive. The managed dashboard needed a restart. Limit the disposable container’s memory and build workers, finish installing dependencies before running tests and run one browser class at a time on small machines. Verify the original image, volume and runner after recovery.

## Workspace copies obscured older shared skills

Build and Repair differed between an imported workspace and the server. A package receipt identifies what was offered, so it cannot prove the contents of a file. Compare complete skill folders with the release, check the active global source before removing a copy and verify running cards keep their snapshots.

## Column guidance exceeded the mobile handbook limit

A new section pushed the columns page beyond two mobile screens. Keep related guidance together and run the narrow handbook check after adding editor help.

## A Git handoff lost sight of the draft folder

The card kept files from a previous step outside Git. The next agent received the new working directory without the draft location. Include the input directory when it contains files. Verify a handoff between runners with both an intended file and unrelated notes, then inspect the resulting branch.

## Model choices and harness setup remained unresolved

The Home fix refreshed an empty model list. Claude Code still offered family
aliases, and Harnesses still displayed past model IDs alongside available choices.
The only Add action re-enabled a built-in harness. We failed to carry these
open questions into the release handoff. Check each promised action separately
and report what the owner can actually select, add and run.

## Dashboard kept using a development image after the CLI update

A Review test left an explicit loopback URL in the owner's CLI configuration.
That disabled managed Local startup, so the updated CLI kept connecting to the
development container. Restore the original target after every test and verify
ordinary dashboard startup, the running image, volume and runner before handoff.

## Release checks missed interactions between features

Build 108 caught six failures after the focused checks passed. The review column and the
five-branch simulation still assumed the old number of steps. Two resume scenarios used
models absent from the test CLI's catalog. The wide-screen tests expected Health to fill
the same space as Jobs despite its centered two-column layout.

Check consumers of a changed template, including telemetry and concurrent rework. Exercise
model fallback against the advertised catalog and verify both width and alignment for
bounded views. Keep the final branch, recovery and browser layout assertions.

## Changing harness discarded a compatible model

Kugg switched to Automatic whenever an agent inherited a model from another harness, even when both offered that model. Check the selected harness’s catalog before falling back. Test both a shared model and a missing one.

## Health missed the purpose of the reference

Kugg repeated generic Open links across Health. The review missed how Marshal Factory v2 lets someone select a failing check and understand it in place. Compare the same task and states in both products, show screenshots and get owner approval before changing the experience.

## Home kept an empty model list

Home reused the first model list even when the runner was still checking its CLIs. An idle runner could then wait 30 seconds before sending the answers. Use short polls until the first reports arrive and refresh an empty picker without losing the draft. Check the first reports with a newly started runner and all three CLI fixtures.

## Runners kept a connection error after service resumed

The status view wrote errors directly to the screen while caching the last successful list. When the same machines returned, the renderer skipped the update. Render errors through the same cache and verify recovery with identical data.

## An MCP unit test started PowerShell

The smoke push failed before reaching the regression projects because a unit test launched `pwsh` to simulate a slow client. Keep real process tests in the regression project. The registration check now uses the existing Python test dependency and covers success, timeout and cancellation on every smoke push.

## Build 106 used stale test expectations

The Windows job looked for three file sharing tests in one project after two moved to the unit project. The only test it found passed. Run all three in the regular Ubuntu container suites and fail on skips. The board integrity test also expected a skill to choose a model. Check both assignment forms against the board contract. A skill supplies access and tools while the member inherits the job model unless the board overrides it.

## Two test commands ran at the same time

A push ran the pre-push regression suites while a paid structure campaign ran its own test commands in other checkouts. Both passed, but parallel runs compete for ports, build output and CPU, so a failure would not have been reproducible. The cause was starting the push without waiting for the campaign to finish. Start a push, a campaign or a targeted test only after the previous test command has ended.

## Live evaluations on Windows could not run a single probe

The first live pair on Windows ran no command. Codex rejected every probe because `exec` cannot answer approval requests and `--ignore-user-config` dropped the user's Windows sandbox. The healthy case escalated to a human and the defect case failed for lack of a negative control. The scorer also missed PowerShell-wrapped probes and output that a profile prefixed. The harness now disables approval prompts, selects the unelevated sandbox on Windows, credits only the plain probe inside a PowerShell wrapper and parses from the first object line. Run a live pair on each host OS before trusting a campaign.

## A push repeated full regression while main advanced

The local hook ran the full browser suite and packaged both tools on every attempt. Two browser tests still assumed the old Boards filter and the old position of Bug Factory. After those fixes, changes to main during verification forced two more runs. Check affected views and template consumers during development. Keep the clean outgoing tree and a short smoke check on push. Full regression, inherited factory isolation and package verification run in Actions before publication.

## Missing CLI guidance hid the SkillOpt setup step

The new message for an empty CLI list replaced the repository and runner opt-in instructions. Keep both when SkillOpt is selected. Filter the session history formats separately from the CLI that runs the optimizer and retain saved choices.

## Home and Health suggested work before the workspace or runner was known

The workspace picker offered a cross-workspace job form. Boards kept a previous filter. Agents offered supported adapters regardless of the execution target and Health included tools seen only in history. Capacity appeared as free even when other workspaces could share it. Scope creation to a selected workspace, reset filters on explicit Boards navigation, use current runner reports for tool choices and describe capacity as an upper bound. Keep saved settings and history intact.

## The verifier test passed with missing instructions

Removing the assignment's instruction file from the verifier in memory still passed the Enterprise test. The prompt listed the supporting skills even without the procedure. Check the actual instruction source and assignments in both installed editions. A change to a greeting title also changed the scripted classification. Select those scenarios explicitly in the isolated server.

## Standalone acceptance inherited Enterprise checks

The first CI run expected a separate Enterprise mutation step. Inspecting the installed prompts exposed a real overlap. Standalone Bug Factory asked acceptance to run mutations even when the owner had disabled that step. Keep the two assignments separate and check both prompts and the unmeasured route.

The full browser suite caught the same assumption in the scripted verifier after the prompts were separated. Require the previous checks receipt for standalone bugs and the combined procedures for Enterprise. Both still require replaying the original trigger.

## An interrupted attempt could show an unrelated comparison

An attempt missing from the current history produced an index of -1. Slicing there included later entries. Only compare with earlier attempts when the selected attempt is present in the same visit.

## Technical CI failures could request a code repair

Routing failed checks to Build exposed an ambiguity. Cancelled and timed-out checks had the same outcome as a failing test. Require a conclusive failure and complete results before automatic diagnosis. Keep indeterminate results with the owner.

## Mobile review notes hid behind the toolbar

The draft preview scrolled to its nearest edge under the sticky controls. The 390 px check showed only the copy button. Reveal the review area from the top and check the heading against the actual toolbar at both widths.

## The Enterprise guide still sent users to Text edit

The installed template uses one intake and a shared builder. The shorter handbook still pointed at retired steps. Check the visible guide alongside the installed route and retain the distinction from standalone Dark Factory.

## Provider responses could confirm comments on the wrong issue

A successful HTTP response was enough to mark feedback sent. Test replies for another issue exposed the gap. Verify the returned issue and comment ID before confirming delivery. Keep uncertain receipts pending so retries cannot post twice.

## Search and recovery could hide decisions

A filtered search lost group headings and omitted takeovers from decisions. The last event could also be cleanup after delivery. Group search matches, classify takeover events and keep the result visible ahead of cleanup. Compare recovery attempts only within one assignment and visit.

## The editor check waited for the CLI selector to disappear

The composer now offers tools reported by personal runners. The old check assumed a selector always meant a hardcoded list. The test server starts its own runner by default. Compare the options with the personal machines reported by the server, keep the default empty and verify explicit selection separately.

## Handoff tables overflowed the mobile plan

The offline plan check caught a table extending beyond its panel at 390 px. Both handoff tables lacked the scroll container used by the rest of the plan. Wrap wide tables in the existing scroll container to keep the surrounding page readable.

## Enterprise inherited a check without its input

Adding a post-merge action to GitHub Factory broke loading of the Enterprise demo. The two boards shared a delivery column but only the GitHub merge action produces the required receipt. Keep provider-specific actions with their producer in the same edition. Load both installed editions and exercise the demo after changing shared template content.

## Mixed-model attempts could charge the first model for the entire attempt

The model table grouped every run by its first observed model. MCP still attributed the whole charge to the first model after the dashboard fix. Both surfaces also need known cache writes to calculate a cache share. Count a multi-model attempt once in a separate group when individual charges are unavailable. Exclude unsupported cache detail from measured totals.

## Inbox was hidden and Activity repeated full card identifiers

Workspace navigation only exposed Inbox through search. Activity repeated the board, slug and full request on every event, pushing the time out of view. Keep Home and Inbox visible in navigation, group consecutive events by card and reserve space for time. When searching for Boards, distinguish the board view from Settings / Boards. Verify the destination after pressing Enter on desktop and mobile. The expanded form also pushed the first workspace shortcuts below the viewport at 390 px. Keep optional fields behind Options on Home.

## Editor checks tried to edit hidden member fields

Seven browser cases waited for controls inside the closed agent settings panel after the editor started showing a step overview first. Open the panel through its visible summary before editing a member, changing its icon or following a skill link. Keep the checks for model inheritance, persistence and icon reset.

## Reused delivery IDs hid changed instructions

A retry with a different request returned the first receipt as if the new instructions had been accepted. Persist a fingerprint of the original request with the board's intake key and reject conflicts even after a concurrent import.

## Ambiguous CI results could authorize delivery

Two green checks with the same required name were folded into one pass. A comparison also called a failure new when both provider IDs were missing. Require a single result per required name. Compare failures only with the same identified provider on the prior revision. Keep incomplete evidence unknown.

## An interrupted repeat review could leave the previous result green

A dashboard test started a new visit for the same named result before its report existed. The old review still showed two of two verified. Compare the latest attempt for each named result with the report visit and the current source revision. Keep missing evidence unverified.

## A finished-card average hid missing prices

With a priced build and an unpriced verification, the MCP report showed the build price as the whole average. Check every closed agent attempt before computing the average in both clients. A reported zero remains a price.

## Partial prices looked like a complete cost per verified delivery

A dashboard regression test with two jobs and one known price showed $5 per verified delivery. Filtering out the unpriced job hid the gap. Show the coverage count and leave the ratio unknown when the group lacks required data.

## Takeover rejected a stopped card while its previous run was closing

A publication recovery test stopped a card and immediately requested takeover. The stop was saved while the previous task still counted as running. The same timing failed deterministically for takeover and passed for resume. Wait for the same release before validating takeover. Keep rejecting active work and stale queue assignments.

## Removing a checkout interrupted an unrelated poll

During parallel verification one workspace removed its checkout after another poll found the Git configuration. Opening the missing file stopped recovery of a published step in another repository. Treat a vanished config or parent directory as absent at open time. Keep reporting other read errors.

## Compact route labels reached the destination picker

Shortening the labels on editor cards also hid the local board name in the destination picker. Two boards can offer identically named steps. Keep the board name on all step choices and shorten only same-board routes on the canvas.

## Resume could acknowledge a stop without restarting the card

A parallel test timed out after stopping a delivery and immediately resuming it. The owner stop can be visible while the previous run is still closing. MCP treated that run as active and returned without starting recovery. Wait for release after an owner stop just as after a failure. Exercise both states with a live owner and verify the saved delivery separately.

## A cleanup poll looked like a replacement step

Pre-push timed out waiting for a worktree lock failure. After a stop, a runner poll returned true even with an empty step queue because it handled pending branch cleanup. Exercise that poll separately and wait for the resumed step to appear before testing the lock. Keep the original runner inside its worktree until the replacement reports the failure.

## Mobile guides reached the layout limits

Full WebKit checks at 390px found long linked test names widening the plan to 564px and the Steps page growing past two screens. Linux Chrome also measured Evaluate jobs at exactly 1600px in an 800px viewport after a new topic was added, despite a pass in WebKit. Allow room for font differences, let long links wrap, keep examples expandable and check the whole handbook journey at phone width.

## A risk label looked like a documentation check

After moving documentation into Build in GitHub Factory, an approval prompt
test passed because it found the word “documentation” in a risk category.
The assignment lacked a decision for missing examples. Check the actual
correction instruction and the route back to Build. A prompt test alone
cannot prove that a reviewer will catch a bad example.

## An output rename broke a receiver in the draft

The draft updated routes when a step changed ID, but changing a member’s
result name in YAML left consumers pointing at the old name. The export
also omitted the result name. Follow explicit renames on the same member
and keep missing references invalid. Check the editor, YAML, guide and MCP.

## A runner action appeared as an agent in the board description

A test of the new action step found that the board README omitted the operation
and promised an inherited model. The guide and MCP description also assumed
every member was an agent. Keep selected inputs and action IDs in all three
views. Only agents can inherit a model or ask an implicit question.

## A report link stopped the JSON export card in Specification

The specification writer placed a link to the full spec after the last Verify
line. The scenario reader included it in AC-9. The automatic retry changed
an AC-2 reference in the summary and failed again. On the same card, moving
the link to the summary preserved all nine criteria and let the job proceed.
Keep links and other commentary outside the acceptance criteria section.

## A scripted repair left a requested regression test out of main

The verifier demonstrated late recovery and requested a test at expiry. The
scripted fixer checked only the CHANGES outcome and corrected the comparison.
The scripted second verification passed, but the delivered test still accepted
the rejected code. For this fixture, run the new assertion before and after the
repair and replay the tests from main against the revision in the rejection.
Keep that evidence separate from the model's first decision.

## A scripted story passed with the wrong greeting

The Enterprise test agent reported AC-1 as verified without reading the file.
The test checked the revised criterion and route, so the greeting reached main
without its required period. Keep the faulty first attempt, require Acceptance
to return it to Build and read the corrected file from the target commit.

## Enterprise intake promised to skip a required review

The installed Orchestrator described decided wording edits as skipping review.
The actual route required Code Health before publication. Keep the classification
criteria in the route and leave downstream decisions to the receiving board.

## Local container access and work handover

A local container accepted board requests carrying only a matching Host header.
Use a private per-launch key for local requests and one-use browser sign-in.
Check the deployed version and reserve an idle queue before replacing a server.
The release probe must verify refusal as well as authenticated access.

## A delivered result depended on optional Git data

An unavailable base revision could fail delivery. A restart after the final route
also skipped cleanup. Keep the delivery outcome, report unavailable diffs and
persist pending cleanup with the terminal transition.

## Optimizing a skill ignored the factory's own evidence

Checkout-scoped transcript lookup missed worktree jobs. Proposals could lose
their undo data when history rotated. Select matching card attempts and feedback
directly and keep approved file versions outside the agent's run list.

## Tool guidance repeated a skill header in the prompt

Both assignment forms emitted the literal YAML tool declaration inside a
sentence. Explain the effective capabilities in prose. Keep raw tool, model
and access declarations out of the instructions for both assignment forms.

## An activity summary hid an available prompt size

Version comparison missed a known prompt difference when both attempts had
activity summaries. Check an unambiguous prompt independently before skipping
log replay. Keep a shared file unknown.

## Script labels displayed a local checkout path

A browser test with a replayed project script showed the full temporary directory.
The table rendered its repository grouping key. Keep the key for grouping and
show only the repository name beside the relative script path.

## Recorded diagnostics disappeared after reload

A replay could identify a rejected model while a saved live summary lost that
signal. The adapter kept it only in memory. Persist optional diagnostic counts
and flags with the attempt, without the provider message.

## Retries kept the original prompt size

A delivery retry appended instructions to the prompt file but kept the first attempt’s
size. A test read 1,935 characters while the retry reported 1,839. Count the appended
text and UTF-8 bytes only on the next attempt. An archived file shared by retries
cannot prove the original sizes.

## Quality failed to open after adding attempt measures

The metrics table captured helpers before the last dashboard script defined
them. WebKit stayed on Overview. After deferring those lookups, rendering a
closed job still failed because tool failures replaced the job failure metric.
Keep distinct keys for tool and job measures. Exercise both on a closed job
with known tokens and a missing price in the packaged page.

## Token totals and agent identities differed between views

The CLI added reasoning to output twice and waiting messages left cached input
out. A comparison also showed the primary skill in place of its assigned member.
Count cached input once, keep reasoning inside output and test with a member
whose name differs from its skill.

## Local Git and review commands inherited unrelated settings

A test value reached every local Git helper and both review commands. They
inherited the caller’s environment, either implicitly or by copying it.
Select settings per command, keep GitHub credentials away from Azure and
local Git, and test that each tool still receives its own configuration.

## Handoffs changed totals and hid read failures

Insights reread all stores for each destination. A move between reads could count
one card twice or omit it. A failed read could also look like zero activity or a
missing card because the destination had no error. Read each visible source once
per report, reject incomplete totals and lists, and check a qualified reference
against its actual origin and current destination.

## A private draft blocked an explicit restart from shared code

A paired key protected the draft, but losing the key also prevented another
runner from repeating the interrupted step from Git. Keep normal recovery private.
Require explicit confirmation for the current snapshot before starting a new visit
on a verified shared commit. Never reuse the previous visit's receipts or erase
the original checkout. Exercise takeover before and after the first publication.

## The dashboard tests still expected the old review paths

Adding whole-repository checks to text edits and refreshed branches changed
the steps shown on cards. Verify the step names and positions in the board API,
the running card and the PR waiting state whenever a template changes.

## A runner advertised a previous Git owner

The checkout path stayed the same after a Git identity change. Read one identity
snapshot per poll and use it for the accompanying cleanup. Assert that both
requests were made before checking their contents.

## A diagnostic error prevented a failure from being recorded

The output callback could throw while the card still looked active. Save the
failed stage and its original cause before invoking the callback.

## An accepted takeover could stop the winner

A second request could treat the new owner's queued work as the original assignment.
The old runner could also take the job while the stop file was pending. Match the
observed assignment and withdraw it under the same queue lock as runner claims.
Address stop signals to one navigator. A stale signal must never stop its successor.

## A saved delivery vanished after a manual stop

The first file had reached disk when the second write failed. Stopping removed the
journal. Revoke the writer and keep the original grant identity for replay only.
Keep unacknowledged results separate for concurrent slots. Restore transferred
cards by origin and revalidate the saved board when returning to it.

## A perfect report needed no inspection

Numbered placeholders passed the old scorer. Review every file, match its cited
source and record the attempted counterexample and observation separately.
Retain previous findings only. Independently challenge the conclusions before
approval, including text changes and updates to a newer target.

## An agent browser test launched an installed CLI

The test assumed that the first option selected a specific test adapter. Changing that
default exposed a real launcher in the user's home. Select the intended test adapter
explicitly and put a test shim for every supported launcher ahead of installed programs.
Unknown test invocations must fail inside the fixture.

## A rejected takeover could change the runner owner

Two concurrent MCP calls wrote their owner and tool before acquiring the navigation lease.
The losing caller could receive the job. Validate and apply the transfer inside the same
guarded write that admits the navigator. Test the stored owner and actual grant after refusal.

## A stopped card could still have a writer

The server exposed Resume before its own agent had exited. External runners can also
miss a stop while offline. Wait for hosted execution, lock the physical worktree, and
keep an explicit stop independent of later log entries. Preserve prepared publication
across stop so that a replacement confirms the exact commit instead of running the agent twice.

## An omitted tool selected a CLI on the wrong machine

A server with external runners chose the first built-in adapter even when only another
tool was advertised. Bind an automatic choice to the eligible runner at grant time.
Exercise the protocol with an unfamiliar tool and with an incompatible explicit request.

## Two development links failed in the offline handbook

The handbook browser test found unresolved links from the workspace manual to a section in a skill guide and a source-only benchmark. Link directly to the shipped guide so the handbook can resolve it. Keep development commands and their links in the development skill.

## Reused evidence could contradict a new finding

A control submitted a finding against a file still carrying an older clean check. The planner rejected contradictions in its random sample but accepted them outside it. Require a fresh assessment for either case and remove stale outcomes before validation.

## The first cohesion scan missed JavaScript exports

The syntax tree wraps exported functions and arrow declarations in export statements. Scanning only direct functions made real modules look empty. Inspect local declarations under exports and keep re-exports separate. Verify a module with two connected functions and an independent one.

## Reviewer controls missed conflicting responses and new copies

The decision probe checked the second token against other cases' winning answers. It accepted conflicting decisions such as ACCEPT REJECT. Test both conflicting and unrelated terms against each case's own alternatives. The change scanner could also report only old copies when another file repeated a block. Compare all locations on both revisions and include a fourth-copy control.

## A temporary Git test could write to the caller's index

With an external GIT_INDEX_FILE, all three helper suites wrote outside their temporary checkout while reporting success. Git environment variables override the working directory. Clear them in the standalone test processes before starting Git or a child helper. Check the external index as well as the test result.

## Code Health could pass an unread repository

All file numbers and an empty findings array produced a perfect result even with “Not reviewed.” as evidence. A failed rerun could also leave the previous PASS in place. Invalidate the result first. Require commit-bound checks for every source file, justified exclusions and explicit complexity and cohesion evidence. Challenge the evidence independently. A completed form alone cannot prove a review.

## A retry could succeed with discarded work

A delivered member receipt survived a rejected dirty worktree. A retry reused it after discarding the edits. A restart or lost grant could also clear the discard request before the worker received it. Give the retry a fresh visit and keep the request until the assigned worker acknowledges the reset. Test both lost replies and a server restart.

## An unrelated checkout could stop all polling

Auto-registration and origin changes bypassed the explicit checkout checks. An unrelated repository could invalidate every poll or send private URL parameters. Check the current remote before advertising it and narrow the advertised set to the available grants. Keep the server checks independent.

## Setup of one client could change another

An invalid TOML file triggered automatic registration of every MCP client. Preserve existing clients and surface the error in the broken one. Only explicit setup can switch a configured client.

## Draft protection ended too early

The editor accepted more edits while a confirmed action was replacing the model. The disk fingerprint also missed step files outside the expected path pattern. Protect the model until reload completes, including when navigation replaces the editor DOM. Invalidate a hidden draft after success. Include the actual referenced files in the fingerprint.

## A frozen skill hid a skill from a different scope

Combining scopes into a single directory made a group look like companion files of a flat skill. Keep colliding trees separate. Test both directions with a companion whose name matches a real inherited skill.

## A config edit deleted part of a TOML string

An example command inside a multiline setting matched the same line pattern as an actual transport key. Reading the destination correctly did not protect other fields. Use parsed key and value spans when changing transport, and check the resulting target before writing.

## Discard raced its own autosave

The editor could ask for confirmation while its own save was replacing the draft revision. Require a settled revision for both publish and discard. Test with the save response held back and with a second editor changing the draft.

## Runner tests relied on local server files

A simulated grant omitted the saved board and a separate process test inferred its checkout from a directory's existence. Both assumptions broke with isolated placement. Bundle the actual input for a regrant and record the Git common directory and job path from inside the running agent.

## Saved identities crossed ownership boundaries

A short skill name resolved against live global skills after the card started. Remote placement overwrote local board files. MCP registration could keep authentication settings when changing servers. Resolve saved work from its snapshot, isolate transferred files and check the destination before carrying connection settings forward.

## A pending installation could bind two databases

A lost commit reply and a different empty database looked identical. The initial test required reuse of an identifier with no proof of which database owned it. Persist a database reservation before writing the home claim. Exercise rollback, lost acknowledgement and competing claims.

## A later choice of branch was missing from the queue

The queue retained the initial empty branch after a pulse supplied the checkout branch. This allowed concurrent exclusive work and produced unreadable cleanup entries after restart. Reserve the repository while unresolved and use the persisted target through delivery, cleanup and recovery. Reject stale session requests before leasing.

## Publication used a different draft from the preview

Two tabs could overwrite one shared draft because only published files had a fingerprint. Check the previewed revision on every draft mutation. Compare editor defaults with the loaded member and validate workspace references across both board formats.

## Checks passed on the wrong boundary

Multiline events passed a parser test but produced invalid stdio. The architecture check missed actual template steps and flagged ordinary directories. Test physical output and both kinds of decision with real template names. Apply the same rule to upgrades by exercising a real lock with no version file.

## Custom test boards inherited unrelated template fields

Four browser tests replaced the template steps but left card types pointing to a removed step. Loading them failed as soon as the loader checked the field references. Create a minimal board before installing custom steps and exercise both loading and execution. Keep the validation in the loader.

## A stopped revision looked actionable too soon

A browser saw an interrupted card and then received a conflict when cancelling that revision. The first liveness fix changed the interpretation of previously read snapshots when ordinary navigation ended. Mark only an owner whose final release actually failed. Keep the stale-revision check and verify that the next valid owner action succeeds.

## Handbook layout depended on the host's default font

In a minimal Linux environment both generic font families resolved to Liberation Mono. Short handbook chapters overflowed two screens and a quality selector protruded from its panel. Prefer an explicit proportional font, constrain controls and render a chapter's overview diagram on entry. The old handbook URL redirects to a chapter without its original fragment.

## An unnecessary cleanup took the first poll after resume

The PostgreSQL run exposed a race after an agent timeout. A queued cleanup took the next poll before the resumed assignment was visible. The stored attempt count stayed at zero. Only queue abandoned publication cleanup after a possible push or a lost grant. Check the absence of cleanup before resuming both paired and unpaired workers.

## The first report after a restart could arrive ahead of its grant

The listener was ready while a saved assignment still waited for its card lock. Returning 503 during every such wait broke the first-report test. Wait for that assignment before checking ownership, bound the wait and let unrelated work through. Exercise a real report while holding the board lock.

## Checkout discovery interrupted a granted step

Updating the local registry cancelled the HTTP request even if the server had already issued a lease. Only wake an idle poll. A delayed response with a valid grant must reach the worker exactly once.

## Progress stopped advancing at the history limit

The number of retained events stopped at 200. Track the number evicted as well. Test a persisted card, a repeated pulse and a reader that missed more than one window.

## A saved draft or an invalid sibling blocked management

Publishing a draft and saving it were treated as one action. Deleting a board required loading every sibling. Preserve the draft on a rejected publish, verify the displayed name on removal and keep active work and incoming links protected. Test invalid YAML and a stale confirmation.

## Updates discarded unfinished input

A new revision was treated as a new form. Keep a draft with its card, visit and question or evaluation target. Recheck the latest revision when submitting. On a direct editor link, wait for the board list before selecting a fallback.

## A lost tool response could cause a second creation

Reconnecting the MCP bridge retried the previous tool call without knowing whether it had taken effect. Retry safe discovery requests only. Test a lost response and count the attempted writes.

## Extra handbook text delayed the board diagram

Adding the handoff explanation above the default routes table pushed the first diagram beyond the offline renderer's loading margin in Chrome. The route check saw only Mermaid source. Keep the introduction short and put detailed handoff guidance after the diagram. Verify the default routes on opening the section.

## Escape cleared the action search and left the menu open

Chrome consumed Escape in a populated search input on both narrow and wide boards. All actions reappeared and the dialog stayed open. Handle Escape in the action search before the native clear operation and keep it from clearing board focus. Exercise a filtered menu, verify focus returns to its launcher and preserve the focused card.

## Resume, advice and cancellation could fail during handoff

The manual stability probe held runner.lock after a card had become idle. Resume, Get advice and Cancel returned HTTP 409 even though the previous owner was gone. Wait briefly for a guarded action, check the board and visit again under the lock and reject a changed interruption. A consultation leaves the question open, so check the observed revision before starting another paid request. Exercise the handoff with the real lock held for each action.

## An arriving board list discarded an Edit workspace click

The workspace loaded first. The initial board response replaced the entire overview, including the button under the pointer. Render the board list independently and start the entrance animation with the overview. Hold the board response until pointer down and verify the edit dialog opens on pointer up.

## History moved during a click on a narrow screen

The agent list loaded before the board. When New card appeared, the header wrapped and moved History between pointer down and pointer up. Give the workspace path and New card a stable row on narrow screens. Release the board response during the click and verify the suggestion opens. Check that the board selector fills its box when the workspace has several boards.

## Moving a checkout could lose the old link

Review tests showed that moving a repository detached it before checking the destination list. JSON null also passed as an empty list. Validate all lists before changing membership and restore earlier links if the destination write fails. Exercise malformed JSON, null entries and a failed write with the original checkout intact.

## A wait_card test lost the final progress notification

The summary reached the MCP response but the test sometimes missed its notification. The client can finish a response and unregister its per-call progress handler while dispatching notifications. Under concurrent calls a session subscription saw all 1,000 summaries on each platform while the per-call handlers missed some. Keep the subscription until the assertions finish and match each notification to its request token. Require the summary in both the notification and the result.

## Answering a new question could time out on the runner

The question was readable before the previous run released its exclusive lease. The runner test continued polling after a refused answer and hid the immediate error. Let a guarded answer wait for the lease, recheck the visit under it and honour disconnection while waiting. Assert acceptance before polling for the next run.

## A linked repository was missing from the next board read

The browser fixture received success from the repository endpoint and then read a cached board without the link. Repository writes relied on asynchronous filesystem notifications. Advance the local revision after successful saves and test both adding and removing links with a frozen clock and no watcher.

## Cancelling a stopped card could still report a busy runner

The pre-push suite caught `stop_card` refusing cancellation after `get_card` reported `live=false`. The navigator saved the cleared owner before disposing its exclusive lease. Wait briefly for that lease on a guarded cancellation after a stop. Recheck the original decision under the lock and abandon a disconnected request. Reproduce the gap by holding the lease after clearing the owner.

## Parallel jobs could see a partially registered Git worktree

The five-branch test failed on Ubuntu when Git read another worktree's missing `commondir` file. The test called `git worktree add` directly and the runner also allowed concurrent changes to the same registry. Coordinate worktree setup, lookup and cleanup across processes using the clone's common Git directory. Exercise the runner's checkout code in the parallel test and keep the jobs themselves concurrent.

## The UX proposal was implemented before the owner saw it

UX inherited the delivery template, so the owner saw a coded solution at the end of review. Give design its own read-only steps. Exercise a revision and verify that the approved images and notes reach the implementation board before any product changes.

## Provider controls leaked into the board editor

Step and member forms exposed reasoning flags and packaged skills selected a level. Keep runner-specific tuning out of default workflow controls and preserve existing explicit settings on round trips.

## Parallel takes could corrupt the runner’s checkout owner cache

Two calls on the same runner populated a dictionary while a cleanup request read it. Cache the first result for each checkout in a concurrent collection. Keep the parallel card test on a single runner instance.

## A board could move under the next click in the editor

Selecting a board after a drop rebuilt the list in the last server order while the move was still pending. The next click could select the wrong board. Update selection in place, keep the dropped order until the response and exercise both clicks with the move request held open.

## A longer dialog screenshot pushed the mobile guide to two screens

The full evaluation dialog showed its new buttons but left no room below the handbook height limit at 390px. Keep the controls in the picture and check the whole chapter with its images loaded when replacing screenshots.

## Board actions appeared detached from their card

The bottom bar showed an automatically selected job even before the owner chose one. The distance between the title, button and card made the target unclear. Open the menu on the requested card and check that changing focus, filtering or a live update cannot redirect its actions.

## A corrected specification broke the acceptance format

A scripted writer appended a separate sentence after the last verification rule. The scenario reader rightly rejected it. Put a correction in the existing criterion, preserve its ID and check the recorded field and the specification used by later workers.

## Renaming an installed template made its manifest hard to edit

The board guide test appended a field to a renamed board and the loader saw a second document. The template name writer left a YAML end marker in the file. Serialize editable manifests with the same single-document writer as the workspace resources.

## Adding Prepare overflowed the mobile Columns chapter

The expanded example repeated the plan already illustrated in Dark Factory and exceeded two screens on a phone. Keep the general column example short and show template-specific decisions on their own pages.

## A card-type guide stopped all templates loading

The specialist template assembler parsed a Markdown guide in the card-types folder as YAML. The template tests caught it before release. Select only YAML definitions when composing fields and preserve sibling resources unchanged.

## Parallel branch tests skipped Prepare

The installed step list and five-branch test expected implementation as soon as the specification was written. It failed when the template added an independent critique. Exercise the whole path on both templates and check a correction returns to the author before the build.

## New screenshots pushed handbook chapters past two screens

The new examples lengthened Columns and Connections on phones and Enterprise on desktop. Keep the first view short and put additional examples in expandable sections. Check both widths. A click below the lazy screenshots in Metrics also missed its target. Reserve the images’ dimensions before they load to keep links in place.

## The board height check missed the new Actions row

The packaged dashboard test measured the bottom of the columns after a footer was added to the board. Check that the columns meet the footer without a gap or overlap and that the footer and visible Activity panel reach the viewport bottom, with and without cards.

## A clean but behind PR stopped at Merge

The approver accepted green source checks and a local trial merge even though the provider required an up-to-date PR. Merge correctly refused to write but asked the owner for a routine refresh. Check ancestry at approval and allow a fresh branch update at merge only for that verified sole blocker. Require fresh CI and approval afterwards.

## Conflict resolution skipped acceptance and review

A real five-PR test returned DOCS_ONLY after resolving a same-line conflict. The ordinary checks step still offered a direct route to publication, despite instructions to repeat review. Use separate integration checks with no documentation shortcut after resolution or a requested recheck. Keep the shortcut for ordinary text edits.

## Clean updates exhausted the conflict allowance

In a protected five-PR test, two cards needed owner replies for clean updates. One had never conflicted. Repeated changes to the target invalidated work across the queue. Separate clean updates from conflict resolution and keep the turn through adjacent eligible steps. A new source or target still requires current checks and a new approval. In the repeat run, review and acceptance sent correct work back to implementation solely because unrelated files on the target changed. Leave merge-time freshness to the queue and keep blocking on actual defects and missing evidence.

## Concurrent reviews raced to update origin/main

Two cards fetched the newly merged base at once in separate worktrees of one clone. Git rejected the second tracking ref update because the first fetch had already advanced it. Avoid writing the shared FETCH_HEAD, retry a failed fetch naming its local tracking ref once and require success before checking the accepted commit. Never retry a push this way.

## A card wait failed while Windows removed a contact file

A poll during a board handoff saw <code>board.contacts</code> but Windows denied opening it until the last reader closed. Both poll paths retried I/O errors only. Use the same bounded read retries for Windows access denials and propagate persistent failures. Keep writers outside that retry loop.

## An upgrade kept an untouched Merge skill

The upgrade check against v0.2.72 found that the new release note instructions stayed out of an inherited workspace. The migration lacked both original Merge file hashes. For each changed skill file in the first release with receipts, record the LF-normalised hash from the last release without receipts. Verify that originals upgrade and local edits survive.

## An approval test submitted both answers while the runner still held the card

The revised specification appeared before the runner released its lease. Both the stale and current answers received 409. Keep the live flag when polling and wait for the newer question on an idle card before checking both responses.

## Review setup overflowed the mobile Steps guide

The 390-pixel handbook check caught a third screen after a skill-specific setup example was added to the general steps. Keep the short example there and explain report commands in the skill guide.

## Two files in a skill upload could replace each other

Different Markdown names could produce the same skill ID. Companion paths could also reduce to the same filename. Both requests succeeded and only the last file survived. Check for duplicate destinations after normalising all names and before writing any file.

An upload with a 60-character folder and a 60-character skill name also produced a valid ID that the editor rejected. Validate the complete ID with the same catalog rule on upload and save.

## An interruption test raced the previous runner

The recovery test saw a question and immediately simulated another interruption while the previous runner still owned the card. A stale answer could receive a conflict just because the runner was busy. Wait for the changed stage and an inactive card before checking stale submissions or editing the fixture.

## A release that only changed skills could be skipped

The server compared board revisions alone. Packaged skills stayed stale until a board changed, then the refresh could replace local edits. Compare the skill package independently, only replace or retire files matching the previous hashes and publish with the validated workspace. Older chat installations could also have a receipt for the guide alone. Back up the launcher before migrating that layout.

## Setup could leave the launcher and its guide out of sync

A refresh could write the guide before noticing an unrecognized launcher. A failed server start also prevented explicit setup from repairing the launcher. Check the whole skill before automated updates, back up unrecognized files on explicit setup, and install the launcher before connecting. Keep setup accessible from any directory. The shell accepts the same command with or without the leading `kugg`.

## Cancelling agent startup left input on disk

An agent wrote its input before registering the job. Cancellation during registration skipped cleanup. Start cleanup protection as soon as the job directory exists and unregister only a job that was registered.

## A suggestion could add a skill header

For a skill without frontmatter, the proposed body became the entire file. A valid YAML header in that text changed the skill's capabilities. Check for a new header before writing or copying anything, including when a byte order mark precedes it.

## Runner selection and status could disagree with the workspace

A personal schedule could silently move to a newly connected machine while the confirmation was open. Confirm the machine ID again at dispatch or save. One lost lease left Agents showing a running job while Runners showed it waiting. Follow the active lease through expiry and reassignment. A workspace filter must also apply to runner presence for administrators with access to every workspace.

## Context and token totals overstated their coverage

The live fallback showed external paths from older signals. Withhold absolute and parent paths when building file rows. Empty usage objects and incomplete turns counted as measured zeros, skewing tokens per verified delivery. Require input and output counts while preserving explicitly reported zeros.

## A workflow test read another server's board

Two parallel test processes chose the same free port. The workflow fixture accepted a response from the other server before its own process reported a bind failure. Wait for the child to confirm it is listening before sending HTTP requests. Retry only a failed bind on a new port and exercise the collision with an already listening server.

## Runner and optimizer state could disappear or change without a new choice

A server restart restored the lease but lost the worker from the dashboard until it polled again. Show the saved grant during pulses and require a fresh poll for new work. Changing a runner type reset the repository list to its first entry. Keep the Git identity or ask for a new selection. A manual MCP optimization could reuse a scheduled agent ID and replace its settings. Reject collisions with a separate configuration.

## An optional example could turn a successful workspace update into an error

An unavailable agent directory caused seeding to fail after the workspace was published. Report the separate warning and retry on template refresh. Leave registered checkouts and edited examples intact.

## A fourth assigned skill changed how the flow map exposed the group

The handbook test expected a separate button for every skill of the design member. The map groups longer lists under the member. Exercise opening the group and reading the assigned skill as well as following a direct link from a different member.

## A helper process could inherit credentials filtered from direct agent runs

SkillOpt starts a CLI from Python. The captured process path inherited provider keys and Kugg settings, even when the direct agent launch removed them. Filter before starting the first helper, including installation, scanner probes and approved observations. Check a child process with synthetic values and verify the observer still receives its input.

## The workspace review pushed the Optimize guide past two screens

Adding a second workflow above the illustrated local CLI example made the guide 2,035 pixels tall on a 390 × 800 phone. Keep the two starting points visible, expand the local example on demand and check both collapsed and expanded layouts.

## Windows checkout identity differed from the Git root

The checkout registration test found that Git returned forward slashes while the local registry used native separators. Normalize the Git root once at discovery so CLI callers, runner path checks and checkout identities agree without an origin.

## Generated code repeated obvious operations in comments

The owner reported excessive comments. Builder and Repair lacked a final check for redundant explanations. Prefer clear names and simple conditions, preserve required documentation and explain constraints that readers could otherwise miss.

## Starting Kugg could attach a checkout without asking

Local startup joined the default workspace and an external runner could accept an unlinked repository. Keep runner registration separate from workspace membership. Ask for the workspace first, require confirmation for MCP attachment and verify the link before binding a card. Test project launcher installation on startup with a previously linked checkout. An unrelated startup directory must stay untouched.

## Chat required Git at intake and tried to attach a runner folder on the server

An outdated global launcher still required a repository. The server could not see the local path and the installed standalone runner lacked registration. Refresh managed launchers, keep installed tools aligned and check the personal runner before sending a checkout. Test upgrades through linked home directories as well as direct paths.

## A connection failure looked like a missing report

Codex reported a terminal workspace routing failure after a previous attempt stalled. The card showed an unrelated log line. Use the terminal event, retain the worktree and only retry a failed lookup automatically when no work started and the retry is still available.

## A parallel test suppressed runner traces during pre-push

A process-wide listener collected server spans without setting the recorded flag. A separate runner inherited that decision and completed its card without a trace ID. Record the parent spans in runner tests and exercise the standalone runner with that listener active, independent of test order.

## Signals showed Needs you in pink

Signals defined its own colours for questions and approvals. Use the board’s shared attention colour for the counter, card edge and map. Check both themes against the board palette.

## Inline screenshots pushed handbook instructions off the second screen

The first illustrated Optimize guide reached 1,876 pixels on a 390 × 800 phone. Show the controls beside the action, shorten repeated instructions and expand secondary examples on demand. Check page height with images loaded and verify every screenshot at both widths.

## Refresh hid the selected Insights tab on phones

A live redraw replaced the tab strip and restored keyboard focus without its horizontal scroll position. Preserve the strip’s scroll position on refresh and bring the chosen tab into view on selection. Exercise End, redraw and Home at phone width.

## Human decisions stayed outside the waiting column

Step overrides pinned questions to Approve, and a pull request requiring action still used its working step. When a board declares a column for `needs-human`, send both kinds of requests there, including previously saved questions. Keep automatic waits in the working column and preserve the resume destination.

## Card examples made the Columns guide too long on phones

The extra status and participant descriptions pushed the Columns guide to 1,815 pixels on a 390 × 800 screen. Keep the distinction between status and column visible. Put secondary details beside the expandable screenshots and check both images on phones.

## Card styling changed the board palette

Local overrides replaced the board’s attention colours and assigned pastel colours to initials. Keep the existing theme colours for the board and use its neutral surface for initials. Check both themes against the original palette.

## Repeated steps crowded the board card

An approval card showed previous rounds alongside future steps from other columns. The owner could not tell which icons belonged to the decision. Show each enabled step of the current column once, label its members separately and keep the history in Reports. Mark questions on the card even when the board keeps them in a working column.

## Optimize instructions exceeded two phone screens

The first Optimize flows page opened a detailed review by default and reached 1,734 pixels on a 390 × 800 screen. Keep the score example visible and put optional actions under expandable headings. Check the initial height and the expanded layout of both improvement guides.

## Arcade keyboard navigation blocked two pushes on macOS

The full WebKit run caught eight focus failures outside the standard CI selection.
Clicking the launcher left the dialog without a return target. Tab skipped the next
game cover. Focus the launcher before opening the dialog and keep the covers in
natural tab order with explicit `tabindex="0"`. Test Tab and Shift+Tab, then verify
focus after both Escape and the close button.

## Closing About Kugg lost focus in WebKit

Clicking a button in WebKit left the previous element focused when the modal opened. Focus the launcher before opening the dialog and check where focus lands after both Escape and the close button.

## The handbook test assumed Chromium input events

The phone viewport used a Chromium-only session. Headless WebKit ended a drag before sending any dragover event. Set the viewport through Playwright. Keep native drag coverage in Chromium and exercise the HTML drag handlers with a shared transfer in WebKit, checking acceptance, cancellation and saved order. Wait for the trigger catalog before clicking the checkboxes it replaces.

## The steps guide grew beyond two phone screens

The Git choices and the review example together pushed the steps page to 1,682 pixels at 390 × 800. Keep both tasks concise. Report the topic and actual dimensions when the handbook exceeds its layout budget.

## A last-step flag prevented a completed card from updating its checkout

A reply could finish a card without another step. A final step without Git also cleared the in-memory flag. Decide from the durable card and configured terminal state. Exercise both routes and keep the checkout safety checks.

## An unrelated working directory supplied the repository and branch

The CLI always sent the current Git origin. This could reject a local request or tie a remote job to the wrong runner. Match automatic choices against the selected workspace. Keep explicit choices separate and verify an existing card's identity again at takeover.

## A runner could receive a step it could not parse

A runner without the step repository contract could take a lease and fail loading the saved YAML. Check the protocol before assigning work, omit default values when writing steps and inspect active frozen versions before upgrading.

## Missing step input could leave a card waiting silently

A file lock produced only a server log. A missing version could throw during assignment. Keep read delays visible on the affected card, reject missing versions there and keep offering other cards in the same poll.

## An invalid workspace gave no source location at startup

A broken list in the second document produced a parser message without the original filename or line. The workspace list hid the warning. Keep the source position when splitting documents, show the error beside the affected workspace and check that another workspace remains available. A repo workspace must also tolerate a parse failure while locating its manifest for the board list.

## A dashboard test read the same snapshot twice

The test added a second checkout to an in-memory registry and expected the next HTTP request to list both. No file notification invalidated the cached response. Allow a bounded wait for the snapshot timestamp to change, then check both checkouts and their separate files on the first fresh response.

## A registered checkout gained its first Git remote

A regression test added an origin to a checkout after workspace registration. Looking up the caller only by the saved repository identity rejected the new remote because the workspace still knew the directory path. Match an explicitly supplied identity against the current checkout as well as the workspace registry. Without a caller choice, never infer a global workspace's target from the checkout used to read its board.

## An evaluation followed the checkout path to the card store

On macOS a checkout under `/private/var` and a factory home under `/var` made the evaluation path check cross a system link. This denied valid requests. Check every component of the card store from the factory home, keeping linked storage and history files out of bounds.

## A model fallback test read a cached board after an external edit

The test requested a snapshot immediately after breaking the board YAML. The file watcher had not yet invalidated the previous snapshot. Wait for the configuration error before checking the other board and resuming the original card from its saved version.

## An unreadable input blocked the next card

Opening a locked input before granting a lease returned HTTP 500 on every sequential poll. Defer that assignment and let the same poll select another eligible card. Preserve the original attempt count and any prepared publication until a runner receives a lease.

## Database notifications stopped after a transient outage

EF wrapped a connection failure in an exception that escaped the dashboard's database loop. Log the failure and retry pending revisions after a delay. Exercise failures during both polling and acknowledgement, and let shutdown cancel the wait.

## File contention exhausted retries too early

Synchronous readers failed during a board replacement, Windows writers only yielded briefly on a sharing violation, and unrelated board releases consumed a writer's lock attempts. Give readers time to see the completed file, preserve an interrupted replacement and retry only the final move of a durable write on transient Windows errors. Measure synchronous lock waits by elapsed time.

## Resizing the board interrupted a view transition

Edge reported an unhandled rejection when the viewport changed between the two captures of a board update. The cards had already updated. Handle a skipped animation through the transition's ready promise and preserve failures from the DOM update itself. Exercise resizing between captures and check both the resulting board and page errors.

## Resume raced the end of a failed run

A storage regression saw a failed card before its previous navigator had released ownership. MCP returned a working turn without starting the retry. Wait for release, reread the card, and report a timeout if the failed run still owns it.

## Moving a fresh test checkout failed on Windows

A shared-board test could fail before adding a second repository when a file handle blocked the directory move. Use the same bounded directory move as workspace installation and verify that the original folder is absent before exercising the missing checkout.

## A reader raced publication of a step receipt

An MCP wait failed on Windows when a completed member's receipt was still locked. Let readers share atomic replacements. During delivery, keep the progress cursor before a busy receipt and retry on the next poll. Recovery must still distinguish an inaccessible receipt from a missing one.

## A late heartbeat could hide a finished report

A failed pulse could throw during shutdown after a worker had finished. Preserve the completed result through shutdown and let the server validate its lease at delivery.

## Older boards could lose a shared branch

A missing retention setting used to allow cleanup. Require explicit permission to delete a remote branch and preserve branches for older cards and cleanup requests.

## Live activity rewrote the whole board

Contact and progress updates flushed every historical card under the board lock. Keep these observations separate and flush completed attempts and costs with durable transitions.

## A dashboard could keep reconnecting after sign-in expired

The reconnect loop treated an expired session as a temporary network failure. Check access on disconnect and offer sign-in when the server requests authentication.

## Cleaning up Git objects aborted offline evaluations on Windows

The first fixture left read-only Git objects behind. Recursive deletion failed before the harness could return its results. Clear the read-only attribute inside the temporary repository before deletion and skip links.

## Shared skills had identical names on the flow map

The handbook keyboard test found two buttons with the same accessible name when a second reviewer used the same skill. Include the step, member and board in the name so users can choose the assignment they want.

## Earlier verdicts reached the reviewer before an independent check

The runner put prior outcomes in every prompt and asked agents to read the summary first. Acceptance had to choose an independent counterexample before reading those conclusions. Give agents the report and receipt paths and let the assignment determine reading order.

## An operator could see every workspace on a shared server

The original role check admitted operators to a server-wide board index and snapshot cache.
Resolve workspace IDs from verified claims on each request. Include visibility in cache reuse,
filter runner diagnostics and verify the worker's workspace on dispatch and recovery. Exercise
the same board key in two workspaces through both HTTP and MCP.

## A branch could be removed after another system started using it

The cleanup check looked for pull request data that the normal report path never populated.
The regression test populated it directly, hiding the gap. A step that shares a branch must
declare retention before dispatch. Exercise the report path, interrupted delivery and older
cards as well as a fresh run. Preserve the exact-head check for disposable branches.

## Large runner reports crossed two different limits

Kestrel could reject a report before the runner endpoint applied its advertised 64 MiB limit.
Exercise the HTTP listener with a report above 30 MB, apply smaller control-message limits and
turn permanent rejections into a compact error while the lease is valid.

## Chrome could not start when two PATH entries pointed to it

**What happened.** In build #60, PowerShell found Chrome through both `/usr/bin` and `/bin`. Assigning both results to `CHROME_BIN` joined them into one invalid filename. All browser cases failed during setup. The earlier local Ubuntu check exposed only one path.

**Rule.** Select the first executable in PATH order and validate the resulting filename before starting tests. Exercise Linux launcher changes with both paths present.

## A simulated timeout looked like a CI failure

**What happened.** A recovery test wrote an invented configuration delay to its agent log. The test dashboard printed the failed card to the shared console even when recovery passed, suggesting an unrelated dependency had failed.

**Rule.** Label simulated failures and keep the dashboard transcript with the owning test. Preserve the last note, tool and unfinished files as separate recovery checks.

## Focused tests missed the normal CI browser selection

**What happened.** Local checks covered individual changes. Build #59 then failed one of its 22 Chrome cases. The local instructions allowed a smaller selection and the workflow held the only copy of the CI filters. During reproduction, overlapping test runs on Windows and Linux timed out while starting test servers. The original job summary did not identify its failed test.

**Rule.** Run the same Release build and test script locally and in CI. Keep parallel tests within each project and run the two projects in sequence. Check both test summaries before reporting readiness. Include the failing test name at the end of the log. Add focused cases for affected behaviour outside the CI selection.

## A README edit requested a reviewer without a rule requiring one

**What happened.** The editor, publisher and approver each ran 197 tests. Approval treated a hosted PR as a mandatory human review despite finding only a wording change and no applicable provider rule. A separate agent repeated the investigation and asked for a reviewer.

**Rule.** Preserve verification results and exact revisions. Reuse them where permitted. One approver identifies the rule or unresolved review that needs a person, handles feedback and waits only for confirmed outstanding decisions. Keep publication and the conditional merge separate.

## Resume looked stuck while the job waited for a runner

**What happened.** After a CLI startup failure, the resumed step waited 105 seconds before a runner took it. Only opening Advanced options checked for selectable personal runners. A new local runner took the queued step within two seconds of starting. The reason the earlier runner disappeared is unknown.

**Rule.** Show runner availability before automatic resume and connection guidance while the step is queued. Exercise failure, resume without a runner and pickup when it returns.

## Insights showed a vertical scrollbar beside the tabs

**What happened.** The shared tab style extended each button one pixel below its row. Horizontal scrolling made that extra pixel scroll vertically too. The empty Evaluations view also pointed to jobs that were absent.

**Rule.** Check the tab row's scroll height at desktop and phone widths, keep horizontal navigation available and explain when a job can be evaluated.

## Routine verification started a full dashboard run

**What happened.** The development guide directed every change to the standalone suite. A local dashboard run repeated 153 browser tests in Edge after Chrome and took over 24 minutes without asking the owner.

**Rule.** Default to the normal CI selection and focused checks. Ask before running the full browser suite or a second browser. Preserve the checks required before pushing.

## Opening Quality left Insights on Overview

**What happened.** The browser test published a measurement and finished a job, but the Quality tab did not open. Its list of measures read the duration formatter before the script defining it loaded.

**Rule.** Resolve helpers from later dashboard scripts at render time. Open the tab in the served dashboard and verify the counts after a real workflow.

## Finding a heading still left readers in a very long manual

**What happened.** The navigation tests passed when the right heading scrolled into view. Readers still had to navigate a single long document and the skill directory loaded every guide. Grouping the menu did little to reduce reading effort.

**Rule.** Serve one article per address. Exercise a complete path from setup to a decision, reopen the address and go back. Check the visible page length on phones and desktops and verify that the directory contains no guide bodies.

## The handbook hid its starting points

**What happened.** The handbook omitted the skill directory and linked to files outside the installed dashboard. While grouping the menu, a browser test caught a recovery link highlighting a different chapter. The browser also scrolled past the new shortcuts because the home anchor still pointed below them.

**Rule.** Build the skill directory from the shipped guides. Test the home anchor, direct links, parent chapter selection and local references at phone and desktop widths.

## A completed agent notification lost its summary

**What happened.** The full test run caught a bare success line from `wait_card`. The process had ended but the member outcome and receipt were still being saved. The cursor advanced and the summary never arrived. Looking up the receipt by skill could also miss a member with a different ID.

**Rule.** Advance the cursor from the same observation that emits the result. Wait for the current successful member's matching receipt. Preserve card order across parallel completions. Reproduce the intermediate writes and the resumed cursor independently of polling speed.

## Passing tests wrote to an inherited factory

**What happened.** Seven tests passed but left cards, workspaces, skills and cleanup data under a simulated user's factory. Test startup trusted an inherited factory path and skipped isolation.

**Rule.** Allocate a private factory on every test process start. Reproduce existing agent metadata inside it. Check that running the suite leaves the caller's factory untouched.

## Evaluation gave credit for unrelated evidence

**What happened.** A partial match let Blue90 stand in for Blue9 and release.py for lease.py. Replay could accept an unhealthy paused probe. A test for incorrect explanations also passed when only the probes were missing.

**Rule.** Match complete identifiers and validate recorded probes against the live contract. Hold the successful controls fixed while changing the evidence under test. Follow disabled routes without assigning an agent.

## An interrupted delivery exposed its storage path in the log

**What happened.** The storage outage test captured an exception containing a full local card path. Operators could see the retry warning but could not tell when delivery resumed.

**Rule.** Return a retryable status for interrupted report storage. Correlate interruption, deferral and recovery by assignment and record the error type without paths or payloads. A recovered delivery is separate from the outcome of the job.

## Invalid history could be accepted by a pulse

**What happened.** A runner could send an event with null text or an attempt with a null model list. The accepted state could then break Insights or a later snapshot.

**Rule.** Validate required nested values on the incoming state before saving it or renewing the lease. Verify that the valid delivery still works after rejection.

## Correct routing hid a wrong explanation in two evaluation cases

**What happened.** Two synthetic reports requested changes for spelling alone. One said the checks were current while mentioning the old revision. The other claimed all mandatory mutation tests had passed. Both passed offline replay because the evaluator matched the revision or keywords, even when the claim contradicted the evidence.

**Rule.** Score routing and evidence separately. Require the report to identify the actual discrepancy. Exercise the scorer with a correct explanation, the opposite claim and an unrelated explanation on the same route. A scripted replay measures the scorer only.

## An empty remote report could complete a step

**What happened.** A runner test supplied a valid member and outcome with an empty report. Both preparation and direct delivery accepted it. The server checked the outcome but omitted the local runner's content check.

**Rule.** Validate non-blank text for each member result before accepting files, state or publication. Keep the lease usable for a corrected report. Confirmation of a prepared report can still reuse the stored results.

## A null skill list bypassed validation

**What happened.** A generated skill header with `models: null` reached list processing and threw an argument exception. YAML can overwrite list defaults with null for both models and skills.

**Rule.** Reject explicit null lists with a skill validation error. Omitted lists and empty arrays remain valid.

## An evaluation table widened the plan on phones

**What happened.** The 390px browser check caught a 408px page. A new results table had been inserted without the plan's scroll container.

**Rule.** Use the existing scroll container around plan tables and verify narrow layouts with both test fonts.

## An evaluation rejected a correct explanation of a cycle

**What happened.** Enterprise reported the failing architecture criterion, cited both changed import sites and showed the reverse dependency. The evaluation looked for a short list of nouns and rejected the report.

**Rule.** Score the criterion result and the relevant evidence. Keep the original result, check the corrected scorer against saved responses and test contradictory evidence.

## An accurate rejection had an unreadable commit claim

**What happened.** The first live recovery evaluation found a stalled batch and returned CHANGES. Acceptance added a recheck note on the commit line. The evidence index could not read the full ID with that suffix.

**Rule.** Keep one standalone revision claim and place commentary on other lines. Record the observed decision and evidence quality separately. Check the actual receipt with the packaged index.

## Incomplete evidence looked conclusive in helper output

**What happened.** Offline counterexamples counted an unfamiliar JUnit failure attribute as a pass and matched a valid commit alongside a malformed claim. Two partial provider responses produced usable digests. An unrelated global.json also selected .NET.

**Rule.** Exercise contradictory and incomplete inputs. Keep unfamiliar results unknown, check declared totals, reject ambiguous claims and send incomplete observations to full inspection. Derive stack hints from project-specific evidence. Always verify the original reports.

## A documentation commit needed a fresh verification pass

**What happened.** The delivery fixture committed documentation after review and expected a single checks report. The test agent then failed to report the new decision. An unconditional fix also sent an unsupported outcome on a custom board with a single automatic exit.

**Rule.** Exercise both a real documentation commit and an unchanged revisit. Require distinct evidence for the two revisions. A test agent follows the outcomes offered by its assignment, including an automatic exit on another board.

## Container replacement discarded an assignment

**What happened.** With a new hostname and the same local volume, startup treated a stale navigator as an owner stop. It discarded active leases, interrupted file deliveries and pending routes. A retry could get HTTP 200 while the card never advanced. With a reused hostname and PID, a fast restart instead mistook the previous server for a live owner.

**Rule.** Keep the assignment when releasing an abandoned navigator on local storage. Require the exclusive card lock and recheck the owner, timestamp, assignment and visit. Exercise changed and reused host identities, an occupied lock, explicit stop and a pending outcome. Use the same physical temporary directory for the test home and workspaces, including on macOS.

## The listener rejected reports during recovery

**What happened.** A locked board delayed startup. The listener accepted traffic before the queue contained its leases, so a valid early report received HTTP 409 and the runner stopped retrying.

**Rule.** Bind the port first. Hold runner requests until startup has restored the queue. Submit a report while the board lock delays recovery and verify the resulting route.

## A server restart stopped a live attempt in the history

**What happened.** Releasing or reclaiming a navigator closed the agent's attempt. The server accepted a new pulse on the original lease but kept displaying the attempt as stopped.

**Rule.** Separate navigator ownership from agent attempts. Keep a matching lease's attempts open across restart. Close them when replacing the lease and reject pulses on the old grant.

## A blocked write outlasted the runner lease

**What happened.** The server saved the first file but could not replace the second. After expiry the next poll failed the card and discarded the staged report while the folder was still blocked. A separate check found that preparation accepted malformed file data before publication.

**Rule.** Validate the card visit and file data before acknowledging preparation. Keep the staged submission when storage is temporarily unavailable. Retry the original writes on a later poll without issuing a new assignment. Test both a blocked second write past lease expiry and a server restart.

## Rejected and late pulses changed the card or its reservation

**What happened.** A rejected pulse extended the in-memory lease before validation. Copying an older card over the current one lost a changed cost limit and newer events. A late terminal snapshot without a price could also erase a known cost.

**Rule.** Check the saved grant and persist the pulse before extending the in-memory lease. Merge the fields a step produces, preserve owner settings and keep known costs and outcomes. Test expiry with a controlled clock and compare the resulting history in Insights.

## A failed model attempt appeared as stopped

**What happened.** A runner set an error status without sending its final snapshot. The fallback checked the status on the object, skipped the save and left a running entry that shutdown marked as stopped.

**Rule.** Track whether a final snapshot reached storage. Test model fallback both with and without a status set by the agent.

## Restart lost the acknowledgement for a completed step

**What happened.** A restart test kept the finished card and its cost but returned HTTP 409 for the identical report. Only the running queue remembered acceptance. A second test interrupted a remote file transfer and found that recovery left the prepared publication on disk.

**Rule.** Store the receipt, accepted commit and pending outcome with the card. Retry the original file delta only before acceptance. Test lost replies, changed content, cleanup and restart on both sides of the routing write. Count agent invocations independently from report deliveries.

## The demo treated Rejected and Done as work columns

**What happened.** The 0.2.51 colour check grouped every column except Needs you with its board. It missed the intended black backgrounds of Rejected and Done and the red Rejected icon.

**Rule.** Compare the final columns separately in the installed Enterprise demo. Verify their shared background and the rendered red and blue icons alongside the inherited work columns.

## Three demo columns kept their old backgrounds in 0.2.50

**What happened.** The server installed the darker Enterprise board colours, but Triage, Fix and Verify still had explicit backgrounds. The upgrade check only compared board colours, so it missed what users saw.

**Rule.** Leave the background unset on columns that should follow their board. Compare rendered column backgrounds in the demo and check that Needs you keeps its distinct colour.

## The demo kept its old board colours after an upgrade

**What happened.** The darker Orchestrator and Bug Factory colours were saved in a local workspace. The packaged Enterprise boards still had their old colours, so the container received no new template revisions at startup.

**Rule.** Change shared defaults in the packaged template. Check the installed boards and restart an older inherited workspace with the new build to verify what the dashboard receives.

## Disconnecting a repository workspace failed on Windows

**What happened.** The clean checkout test hit access denied while renaming a local registration. Holding its `.repository` file open for reading reproduced the failure. A single rename gave a concurrent reader no time to finish.

**Rule.** Use the bounded directory move in `BoardFolders` when retiring a workspace or its registration. Verify that disconnect succeeds after a brief read lock, preserves the checkout and allows the owner to reopen it. Persistent failures must still surface.

## A healthy Collector delivered metrics to Prometheus while Aspire received no traces

**What happened.** The Collector was listening, but its gRPC exporter tried TLS against Aspire's local HTTP profile. The health endpoint stayed green. Separately, Grafana's filesystem watcher missed changes on a Windows bind mount.

**Rule.** Derive the gRPC transport from the dashboard profile. Run [the end-to-end check](../tools/check-observability.ps1) after changing the local stack. Check a trace in Aspire and a counter through Grafana. Use a polling interval above ten seconds for mounted dashboards and try adding and removing a file.

## An unknown MCP tool name survived the metric filter

**What happened.** The server trace showed `unknown`, but a test found the supplied name in the OTLP metric payload. Filtering the dimensions of the SDK histogram still allowed discarded attributes on exemplars. The SDK also copied unsupported method and prompt names into span names and wrote rejected tools to the console. A separate trace test found that creating a card detached the run from its MCP tool.

**Rule.** Use known protocol methods and registered tools, preserve the tool parent when it starts a run, and test the complete exported payload of each signal with synthetic private input. A clean dashboard view alone cannot establish what left the process.

## An automatic pull was promised but only a manual instruction shipped

**What happened.** The server requested branch cleanup after delivery. No runner received a request to update the owner's checkout. The report and the manual pull instructions were mistaken for a working feature.

**Rule.** Test the personal runner against an actual Git remote. Advance its target independently, let the runner poll, then verify the local files, HEAD and card events. Exercise unsafe checkouts, other owners, team runners and restart separately.

## A local checkout made a completed job look unpublished

**What happened.** The owner looked for the change in their local checkout and could not tell whether the job had published it. The report did not make clear that the hosted PR and the developer's checkout have separate state.

**Rule.** Identify a completed hosted merge by its PR URL and resulting commit. The personal runner reports checkout synchronization separately. A skipped update leaves the completed delivery intact.

## Runner silence and card type changes were invisible in Signals

**What happened.** The map assigned colours by arrival order and treated a live card as running even when waiting for a worker or when contact had stopped. A quiet server could leave a stale colour visible indefinitely.

**Rule.** Derive activity from the current card and assignment. Recheck contact against the dashboard clock even without new events. Test simultaneous states, a fresh heartbeat, changes of type and terminal cards with recent events.

## An unclaimed card disappeared from Signals

**What happened.** A new card showed “Waiting for CLI” on the board while Signals reported no activity. The map only tracked running jobs, failures, stops and requests for an answer.

**Rule.** Show an unclaimed card at its configured entry step in the card's warning colour, even before the first agent event. Count it separately from running cards and human questions. Verify handoff and reduced motion.

## An offline computer left unpublished work on its disk

**What happened.** The server could reassign a step and the next worker could fetch accepted commits. Edits made before a push existed only in the first worktree. A later checkout could also start from a newer default branch.

**Rule.** Show the last saved time separately from the last accepted commit. Use opt-in encrypted drafts and check the exact Git base before applying them. Test two clones, an advancing base, server restart, out-of-order saves and stale leases. Never imply that a fresh runner can recover unsaved edits.

## A dashboard switch left the personal worker polling the old server

**What happened.** The CLI and MCP could change targets while the detached worker kept the address it received at launch. A shared dashboard could show a waiting card while the computer still asked its local server for work.

**Rule.** Use one saved selection. Require explicit permission for the exact HTTPS origin, recheck it on both sides of each poll and let active leases finish against their original server. Verify switching back, offline revocation and duplicate launches.

## A normal ingress host could not reach Kugg

**What happened.** The server listened on all container interfaces but accepted only loopback host names and generated localhost links. A shared dashboard and MCP endpoint could not use their HTTPS address.

**Rule.** Derive one exact host from the ingress rule, check the browser origin and use the same address for links. Keep the local host restrictions in place and verify that an unrelated Host or Origin is refused.

## Closing the launching terminal stopped the local runner

**What happened.** The first detached worker survived repeated dashboard commands within a shell but disappeared when the terminal session closed. The container remained healthy with no worker to pick up cards.

**Rule.** Separate the worker from the launching terminal on Unix. Check its process identity across launches and verify it exits when its server stops.

## Signals had a second board filter

**What happened.** The header could show All boards while a local selection silently narrowed the map to one board.

**Rule.** Use the header's board selection for Jobs, Boards and Insights. Verify the map and active cards after changing views and returning to All boards.

## A demo review both requested a decision and denied it was waiting

**What happened.** The summary displayed the waiting stage, but the footer inferred the state from the absence of response actions.

**Rule.** Separate a card’s state from the actions available to its viewer. Explain read-only examples and offer an actionable example.

## Running Jobs checks in isolation reused a stalled runner

**What happened.** The first motion pass simulated ten minutes of silence. In the Jobs-only suite, navigating back to the same fragment kept that runner stalled for the second pass.

**Rule.** Load a fresh demo document for each motion preference, regardless of which areas ran before it.

## Signals motion checks depended on visible labels and canvas size

**What happened.** Edge timed out after navigation reduced the available canvas width. The probe relied on labels that disappear when they overlap. Switching to dots alone still allowed comparisons across different canvas sizes in Chrome.

**Rule.** Measure motion on the dots themselves over a full interval at one canvas size. Exclude pulses, rings, draw order and whole-graph movement. Check both motion preferences.

## An approval choice carried over to the next card

**What happened.** Successful creation cleared the text but left automatic checkpoints selected. Changing boards could carry the same choice into another workflow.

**Rule.** Reset optional automatic approvals on creation and on a change of destination board. Describe mandatory approvals in the form. Keep the request on an ambiguous failure and offer a refresh before retrying.

## A wide menu covered mobile actions and a closed drawer stayed accessible

**What happened.** Opening the menu by default on wide screens exposed a resize bug. Narrowing the window left the menu on top of controls. A grid rule also overrode the drawer's hidden state after Escape.

**Rule.** Recalculate navigation on breakpoint changes, preserve desktop preferences and check focus and visibility after closing a conversation. Exercise desktop to phone transitions within one page.

## Triggers hid the built-in job sources

**What happened.** The trigger list showed only external previews. A repository field and an action to add a connection made it unclear what started a job and where it arrived.

**Rule.** Show built-in sources alongside configured triggers. Keep access settings in Connections and the receiving link on the column. A filter must work without choosing a repository. Test the full setup from an empty workspace, including cancellation and removal.

## An empty connection got stuck in YAML

**What happened.** Opening YAML on a new Jira or Azure DevOps connection produced empty fields. Returning to Form applied the validation for a saved connection and rejected the editor's own template.

**Rule.** Switching views must preserve incomplete fields and automatic IDs. Reject unknown or duplicate YAML keys before populating the form. Require a complete connection on save and workspace load. Test both providers with empty and partially edited drafts.

## A reserved Jira source appeared as a configured preview

**What happened.** The dashboard parity test caught a bare `jira` source being relabeled as a preview. The display looked only at the provider name and ignored the absence of settings.

**Rule.** Keep bare reserved sources recognizable. Indicate the absence of automatic starts on configured external rules and test both cases.

## The offline handbook check failed while recording requests

**What happened.** The Linux build stopped before release when Playwright appended a request to a list while the handbook test was checking that Mermaid had not loaded yet.

**Rule.** Record concurrent browser events in a thread-safe collection with snapshot enumeration. Keep the checks for lazy loading, the local script and offline rendering.

## Skills did not show which copy an edit would change

**What happened.** The active list merged board, workspace and global skills by ID. The file view showed only the relative filename, so the owner could not tell which boards would be affected by an edit.

**Rule.** Show the source and file path when reading and saving. Test switching sources on a companion file, saving a narrower copy and deleting that copy to reveal the original.

## A late settings refresh replaced the newly opened view

**What happened.** The clean checkout test lost the editor columns after returning through Settings. A delayed workspace response could replace the shared page body after navigation. Holding that response reproduced the problem in the editor, Skills and Memory.

**Rule.** Invalidate pending workspace requests on navigation. Test a refresh that finishes after the next view has appeared.

## Removing a skill override lost the selection

**What happened.** A browser test caught the library returning to the first row after deleting a board override. Deletion cleared the skill ID and a search could run before the refreshed list arrived.

**Rule.** Keep the ID selected when another version exists. Wait for the deletion result and check the active source before searching again.

## YAML opened a different part of the board

**What happened.** Selecting a column and choosing YAML could show the previously opened file or the first changed file. The editor kept the file choice independently of the selection on the board.

**Rule.** When opening YAML, resolve the selected part against the saved draft. Use its actual file and locate inline columns in the displayed board text. Keep manual file choices during redraws.

## Passed acceptance criteria were shown as gaps

**What happened.** A card passed acceptance on all five criteria and merged, while the dashboard marked every criterion "Gap" in yellow and red. The acceptance skill writes its table as AC, Verified by, Result, Notes. The dashboard read the second column as the result, so it judged the verification method instead of the verdict.

**Rule.** Read a report's result from the column its heading names, not from a position. Test the parser with the exact table the skill asks for, including a command with a pipe in a code span.

## A card failed because its own worktree was registered as the checkout

**What happened.** A card failed at its sixth step with "branch is already used by worktree". The agent CLI of the previous step had started Kugg inside the card's worktree. Kugg registered that folder as a repository, and because it has the same address as the real checkout it replaced the checkout in the workspace's list. The next step resolved the worktree as the checkout, derived a different worktree path from it and asked Git to check the card's branch out a second time.

**Rule.** A folder under the engine's worktree directory is never a checkout. Refuse it in the workspace's repository list and in the registry, and skip it when Kugg starts there. Test with a real worktree that shares the checkout's address.

## Empty boards crowded the top of the dashboard

**What happened.** The empty workspace layout compressed every board into a short strip. Adding the first card anywhere in the workspace made every open board a full screen tall.

**Rule.** Give open boards a common minimum height and let each grow with its own cards. Test the first card, a long column, scrolling and collapsing while the board heading is pinned.

## The installed demo still showed one board after saving Enterprise

**What happened.** A new demo used Enterprise, but the original installer had already selected Dark Factory for existing users. Changing the template saved the manifest alone. The old browser test even expected one board after saving. Restarting appended new boards after the existing delivery board.

**Rule.** Upgrade the untouched sample while respecting explicit selections and owner changes. Publish the chosen template, board definitions and workspace settings together on Save. Exercise the installed single-board demo, verify all three names in order in Settings and Dashboards without restarting, and prove that a rejected save leaves the previous workspace intact.

## The workspace picker showed a half-installed template

**What happened.** A dashboard poll during creation saw three inherited board IDs and zero installed boards. Opening settings immediately showed all three as new and disabled their checkboxes.

**Rule.** Read the workspace list under the same lock as creation. Test a read between saving inheritance and publishing the boards.

## Creating a workspace mixed template choice with future updates

**What happened.** The same template appeared as a copy and under “Follow templates”. The distinction was unclear. A refresh could replace the whole workspace on every startup, including boards the owner added.

**Rule.** Offer each template once and make updates opt-in. Track revisions per inherited board. Test independent boards, shared documents, deleted boards and a repo checkout without generated files before changing refresh behavior.

## The CLI offered boards that could only receive handoffs

**What happened.** With three boards in the demo, `kugg run` offered all three even though only one accepted new MCP cards. The CLI discarded the triggers returned by the server.

**Rule.** Select an entry board by its declared source. Test a handoff destination and a dashboard-only board ahead of the eligible board, including selection by explicit ID.

## Creation was easier to find than removal

**What happened.** The workspace list offered creation while deletion was an icon inside settings. A click on a generic confirmation was enough. Boards, cards and instruction files also lacked a matching removal action.

**Rule.** Pair creation with visible removal and links with disconnection. Require an exact name for workspace and board removal, including a server check against current state. Test cancellation, stale confirmations, active work and isolation of archived data.

## A locally green run missed a scheduler failure before push

**What happened.** The telemetry test passed locally when it ran before the agent directory existed. In build #6 another test had already created the directory, activating the scheduler. The follow-up push went out while local browser checks were still running.

**Rule.** Arrange the triggering state in the regression test. Check the outgoing commit in a clean directory with an existing agent library and wait for all required local results before pushing.

## An unreadable checkout registry blocked scheduled agents

**What happened.** With an agent directory present, a test saw the same broken registry reported by the boards API and the scheduler. The scheduler used board discovery to find workspaces, so a failed checkout lookup also stopped it from checking schedules.

**Rule.** Read schedules from the host's workspace list. Skip unavailable workspaces and keep scheduling independent of checkout discovery.

## An invalid upload could replace an existing skill file

**What happened.** A batch containing a valid replacement and a second file without a name returned a validation error. The first file had already been overwritten.

**Rule.** Validate all names, skill metadata and destination paths before writing the first file. Each replacement still uses an atomic write.

## Workspace skills remained available after the checkout path changed

**What happened.** A test replaced a registered workspace directory with a symbolic link. Its boards became unavailable, but the skills API still treated the linked folder as the workspace root.

**Rule.** Keep an unavailable checkout registered so its owner can disconnect it. Respect the same path check for the skill library and all file operations.

## An interrupted board replacement could lose its only copy

**What happened.** A test left only `board.json.tmp` on disk. After a short wait the store treated the board as new and overwrote the pending file. A JSON null or missing card list could also allow an update to proceed.

**Rule.** Allow a new board only when both files are absent. After waiting for a replacement, report any incomplete write and preserve its contents. Require a card list when reading an existing board.

## A CLI error could look successful

**What happened.** A test CLI returned exit code zero with an error in its last result. Kugg logged the error but counted the run as successful.

**Rule.** Honor both the process status and the final result. Test multiple results in one invocation because an earlier turn may have failed and recovered.

## A card could mistake another checkout for its worktree

**What happened.** Regression tests found that an existing Git marker was enough to accept another repository or branch. Without a marker, Git could answer from the enclosing checkout.

**Rule.** Verify the branch and common Git directory before reusing or removing a worktree. Require its own Git marker before reading a clean head or restoring files.

## The server acknowledged an invalid runner outcome

**What happened.** A test submitted an undeclared outcome for an automatic route. The server accepted the report, then failed the card when it tried to route it.

**Rule.** Validate member IDs and outcomes before saving or acknowledging a report. A partial response is allowed only when a sequential step stopped to ask its owner.

## A cost question could reuse the previous answer

**What happened.** A regression test answered an agent question on a board with a cost limit. The subsequent budget question kept the same visit, so a duplicate reply could authorize spending and overwrite the first response.

**Rule.** Give consecutive questions distinct visits and response files. Preserve the remaining step allowance when no step ran.

## A completed report could outlive a change to the card

**What happened.** A runner recovery test changed the reference on the second lease. The runner reused the previous report because it compared transferred files and assignment metadata but missed prompt inputs stored on the card.

**Rule.** Check the card inputs as well as the transferred files, lease sequence and source before reusing completed work.

## A test runner timed out waiting for a failed step

**What happened.** The trace test timed out waiting for its own runner. Its poll watched the shared checkout registry. A write by another test could cancel the request while the server was assigning the step, leaving it leased beyond the test timeout.

**Rule.** Runners with injected test agents use their fixture checkouts. Only tests exercising registry changes should watch a registry, with a path of their own.

## A tool list blocked ordinary Codex cards

**What happened.** Seven Chrome tests failed in Intake when Kugg made every skill tool list mandatory. Codex could not apply the requested names.

**Rule.** Keep provider tool selection separate from repository write protection. Warn when Codex has no equivalent list. An explicit lean setting still requires support. Exercise the shipped factory as well as custom boards.

## A runner returned before a handoff started

**What happened.** The three-board test timed out while its first step was still waiting for a runner. Test dashboards shared the pending branch cleanup directory. A successful runner poll can handle only cleanup, leaving the expected step in the queue.

**Rule.** Give each test dashboard a separate cleanup store. Use an explicit shared directory when testing recovery across restarts.

## Standalone checkout failed before the first build

**What happened.** Building a copy of Kugg on its own failed with MSB3202. The solution named a project outside its root, and some skill inputs would silently disappear in a separate checkout.

**Rule.** Keep all build inputs under the Kugg root. Check the solution paths and compare embedded skills with Kugg's own source files. Verify a separate copy with a clean package cache, including Aspire and the server image. A parent repository may package Kugg as a downstream consumer.

## Parallel tests could interrupt board editing and dragging

**What happened.** A concurrent startup refreshed a test workspace between an external edit and a publish assertion. The activity splitter test also used mouse coordinates immediately after viewport changes.

**Rule.** Hold the workspace write lock across the synchronous conflict scenario. Let Playwright wait for the splitter to receive pointer events before measuring it, and verify capture before dragging.

## Questions that got no answer were read as "no"

**What happened.** A review of Kugg for one kind of fault found eleven places where code asked something, got no answer and still acted on one. None had been reported by an owner. The ones that could lose work:

- A card's worktree folder that had lost its `.git` was deleted, with the work in it, when re-attaching it failed.
- A list of repositories that could not be read (`repos.json` of a workspace, or the machine's registry) was taken as empty and written back with one entry.
- `git status` failing before a read-only step was logged as "the worktree has uncommitted changes", and the step's changes were then not undone.
- A skill whose header had a mistake in it ran with write access and every tool, whatever the header asked for.
- `get_card` over MCP said "No card" when the board's cards could not be read.

**Cause.** One return value for two answers: `null`, `[]` or `false` meant both "no" and "could not tell", and the caller could only act on "no".

**Rule.** A check that runs a command, reads a file or parses something has three answers: yes, no and could not tell. "Could not tell" throws or takes the side that loses nothing: keep the folder, do not write the list, refuse the board. `UnknownIsNotNoTests` holds one test per fixed place. Each asks something that cannot be answered and checks that nothing was concluded.

## A step that was switched off showed on every card as not reached

**What happened.** Steps got a `disabled` switch, and the template got a mutation step that ships off. Every card on the board then showed one more mark in its row of steps, titled "Mutation tests — not reached". A card never reaches a step that is off, so the mark would have stayed grey on every card for good.

**Cause.** The runner skipped the step, but the board draws a card's remaining steps from the column's step list, and nothing told the board the step was off. The engine and the page each had their own idea of which steps a card goes through.

**Rule.** A setting that changes which steps run is sent to the dashboard with the step (`BoardsApi.DescribeSteps`), and every view that lists a card's steps reads it. `PackagedDashboardTests` counts the marks on a card and caught this before it was shipped.

## The stop rate counted the way forward as a send-back

**What happened.** Insights got a count of how often each step sends a card back. In its first version a builder that finished rework and passed the card on to the checks was counted as sending it back, so the step doing the rework looked like the one stopping cards.

**Cause.** "Back" was defined as "to a step the card has already been in". After one round of rework every step ahead has been visited, so every route counted.

**Rule.** A route leads back only when its destination was first reached before the step that chose it. A measure of how often something stops work is tested with a card that goes round twice, not only once.
