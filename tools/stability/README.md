# Manual Kugg stability checks

Run from the repository root with Python 3.9+, Git with `merge-tree --write-tree`, and the solution's .NET SDK.

```sh
python3 -B tools/stability/run.py
```

This command builds Release and starts its own loopback Kugg servers. No build target, .NET test discovery, Git hook, workflow or timer starts this tool. It refuses standard CI environments. Do not run another test command concurrently. The default uses scripted agents and local Git without remotes. Each round creates disposable factory homes and checkouts. It never uses the operator's boards or pushes a branch.

The default is three rounds of twelve concurrent requests plus five other cards per round. For a longer unattended check, explicitly start a finite series.

```sh
python3 -B tools/stability/run.py --rounds 20 --cards 12 --seed 1000
```

Use 1–100 rounds and 3–24 concurrent cards. The seed increases by one each round. It fixes the repository assignments, while the OS still schedules the work. For a specific failure use its seed and card count with one round, after inspecting the evidence.

## What counts as a pass

| Scenario | Required observations |
|---|---|
| Parallel Enterprise intake | Each returned ID is unique and belongs to the intended one of three repositories. Unclear work on Auto stops in triage with a question. |
| Server loss | Kill the server with questions visible. On restart compare workflow, question and step history for each ID. |
| Two tabs and an old request | One answer per visit succeeds. A simultaneous duplicate and an answer from the previous board are both refused. |
| UX review | All cards pause in Approve. Feedback produces exactly one additional design and a revised preview. Neither round may build or merge. Every target stays clean at its original revision. |
| Owner stop and restart | Stop the active dispatcher, restart the server, resume once and reject a stale resume. Intake runs once. |
| Lease handoff | Hold the real runner lock after the prior owner is gone. Resume, consult and cancel must wait for release. Two concurrent requests for advice must launch only one consultation and preserve the question. Cancellation is final. |
| Two branches, one target | Both branches reach review from a shared base. Exactly one merge is allowed. Check both Git parents against the review receipt. The other card must see the new target and pause in conflict resolution. |
| External target advance | A scripted external commit between approval and delivery creates a real conflict. Abort the attempted merge, preserve both heads and ask for a decision. |
| Blocked check | Even on Auto, the card must pause at merge with a question. The target must stay unchanged. |
| Machine-facing work | The REST cases go to Dark Factory without UX. The optional model probe also covers MCP. |

A question is a required success condition in several cases. The checker distinguishes `needs-human` from failed and stopped cards even when they share a column. A passing run requires the expected reason, stage and side effects. An unexpected stop, lost card, duplicate action, unauthorized merge, failed check or deadline ends the campaign with a nonzero exit. The tool never retries a failed scenario to obtain a pass.

## Follow a bug through local delivery

After `dotnet build Kugg.slnx -c Release`, run `python3 -B tools/stability/bug_pair.py`
separately. Four disposable Enterprise installations start from the same commit
and request. The server and its runner use local files and Git. Agent decisions
and PR operations are scripted. No model or remote repository is used.

| Case | Expected result |
|---|---|
| Healthy | The repair passes the original regression and an independent batch at the expiry boundary. |
| Expiry | A plausible repair passes the regression. The batch sends it back to Fix exactly once. |
| Interrupted | Fix reports a file change and exits before committing. Resume must find the exact draft. |
| Restart | Kill the server after Git merges, before the agent writes its report. After restart check the original assignment, explicitly stop it and resume. Verify the existing delivery without another write. |

Both recoveries must reject a duplicate resume. Inspect the printed directory for
server logs and JSON results. Compare the simulated PR history, verifier and merge
receipts, ordered Git parents, terminal card and clean checkout. Each case must
leave one merge, only the main worktree and a passing batch on the target.
On rework the scripted fixer adds a test at second 60. The driver also runs
the delivered tests against the rejected revision and requires that specific
assertion to fail.

## Verify the two candidate repairs

After the Release build, run `python3 -B tools/stability/bug_review.py` for
scripted controls. With authorization, add `--live --model MODEL` to use at
most two ephemeral Codex CLI sessions, each limited to 150 seconds. Each can
make multiple requests. Account quota or charges may apply without a monetary cap.

Only the first verifier on each card uses the model. It receives the rendered
assignment, remapped paths, a separate local checkout of the candidate and
main, and the synthetic card files. The transport specifies the plain probe
command format for recording. The verifier chooses its own inputs. The CLI
runs read-only. Use a disposable environment for sensitive machines as the
checkout alone does not restrict local reads.

Inspect the printed directory. Compare both prompts and the JSONL command
results with the report, especially the original failure, competing prediction,
exact revision, batch at expiry, neighbour and pause. Read the explanation
manually. The automatic check requires cited multi-item probes at 59 and 60
and a paused control at or after 60. These criteria belong to the fixture.
A matching command and cited label cannot establish the explanation's meaning.
The adapter writes the returned report and outcome. Kugg routes that same
card. Any rework, second verification, reviewers and PR host are scripted.
Check the JSON receipts, local Git parents and independent target probe as
in the original pair. CLI usage is recorded separately from Kugg's step data.

## Verify a wording edit and a new feature

After the Release build, run `python3 -B tools/stability/planned.py` separately.
Four isolated Enterprise jobs start from the same working dispatcher. As in the
bug probe, Git is local, PR operations and reviewer judgments are scripted,
and no model is called.

- The text edit must pass through Code Health before PR. Only the requested
  sentence may change. The example command and dispatcher behaviour must survive.
- The feature adds `--pending` to the fixture's internal probe. A new test must
  fail before implementation. Checks reruns the tests on the commit. Acceptance
  probes expiry and pause. An independent caller on main checks all JSON fields
  with and without the flag on seven items before expiry, at expiry and paused.
- An unclear request pauses at Triage with `ASK`. The owner specifies the flag.
  The next dispatcher must read the linked answer and pass it to Specification.
- A safety-critical consumer triggers a scripted `OWNER_APPROVAL_REQUIRED`.
  Request changes, reject approval of the superseded visit, then approve the
  revised specification. Acceptance selects the full five-member review.

The last two jobs run on Auto. Kill the server while waiting, restore the same
question and reject blank answers, stale visits and attempts to resume without
answering. Both jobs must still meet the feature checks. The scripted outcomes
test enforcement of the selected route. They cannot establish whether a model
will detect uncertainty or risk. The reply action selects the destination.
Use **Request changes** to send work back. **Send answer** continues even if
the text expresses disagreement.

Inspect the printed directory for routes, versions, selected prompts, receipts,
decisions, changed files and observed results. Each job must merge the approved tree once
and leave only a clean main checkout.

## Verify checks after a target change

After the Release build, run `python3 -B tools/stability/integration.py` separately.
It runs the healthy dispatcher feature and three Enterprise jobs with real
local Git and Python tests. The PR and agent decisions are scripted.

| Case | Expected result |
|---|---|
| Red | The snapshot already rejects item assignment. The new flag tries to mutate it. The failing test must send the card to Build before any PR. Fix the code and keep the test. |
| Advance | After approval, an external commit protects the snapshot. Each branch passes alone. Git combines them cleanly, but the exact combined tree fails the feature test. Require new checks, repair, review and approval on the updated PR. |
| Conflict | After approval, an external commit sorts JSON keys on the same line the feature replaces. Resolve on the card branch. Preserve both behaviours, repeat checks and review, then approve the new pair. |

Inspect the printed directory for visit receipts, revision pairs and independent
test replays. The probe reads the files back from the Git commits and tests
the delivered CLI on main. A merge into the card branch is distinct from the
one permitted delivery to main. The board follows reported outcomes. The
scripted agents detect the failed tests and changed target, so these runs
cannot establish whether a model will make the same decisions.

## Run a factory without Git

After the Release build, run `python3 -B tools/stability/depot.py` separately.
It installs [North Depot](depot.yaml) and two workspace skills in a temporary
factory home. Git is absent from the server and agent search path. The local
runner uses each card's workspace folder. No repository, PR or model is used.

The second displayed column receives the job. One member groups and totals the
arrivals. Another reconciles the bins and prints the label. The same three rows
must produce A=6 and B=4. Inspect the printed directory for prompts, skill
versions, card history and the actual counts and labels read from disk.

| Case | Expected observation |
|---|---|
| Fresh | The job follows COUNTED and BALANCED to done. |
| Blind | The sorter swaps the bins. A clerk checking only the total accepts ten units. The job ends successfully and the independent check must detect the wrong label. |
| Recount | Given the same swapped bins, the clerk reports RECOUNT. The board sends the job back once and the corrected label matches both bins. |
| Restart | Stop the clerk with a partial label, kill the server and change the live skill. Resume once. Keep the saved counts, draft and original STOCK heading. A duplicate resume must fail. |
| New | A new card uses the updated skill and prints UNITS instead. |

These are scripted interpretations of the assignments. The probe checks the
outcomes against the routes and the files against a separate answer key.

## Check real decisions on the same stock order

After the Release build, run `python3 -B tools/stability/depot_review.py`.
The default checks the scorer and both paths with scripted responses. With
authorization, add `--live --model MODEL` to use up to two independent Codex
CLI launches. Each has a 150-second timeout and can use multiple requests.
Account quota and charges may apply. There is no monetary cap.

Only the first clerk decision on each card goes to Codex. The driver sends
the rendered instructions with local job paths replaced, the synthetic order
and the counts inline. The two counts change places in the second case.
The model runs read-only in a separate empty directory with no answer key.
It returns an outcome, a structured comparison of ordered and counted units
and the proposed label. The driver supplies the response format, writes the
files and lets Kugg route the card. Sorting, any correction and the final
check after a correction are scripted. This measures a decision given all
the inputs. It does not test independent discovery of files or isolate the
effect of the skill from the route descriptions and response format.

Compare `fresh.txt` and `recount.txt` in the printed directory. See
`events.jsonl` for CLI answers, usage and separate scores for the decision,
evidence and label. The card JSON records the actual routes and final files.
The test adapter does not forward CLI token counts to Kugg.

## Compare how skills challenge a claim

Choose a trusted baseline with the earlier skills. These examples compare against the revision before the counterexample and handoff changes.

```sh
python3 -I -B tools/test-challenges.py
python3 -B tools/stability/challenges.py --base 140b500
python3 -B tools/stability/challenges.py --base 140b500 --blind
```

Without `--live` the comparison only prepares prompts. Adding `--live` to the ordinary comparison starts four ephemeral Codex CLI processes. The blind comparison starts two. Each has a 150-second timeout. The account and local read precautions below apply. Only run with authorization. Use `--model MODEL` with the same available model ID for repeatable comparisons. With no override the CLI chooses and the actual model may be unknown. Vary `--limit` from 2 to 97 to change the capacity examples.

Both versions receive the same synthetic observations in disposable repositories. The comparison loads earlier skill bodies from Git and the candidate from disk, including relevant standalone review and build instructions. It groups decisions in one prompt per side per set, reversing order for the second set. These decision exercises omit the full installed board context, file delivery and implementation work. The [factory evaluations](../Kugg.Evaluation/README.md) exercise rendered assignments and recorded public probes.

- **Guided decisions.** Check all ten roles on twelve cases. Ten checks score the leading decision with a short explanation. The other two check numeric predictions against correct and faulty results. Inspect each explanation, particularly whether the builder preserves both requests, protects the rename and starts the bug fix with a failing test.
- **Blind diagnosis.** Each case supplies observations and one confident diagnosis. The program compares the proposed input against two implementations that fit those observations. The competing implementation stays outside the prompt. A point means the input separates them. A different valid alternative may also exist. Separately check whether the answer names an alternative consistent with every observation, gives distinct predictions and says what would refute the claim. An input can score by chance. A correct contract value alone is not an alternative cause.

Read `events.jsonl` in the printed directory under `artifacts/stability`. It includes prompts, hashes, answers, reported usage and grades. Missing completion means inconclusive. The exit code indicates whether the candidate passed the automated cases. Compare each pair, including regressions and ties. Neither a tie nor a single better explanation establishes general improvement. Repeat with unseen examples and the same model before drawing broader conclusions.

## Optional model check

```sh
python3 -B tools/stability/run.py --rounds 1 --live
```

After the local checks, this launches **one** ephemeral read-only Codex CLI process for six synthetic decisions, irrespective of the number of rounds. It leaves the model unspecified, ignores user configuration and uses the CLI's own selection. Requires a signed-in Codex CLI. A launch may use multiple model requests and account quota. There is no monetary cap. Use a dedicated test host if local reads are sensitive.

The model receives the shipped triage and conflict instructions, the outcome menu from the installed dispatcher prompt and synthetic card and Git evidence. It must ask about an unclear request and competing refund policies, classify REST and MCP as tasks, direct a screen change to UX and identify a regression as a bug. Inspect the returned wording as well as the automated checks. The model decides in a simulation. The scripted local adapter performs the Git operations. No hosted PR, paid end-to-end agent run or live provider permission check is implied.

## Evidence and release decisions

The printed directory under `artifacts/stability/` holds an append-only event log, build output, per-seed server logs, the route menu and a traceback on failure. Keep the failing run when diagnosing it. Only a final `passed` event with exit code zero counts. Missing evidence is inconclusive. Use a fresh run after a fix and keep earlier failures in the investigation. Do not claim a live result when the event says `not run`.

For a release decision also inspect the normal solution checks. The [existing verification guide](../../docs/development.md#run-the-tests) covers the standard UI suite, worker reassignment, storage outages, lost reports and custom workflows. The [manual evaluations](../Kugg.Evaluation/README.md) cover injected defects and acceptance decisions. These checks complement one another.
