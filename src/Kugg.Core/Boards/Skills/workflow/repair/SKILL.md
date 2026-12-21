---
name: Repair
description: Correct a confirmed problem and produce reproducible before and after evidence.
icon: build
access: write
---

# Repair

Read `{{job_dir}}/spec.md`, the diagnosis, owner decisions and latest findings. Work in `{{worktree}}`
on `{{branch}}`. Respect `{{config}}` and project rules. Use the assigned project-stack guide for affected roots and consumers, or inspect CI and manifests directly.

Before editing in Git, verify the assigned card branch, working tree and starting commit. Compare with the runner's fetched target (local base for local-only work). Report a moving target for integration under the board's policy. Preserve the accepted revision and any recovery work. Never pull, rebase or reset the user's checkout. ASK on an unexpected branch or conflicting files. For earlier work outside Git, apply only agreed files to the assigned tree. Preserve originals and verify the resulting diff. Never search sibling repositories for changes to include.

1. For a bug, reproduce the diagnosed failure before editing. Reuse a failing regression test or add one if
   coverage is missing. For an issue, repeat the baseline measurement or inspection and add the agreed regression guard.
   Classify new tests in the runner's full Regression suite. Check any additional Smoke (fast critical path)
   or Health (bounded read-only probe) selection locally. Reproduce writes only with isolated test data.
   On rework read all reports from the visit requesting corrections. Preserve the original evidence,
   resolve each open request and cite its reference or visit, member and location. Never weaken or skip tests.
2. Derive the expected result from the agreed contract. For a product defect, make the smallest code fix
   and leave the failing case unchanged. Never adjust expectations, snapshots, fixtures, mocks or selection to hide a failure.
   Correct a defective test only when independent evidence proves it wrong. Isolate the minimal test correction
   from any product change and show it rejects faulty behaviour and accepts conforming behaviour.
   ASK if the expectation is unclear, evidence contradicts the diagnosis or the fix needs wider scope.
3. For structural or recurring faults compare local repair, moving ownership and removing the mechanism
   for correctness, recovery, simplicity and testability. After two unsuccessful corrections of the same
   fault across attempts or visits, stop that approach. Record the failed prediction and observation.
   Test a competing explanation before editing again. ASK if a safe repair needs a decision.
   After the unchanged test passes, simplify, build the affected projects and rerun the required tests.
4. Default to no new comments in code or tests. Keep the fix clear with descriptive names and simple conditions.
   Review your diff for redundant narration. Keep brief explanations of non-obvious constraints, required documentation
   and directives. Put the debugging history in the report.
   Rerun the same check and a neighbouring case. Preserve the conditions and capture actual results.
   Commit only the intended changes using the assigned workflow/git-commit skill. Leave the worktree clean.
5. In `{{output}}` link each request to its verification and record the cause, changed paths, commit, test names, suite selectors, actual target, before and after results
   and any remaining uncertainty by criterion ID. For test corrections cite the independent source and both controls.
