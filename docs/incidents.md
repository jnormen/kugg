# Incidents

Each entry is a fault that happened while building or running Kugg, its cause and the rule it left behind. Read this before you simplify a check or remove a rule: most of them are here because something broke.

Add an entry when a fault reaches the owner, or when a test catches a change that would have broken a rule. Keep it short: what happened, the cause, the rule. Newest first.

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
