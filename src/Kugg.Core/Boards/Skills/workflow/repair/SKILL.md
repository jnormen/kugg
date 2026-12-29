---
name: Repair
description: Correct a confirmed problem and produce reproducible before and after evidence.
icon: build
access: write
---

# Repair

Read `{{job_dir}}/spec.md`, the diagnosis, owner decisions and latest findings. Work in `{{worktree}}`
on `{{branch}}`. Respect `{{config}}` and project rules. Use the assigned project-stack guide for affected roots and consumers, or inspect CI and manifests directly.

{{part:project-rules}}

{{part:worktree}}

1. For a bug, reproduce the diagnosed failure before editing. Reuse a failing regression test or add one if
   coverage is missing. For an issue, repeat the baseline measurement or inspection and add the agreed regression guard.
   Classify new tests in the runner's full Regression suite. Check any additional Smoke (fast critical path)
   or Health (bounded read-only probe) selection locally. Reproduce writes only with isolated test data.
   On rework read all reports from the visit requesting corrections. Preserve the original evidence,
   resolve each open request and cite its reference or visit, member and location. Never weaken or skip tests.
   {{part:test-agreement}}
   Save the regression test in the repository. A script in the job folder never replaces it.
2. Derive expectations from the contract and make the smallest fix. {{part:regression}}
   ASK about conflicting evidence, unclear expectations or wider scope.
3. {{part:corrections}}
   After the unchanged test passes, simplify, build the affected projects and rerun the required tests.
4. {{part:comments}}
   Rerun the same check and a neighbouring case. Preserve the conditions and capture actual results.
   Commit only the intended changes using the assigned workflow/git-commit skill. Leave the worktree clean.
5. In `{{output}}` link each request to its verification and record the cause, changed paths, commit, test names, suite selectors, actual target, before and after results
   and any remaining uncertainty by criterion ID. For test corrections cite the independent source and both controls.

## Signals

Check that the repaired failure would now be visible to an operator, and apply these rules to the code you change. Do not add a missing foundation here. Report it instead.

{{part:observability-rules}}
