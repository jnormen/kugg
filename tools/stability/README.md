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

For a release decision also inspect the normal solution checks. The [existing verification guide](../../README.md#run-the-tests) covers the standard UI suite, worker reassignment, storage outages, lost reports and custom workflows. The [manual evaluations](../Kugg.Evaluation/README.md) cover injected defects and acceptance decisions. These checks complement one another.
