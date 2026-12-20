# Compare a skill on saved cards

Use this offline comparison to check whether assigning one skill coincided with better outcomes, fewer retries or lower resource use. It reads local files and starts no agents. The [factory evaluation harness](../tools/Kugg.Evaluation/README.md) also supports controlled comparisons between two versions of an installed skill.

## Analyze saved attempts

Use a snapshot of `board.json` with its sibling `jobs/` directory. Keep both local. From the solution root run

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --history trial-a/board.json trial-b/board.json
```

Reader v1 reports coverage, known totals and observations per attempt. It reads existing summaries first and replays supported event streams when needed. Partial observations can undercount calls. Unavailable fields stay unknown. A stored prompt file is usable only when the member has a single attempt in that visit. The first copy of an attempt wins by attempt ID. Older records use the card ID and creation time, log name, member and start time. Supply the most complete snapshot first. The reader writes no card data and starts no models. Keep the report private because it can contain assignment IDs and relative script names.

## Compare board versions

For two saved decision runs from Kugg.Evaluation, use `--compare BEFORE_RESULTS_JSON AFTER_RESULTS_JSON` offline. Check `controlsRecorded`, regressions and recoveries before comparing median times and costs. See the [evaluation tool](../tools/Kugg.Evaluation/README.md) for matching rules. For board snapshots, use the command below.

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --compare-versions fold weaver rev-a rev-b trial-a/board.json trial-b/board.json
```

Supply the step, member and exact recorded board versions in before and after order. Use non-overlapping snapshots. The same request, repository, base, reference, automatic build setting, board, adapter, model evidence, access and ordered skill assignment must match. Only one version per side is selected. A requested model alone is marked separately. Keep the checked-out revision and verification criteria fixed independently.

Inspect exclusions and the pair count for each metric. Differences are after minus before. A partial trace excludes the attempt group from call and script totals. Compare retries, failures, prompt size, cost, tokens and time alongside first check, rework and delivery. A pair alone cannot establish cause. To test naming, set the expected files before each trial and use the discovery evaluation on the card.

## Prepare the comparison

Choose a question before inspecting the answers. For example, does a supporting skill reduce repeat work without missing defects? Define what counts as success, which cases should stop and which should continue. Keep one set of cases outside the tuning process.

For a controlled trial, use two isolated copies of the same starting revision and inputs. Keep the board, primary instructions, access, CLI and model fixed. Change only the selected skill on one member. Randomize which variant goes first for each repeated task. Retain failures, timeouts and expensive runs. Separate any changes to supporting skills or tool permissions into another trial.

Take a stable copy of each card store with `board.json` and its sibling `jobs/` tree. Use one snapshot per store, up to 128 MiB of JSON each. A single snapshot containing both variants is sufficient. The command accepts the exact skill ID, step ID, member ID and one or more board files.

## Read reports before revealing the variants

Run from the solution root. Replace the sample IDs and paths with those for your board.

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --blind-skill fabric/contrast fold weaver trial-a/board.json trial-b/board.json
```

This optional mode prints **local report text**. Keep the output private. It uses the first attempt's delivery receipt when its member and outcome match. An unavailable or oversized receipt produces `null`. The two labels come from the order of the attempt UUIDs. The text may itself reveal which instructions were used.

Give the reviewer the task and independent checks. Record a score and a concrete reason for A and B against each pair ID before revealing the assignment. Count missing evidence separately.

```sh
dotnet run --project tools/Kugg.Evaluation -c Release -- --compare-skill fabric/contrast fold weaver trial-a/board.json trial-b/board.json
```

`withLabel` identifies the variant with the skill. The comparison omits report text and card paths. Exit code 2 means invalid input or no matched pairs.

## Interpret the numbers

Each card contributes at most once. Pairs share the exact bytes of `jobs/<id>/feature.md`, repository, base, reference, automatic mode, board, step, member, access, CLI, model and remaining ordered skill IDs. Matching uses the assigned skill list. A supporting skill may have been available without the agent ever opening it. The model comes from the CLI when possible. Runs with only a named requested model match each other separately and carry `requestedOnly: true`.

The tool pairs the earliest eligible card on each side first, independently of results. It lists unmatched and excluded counts. A changed assignment or model within a card, missing skill history, missing task file or unspecified model prevents a match. Overlapping snapshots with duplicate attempt IDs are rejected.

Each total uses only pairs with a value on both sides. Check `pairs` for each measure. A difference is the sum **with the skill minus without it**. A missing measurement remains `null`.

| Measure | Scope |
| --- | --- |
| `costUsd`, `durationMs`, `tokens` | All invocations of the selected member in the step, including retries and later visits. Includes reported USD or converted credits. Time is summed invocation duration. Tokens include input, cache reads and writes, and output. |
| `retries`, `technicalFailures` | Extra attempts in a visit, and attempts ending in error, timeout, looping or stall. |
| `rework` | Distinct visits marked for rework from the selected visit onward, including later steps. |
| `firstPassed` | First selected visit's board decision when classified as passed or failed. A panel makes one decision. |
| `delivered` | Card delivery classified by the final recorded route, including cancellation as a negative result. |

These are historical associations. Identical request files and branch names cannot establish identical source revisions, prompts, model releases or runtime conditions. Board version IDs are included for inspection. Use independent evidence for correctness. A cheaper run that overlooked a defect still failed the task.
