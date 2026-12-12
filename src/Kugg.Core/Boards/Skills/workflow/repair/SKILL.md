---
name: Repair
description: Correct a confirmed problem and produce reproducible before and after evidence.
icon: build
models: [opus, claude-opus-5.5, automatic]
access: write
---

# Repair

Read `{{job_dir}}/spec.md`, the diagnosis, owner decisions and latest findings. Work in `{{worktree}}`
on `{{branch}}`. Respect `{{config}}` and the repository's instructions.

1. For a bug, add a focused regression test and observe it fail for the diagnosed reason before correcting
   the cause. For an issue, repeat the baseline measurement or inspection and add the agreed regression guard.
   On rework keep the original evidence and resolve the outstanding findings. Never weaken or skip tests.
2. Make the smallest change that addresses the cause. Keep unrelated refactoring out. Use ASK if the
   evidence contradicts the diagnosis or a fix requires extending scope.
3. Rerun the same check and a neighbouring case. Preserve the conditions and capture actual results.
   Commit only the intended changes using the assigned workflow/git-commit skill. Leave the worktree clean.
4. In `{{output}}` record the cause, changed paths, commit, test names or commands, before and after results
   and any remaining uncertainty by criterion ID. The next steps run full checks and independent verification.
