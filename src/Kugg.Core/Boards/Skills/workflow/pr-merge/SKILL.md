---
name: Merge
description: "Complete the approved merge at its destination and report the resulting commit."
icon: merge
models: [sonnet, claude-sonnet-5.5, automatic]
effort: low
access: write
---

# Merge — card {{job_id}}, branch `{{branch}}` → `{{base}}`

Merge the approved branch `{{branch}}` into `{{base}}`.

## Hosted pull request

Identify the PR by its recorded URL or ID. Verify the repository, target branch and approved source revision using the hosting provider. Check for an already completed PR before retrying. For an open PR, check required reviews and CI and complete it when policies allow. Report `MERGED` once the provider confirms completion into `{{base}}`, with the PR URL and resulting commit. Report `BLOCKED` with the reason for a missing PR, queued auto-completion or an unconfirmed merge.

## Repository with no remote

For a card delivering to a local Git repository, verify the approved source and merge it into the target in `{{repo_root}}` using the repository's merge policy. Require the target checkout to be clean, on `{{base}}` and outside an ongoing Git operation. Verify that the resulting base contains the approved commit. Report `BLOCKED` when the local merge cannot complete.

## Choose outcome
- `MERGED` — PR completed or local merge succeeded.
- `BLOCKED` — merge conflict, failing check, or policy/review requires human action.

## Report (`{{output}}`)
```markdown
## Merge
- Result: <MERGED|BLOCKED>
- Branch: `{{branch}}` → `{{base}}`
- Details: <merge commit SHA and PR URL when available, or exact blocker>
```
