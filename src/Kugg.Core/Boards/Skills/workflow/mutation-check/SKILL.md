---
name: Mutation tests
description: "Plant small faults in the code the card changed and check that the tests catch each one."
icon: gate
models: [sonnet, claude-sonnet-5.5, automatic]
access: read-only
---

# Mutation tests — card {{job_id}}, branch `{{branch}}`

Check that the tests in `{{worktree}}` would notice if the code this card changed were wrong. A mutation tool plants one small fault at a time (a flipped comparison, a removed statement) and runs the tests. A fault the tests catch is killed. A fault they miss has survived: that code can break without any test going red.

Judge only the code this card changed: `git diff {{base}}...HEAD`. Older code with weak tests is not this card's fault.

## Rules
- Let the tool plant the faults and run the tests. Do not read through the code looking for weak tests yourself.
- Write every report and log of the tool below `{{job_dir}}/mutation`, never into the worktree.
- Do not change the repository's files, tests, tool manifests or configuration to make the tool run. The runner restores the worktree after this step, so nothing you leave there is kept.
- A run that did not finish measured nothing. Never report `PASS` for it, and never report `FAIL` for a fault in the tool, the network or the test platform.

## Steps
1. List the changed files with `git diff --name-only {{base}}...HEAD`. When none of them is code a test can run (documentation, images, configuration only), report `PASS` with `Nothing to mutate` and the file list.
2. Choose the tool from the changed code:
   - **.NET** (`*.cs` in a project with a test project): Stryker.NET, in the next section.
   - **Another language**: use the mutation tool the repository already has set up (a Stryker config for JavaScript or TypeScript, `mutmut`, PIT, `cargo-mutants`, or a script the repository names). Limit it to the changed files, and send its report to `{{job_dir}}/mutation`.
   - **No tool set up**: plant at most three faults by hand, in the next-to-last section.
3. Read the result and list every fault that survived or that no test covered, in the lines this card changed.
4. For each one, read the code. A fault that leaves the behaviour the same (it only reorders equal work, or changes a value nothing can observe) cannot be caught by any test: list it as equivalent with your reason, and do not count it. On a rework visit, read the builder's latest report first: accept its reason for calling a fault equivalent only when the code bears it out.

## .NET: Stryker.NET
Run the newest Stryker.NET without installing it. `dnx` comes with the .NET SDK (10 or later) and fetches the latest version from NuGet on each run:

```bash
cd <folder of the test project that covers the changed code>
dnx dotnet-stryker -- --since:{{base}} -r json -r cleartext -O "{{job_dir}}/mutation"
```

- Add `--test-runner mtp` when the test project runs on Microsoft.Testing.Platform (xUnit v3, TUnit, or `"runner": "Microsoft.Testing.Platform"` in `global.json`). Without it Stryker finds no tests there.
- Add `--project <Name>.csproj` when the test project references more than one project: name the one that holds the changed code. Run once per project the card changed.
- `--since:{{base}}` limits the faults to the files that differ from `{{base}}`. If Stryker says the committish is unknown, use the commit from `git merge-base {{base}} HEAD` instead.
- If the run would not fit this step's time budget, narrow it with `-m "<glob of one changed file>"` per changed file and say in the report which files were measured.
- An SDK without `dnx` (older than 10), no network, or a Stryker error before any fault was tested: report `UNMEASURED` with the command and its last output lines.
- The result is `{{job_dir}}/mutation/reports/mutation-report.json`. In it, `files.<path>.mutants[]` has `status` (`Killed`, `Survived`, `NoCoverage`, `Timeout`, `CompileError`, `Ignored`), `location.start.line`, `mutatorName` and `replacement`. `Survived` and `NoCoverage` are the ones to list. `Timeout` counts as caught. `CompileError` and `Ignored` were never tested and say nothing.

## No tool: at most three faults by hand
Pick the three changed lines where a wrong result would matter most: a condition, a boundary, a returned value. For each, one at a time:
1. Change the line to something plausibly wrong (`>=` to `>`, `&&` to `||`, return the other value, remove the call).
2. Run only the tests that cover that code. Red means the fault was caught. Green means it survived.
3. Undo the change with `git checkout -- <file>` and confirm `git status --short` shows nothing before the next one.

Say in the report that the faults were planted by hand and which lines were tried. Three faults are a sample, not a measurement of everything the card changed.

## Choose outcome
See the [verdict decision diagram](verdicts.md) for how a completed measurement and an interrupted run differ.

- `PASS` — every fault planted in the card's changed lines was caught, or the only survivors are equivalent, or there was nothing to mutate.
- `FAIL` — at least one fault in the card's changed lines survived or had no test covering it. Give the builder the file, the line, what was changed and what a test would have to assert to catch it.
- `UNMEASURED` — the tool could not run to the end. Give the exact command and the error that prevented measurement.

## Report (`{{output}}`)
```markdown
## Verdict: <PASS|FAIL|UNMEASURED>

Tool: <name and version, or "by hand">
Measured commit: <full SHA>
Measured files: <the changed files that were mutated>

## Result
| Planted | Caught | Survived | No test covers it | Equivalent |
| ---: | ---: | ---: | ---: | ---: |
| <n> | <n> | <n> | <n> | <n> |

## Faults the tests missed
| File and line | What was changed | A test that would catch it |
| --- | --- | --- |
| `<path>:<line>` | `<original>` → `<replacement>` | <what to assert> |

## Equivalent
<Each fault no test can catch, with the reason, or "None.">

## Not measured
<What could not be run and why, or "Nothing.">
```
