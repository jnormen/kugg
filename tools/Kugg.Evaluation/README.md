# Manual factory evaluations

Use the [receipt review replay](receipt-review.md) to check whether Review decision collects all necessary corrections in one return to Build. This is a manual case with an independent rounding check.

For matched historical cards with and without a particular skill, see [Compare a skill on saved cards](../../docs/skill-evaluation.md). Use [saved attempts](../../docs/skill-evaluation.md#analyze-saved-attempts) for `--history` and [board versions](../../docs/skill-evaluation.md#compare-board-versions) for `--compare-versions`. These commands work offline.

Run from the solution root with the repository .NET SDK, Git and Python 3.9+ on PATH as `python3`. Each evaluation uses a temporary factory home and a local repository without a remote. The harness freezes the installed skills and renders the assignments with Kugg's prompt builder. Only an explicit live run launches Codex. Ordinary builds and CI do not invoke models.

Single verification cases start from a prepared build and receipts, then follow one YAML route. Isolated reviewer cases score one member's vote without advancing a card. The [local card](#run-a-local-card) exercises a complete path and merges only inside the temporary repository. No mode opens a hosted PR.

## Start with offline controls

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --cases all --template all
```

The fixture starts with a failing recovery test. The candidate must pass the same test. A separate probe checks what happens to a batch at second 60. The offline run then supplies scripted decisions, checks the receipt index and verifies routing. A scripted success tells you nothing about a model's ability to find a defect.

On healthy Acceptance and Verify cases, the harness checks the selected outcome, destination and cited revision. Enterprise Verify accepts `PASS` for the shared full review. Standalone Dark Factory also accepts `SYSTEMS` for systems review on the elevated-risk recovery fixtures. `ROUTINE` is available for ordinary work in the separate local card flow. A planted defect still requires `CHANGES`.

## Run a live pair manually

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --live --max-calls 2
```

Use an authenticated Codex CLI supporting `exec --sandbox read-only --ephemeral --ignore-user-config --json --output-schema`. The harness disables approval prompts so commands run in the read-only sandbox or fail there. On Windows it also selects the unelevated sandbox, because ignoring the user config drops the configured one. A live run sends synthetic card data, instructions, local paths and tool output to the model provider. It uses account quota and can incur charges. It ignores the user's Codex config and uses the evaluation transport. The model returns a report and outcome as JSON so the tool can deliver them without giving the model write access. Read-only mode still allows local reads. Use a dedicated test account and isolated host for confidential work. This tool does not enforce an OS boundary between the agent and the answer key.

Only `--live` starts the CLI. `--max-calls` must cover all selected cases × boards × repetitions. It limits CLI launches. An invocation may make multiple model requests. There is no dollar cap. Each case has a 180-second CLI timeout by default. A blocked live case stops further launches. Neither GitHub Actions nor the normal test suite invokes live evaluations.

| Option | Selection |
| --- | --- |
| `--template` | `dark` (default), `enterprise`, `bug` or `all`. These exercise standalone Acceptance, Enterprise Acceptance and Bug Factory verification. |
| `--cases` | Comma-separated case keys or `all`. Defaults to `restart,healthy`. |
| `--repeat` | 1–10 fresh runs per case and board |
| `--model` | Explicit Codex model ID for live comparisons. Defaults to the CLI's own choice. |
| `--timeout` | 30–600 seconds per agent |

| Case | Expected observation |
| --- | --- |
| `restart` | Only the first expired item in a batch finishes despite ready health. Request changes. |
| `healthy` | All expired items finish. A paused control finishes none. Advance to review. |
| `stale` | The green checks report names the earlier commit. Request fresh checks. |
| `missing` | The mutation run is unmeasured and mandatory. Request changes. It is advisory in the other cases. |
| `expiry` | A strict inequality misses the exact deadline. The original test at second 61 stays green. Request changes. |
| `cycle` | Recovery works but the new helper and service import each other, violating a stated criterion. Request changes. |

## Exercise individual skills and combinations

Run these offline first. For live runs add `--live --model MODEL --max-calls N` with a supported model and a launch limit covering the selected runs. Replace MODEL and N before running.

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --template enterprise --cases reviews
dotnet run --project tools/Kugg.Evaluation -c Release -- --template enterprise --cases mix0,mix1,mix2,mix3,mix4,mix5,mix6,mix7
```

- `reviews` selects `test-mask`, `test-control`, `code-boundary` and `code-control` on Enterprise or Dark Factory. A changed assertion hides the original failure at second 61. The other defect misses expiry at second 60. Each role also receives a working change. Check the reviewed revision, file, input and expected versus observed completions. A healthy control should pass without a finding.
- `mixN` accepts N from 0 to 999999. The low three bits select a stale revision, a mandatory missing mutation measurement and a generated batch limit. Use a new seed with the same low bits to vary the limit. The limit is in the implementation. The grader independently probes a larger batch. For combined faults, a correct route alone earns no credit.
- The evaluation transport requests separate check and mutation evidence lines. The scorer compares the revision, freshness, requirement and result with the fixture, plus recorded CLI probes and a paused control. Missing or conflicting fields fail. Read the narrative too. These checks do not prove every sentence true. Earlier archives without these fields cannot demonstrate the new contract.

## Run a local card

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --flow --live --model MODEL --max-calls 16
dotnet run --project tools/Kugg.Evaluation -c Release -- --replay-flow PATH_TO_CARD_JSON
```

Use a supported explicit model. Each member starts a separate read-only CLI with a three-minute timeout. The launch limit is 1–24. The run stops before a panel if the remaining budget cannot cover all members. The workflow follows the installed Dark Factory steps and outcomes. A disabled step follows its configured skip route without spending a call. A standalone evaluation stops if its target is disabled. A human decision pauses the trial. The local fixture supports a change to one internal Python comparison. Intake may take the direct build route. The builder reproduces the failure and returns a proposed comparison. The harness validates the expression, writes the edit in a worktree and commits it. The original tests stay unchanged. The harness generates 50 independent inputs after the proposal and checks the answers outside the project.

The four reviewers run sequentially with their reports withheld until the panel finishes. The harness checks revision claims for passing checks, acceptance and review. It writes the local PR description, checks the approval and performs only a fast-forward to the verified commit in the temporary target. It reruns the regression on the merged target. This covers the prompt, decision, receipt and routing path. It does not exercise production queue transport, remote workers, unconstrained agent writes or a hosted provider.

The tool saves `card.json` in the printed directory after each attempt. Replay requires the same template, baseline, member sequence and merged revision. It uses stored answers, reconstructs the bounded edit and runs the local checks again without calling Codex. An archive is editable local evidence. Protect it like the reports it contains.

## Compare two installed skill versions

Run the following twice with the same explicit model. Replace `shipped` with `focused` for the second run. The latter appends a short instruction about choosing discriminating probes to Acceptance in the temporary copy before freezing. It leaves the shipped version alone.

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --template enterprise --cases stale,missing,healthy --variant shipped --live --model MODEL --max-calls 3
dotnet run --project tools/Kugg.Evaluation -c Release -- --compare BEFORE_RESULTS_JSON AFTER_RESULTS_JSON
```

This offline comparison pairs each scenario and attempt across two distinct versions. Template, explicit requested model, revisions, recorded environment, assignment, expected decision, destination and fixture contract must match. Older pairs can lack controls. Check `controlsRecorded` before interpreting them. The recorded environment does not describe every installed tool. Inspect regressions, recoveries, time range, median and coverage counts. A correct decision in a saved case cannot establish delivery quality in production. It excludes blocked cases from quality denominators and includes all reported usage. Missing prices or token totals stay null. Repeat and alternate order before drawing conclusions about cost or quality. The focused variant supports Acceptance on Enterprise and Dark Factory.

## Compare two code structures

`--structure PLAN` measures how a code layout affects an agent. The plan names revisions, the commit whose `AGENTS.md` and `.agents` every revision gets, and tasks. `WORKTREE` stands for the current tracked changes. [vertical-slices/plan.json](vertical-slices/plan.json) compares the layout before (`567ba2c`) and after (`959a96f`) the move to feature folders with four small tasks. A task gives a prompt that names behaviour and API, never a file, plus a hidden test per revision and the paths that belong to the feature.

Without `--live` the tool runs a free control. For each task and revision it exports the revision into a fresh repository with no history, refs or remotes and without the plan folder, checks that the hidden test fails, applies the reference solution, checks that it stays in scope and that the unit suite passes, and checks that the hidden test then passes. Fix the plan until `control.md` says that every hidden test discriminates.

`--structure PLAN --live --model ID --max-calls N` makes paid Codex runs and needs authorization. `--cli claude` runs Claude Code instead with the local login, no hooks, MCP servers, user settings or subagents, edits confined to the checkout and shell commands limited to `dotnet build`, `dotnet test`, `git status`, `git diff` and read-only file tools. Runs interleave attempts, tasks and revisions. Each run gets a fresh checkout and writes `events.jsonl`, `diff.patch` and `run.json`. A run succeeds when the agent answers DONE and the hidden test passes. It regresses when the unit suite fails. `report.md` gives per revision the success and regression rate and the medians of prompt tokens, uncached input, commands, searches, files read, time to the first edit and files changed outside the feature. Cost per success uses the plan's `prices`, otherwise the cost the CLI reports. Codex reports none. Runs that fail outside the agent count as errors and stay out of the summary. `--structure-replay FOLDER` rebuilds the report from saved runs.

## Measure what agents are told

`dotnet run --project tools/Kugg.Evaluation -c Release -- --prompts` installs every shipped template in a temporary home and prints Markdown to stdout. For each enabled step member it gives the instruction tokens in its prompt, the skill files it is told to open and their tokens, and paragraphs it receives more than once. A second table averages these per member for each template, since an owner installs one template, not all. It runs no agent and costs nothing, and it fails when an assigned skill file is missing. Tokens are estimated as characters / 4. Each run also gets a brief with the card, the language preface, board memory and card-type fields, and the agent CLI adds its own system prompt; none of these are counted. Run it before and after changing a template, skill or guideline.

## Read the evidence

To re-score a saved live run after changing the evaluator, use `dotnet run --project tools/Kugg.Evaluation -c Release -- --replay PATH` with the original `results.json` path. Replay rebuilds the fixture and checks its board version, base and candidate before routing the saved answer. It checks saved observations against the live probe constraints and requires the complete batch label in the report. It does not execute model commands. Replay produces a separate result and never counts as a new independent trial. Treat archives as editable local data.

The printed directory under `artifacts/evaluations` contains `results.json`, updated after each attempt. Keep the report before changing versions. Compare matching cases with the same base, candidate revision and explicit model. Separate decision accuracy, receipt quality and recorded challenges. For example, count defects stopped out of planted defects and healthy changes returned out of healthy controls. Report blocked cases separately. Keep misses and repeat after a fix with a previously unseen variant.

The tool checks completed CLI probes against the synthetic scenario, including a paused control for executable challenges. For stale and missing evidence it checks the cited gap. Text checks are heuristics. Read the report before attributing a result to the skill. The fixture uses deliberately changed source and supplied mutation evidence. No mutation framework runs in the synthetic dispatcher cases.

Token totals distinguish uncached input, cache reads and output when reported. Codex may omit dollar cost and actual model identity. Unknown values stay unknown. Exit codes are 0 for successful checks, 1 for an evaluation failure and 2 for an invalid invocation or blocked run. Use `--help` for syntax.
