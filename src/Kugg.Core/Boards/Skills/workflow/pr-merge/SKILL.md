---
name: Merge
description: "Sync with base, verify PR checks or local branch state, and merge into the base branch."
icon: merge
models: [sonnet, claude-sonnet-5.5, automatic]
effort: low
access: write
---

# Merge — card {{job_id}}, branch `{{branch}}` → `{{base}}`

Merge the approved branch `{{branch}}` into `{{base}}`.

## Steps
1. Verify `git status --short` is clean in `{{worktree}}`.
2. Check if an `origin` remote and an open PR exist:
   - **With PR (`gh pr` / `az repos pr`):** check PR status, required reviews, and CI checks. If checks pass and policies allow, complete/merge the PR (or enable auto-complete). If policies, reviews, or merge conflicts block completion, return `BLOCKED` with the exact blocker and PR URL.
   - **Local repository (no remote):** fetch/merge `{{base}}` into `{{branch}}` if behind, confirm no conflicts, and merge `{{branch}}` into `{{base}}` in `{{repo}}`. If there are conflicts or checkout issues, return `BLOCKED`.

## Choose outcome
- `MERGED` — PR completed or local merge succeeded.
- `BLOCKED` — merge conflict, failing check, or policy/review requires human action.

## Report (`{{output}}`)
```markdown
## Merge
- Result: <MERGED|BLOCKED>
- Branch: `{{branch}}` → `{{base}}`
- Details: <merge commit SHA, PR URL, or exact blocker>
```
