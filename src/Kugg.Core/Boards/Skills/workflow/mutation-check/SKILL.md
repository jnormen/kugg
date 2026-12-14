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
1. Pin HEAD and the tested revision. Identify the changed decisions most likely to cause the reported risk, including boundary values, retries and denied operations. State the risk, intended scope and excluded paths. If no executable decision can be mutated, return `UNMEASURED` with that reason.
2. Run the repository's configured mutation tool and tests only on an isolated target, using the same tested commit. Use its pinned version and changed-file or line filters. For example, use the project's Stryker command for .NET, PIT for Java or mutmut for Python. Set an explicit time budget within the assignment. Never fetch the latest tool, alter the checkout by hand or target a deployed environment.
3. Confirm the baseline tests pass first. Read the actual machine report. Match each mutant to changed lines. Distinguish killed, survived, uncovered, equivalent, ignored, compilation errors and timeouts. Never count ignored or inconclusive results as kills. For equivalent survivors, explain why the observable behaviour is unchanged and check any builder explanation against the code.
4. Verify HEAD again. An absent tool, interrupted run, mismatched revision, empty sample or incomplete risk scope is `UNMEASURED`. Retain any observed failures even on incomplete runs. Report the exact missing evidence, command if attempted and the remedy.

## Choose outcome
See the [verdict decision diagram](verdicts.md) for how a completed measurement and an interrupted run differ.

- `PASS` — every fault planted in the card's changed lines was caught, or the only survivors are equivalent. Require a completed, nonempty measurement covering the selected risk.
- `FAIL` — a completed run found a non-equivalent survivor or uncovered fault in the changed lines. Give the builder the file, the line, what was changed and what a test would have to assert to catch it.
- `UNMEASURED` — no trustworthy complete measurement. Give the cause and any partial findings.

## Report (`{{output}}`)
```markdown
## Verdict: <PASS|FAIL|UNMEASURED>

Risk and scope: <decision, budget, exclusions>
Tool: <version, command, report path or reason unavailable>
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
