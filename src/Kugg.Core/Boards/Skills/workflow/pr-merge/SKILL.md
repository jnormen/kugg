---
name: Merge
description: "Complete the approved merge at its destination and report the resulting commit."
icon: merge
access: write
---

# Merge — card {{job_id}}, branch `{{branch}}` → `{{base}}`

Merge the approved branch `{{branch}}` into `{{base}}`.

When `KUGG_REPOSITORIES` lists several repositories, the job has one PR in each repository it changed. Repositories cannot be merged as one. Verify every PR by the rules below first and merge none if any is not ready. Then merge in the order their descriptions state. If a later merge fails, report exactly which are merged and which are open.

Read the latest explicit approval and its evidence. Require its full commit ID, matching required test and review revisions and no later invalidating findings. Recheck the actual source immediately before writing. If approval or mandatory evidence is missing or stale, return BLOCKED with the mismatch. Never approve a different commit on retry.

On retry first verify whether the exact source already merged into the intended target. For an open change, verify the live branch pair. If Git confirms a content conflict between these exact commits (for example via `git merge-tree --write-tree`), report CONFLICT if offered, otherwise BLOCKED. Include both IDs and paths. Never attempt a conflicting merge in the target checkout. Unknown status or a failed command alone proves no conflict.

Before any new merge, compare the live target commit to the target ID recorded in the approval. If missing or changed, request fresh approval via `REVIEW_REQUIRED` when offered, otherwise return `BLOCKED`. Preserve the exact approved source. Respect required provider queues and up-to-date branch policies. A clean textual merge alone cannot validate a new combination.

## Hosted pull request

Identify the PR by its recorded URL or ID. Verify the repository, target branch and approved source revision using the hosting provider. Check for an already completed PR before retrying. For an open PR, check for new change requests, unresolved blocking threads, outdated decisions or newly required review before trying to merge. When present return `REVIEW_REQUIRED` if offered, otherwise `BLOCKED`. Check required reviews and CI. When the approval records an owner decision for this commit and the provider requires no review, that decision is the human approval. Do not ask for another.

If the only blocker is a verified up-to-date requirement on a clean but behind PR, return UPDATE_REQUIRED when offered, otherwise BLOCKED. Require the exact approved pair, a clean Git preview, successful required checks on the source and confirmed permission to update the PR branch. A local trial merge cannot satisfy this policy. Include both full IDs and the PR URL. Leave the branch untouched. Never infer this condition from a failed merge or unknown status.

Read the live source and target commits once more immediately before submission. Merge only when both still equal the approved pair, required checks pass and no review work is open. Use the protection the repository has against an untested target change, such as an expected target, a strict up-to-date rule or a merge queue. A repository without such protection is no reason to stop or to ask. Complete the PR when policies allow using a provider operation conditional on the approved head SHA. If that condition cannot be enforced, return BLOCKED. Afterwards compare the target the merge landed on with the approved target. If another change came in between, still report `MERGED` and name both commits, since that combination was never tested. Report `MERGED` once the provider confirms completion into `{{base}}`, with the PR URL and resulting commit. Report `BLOCKED` with the reason for a missing PR, queued auto-completion or an unconfirmed merge.

## Repository with no remote

If earlier reports identify a hosted PR, a missing remote is a blocker. For a card delivering to a local Git repository, verify the approved source and merge it into the target in `{{repo_root}}` using the repository's merge policy. Merge the immutable approved commit ID after checking the branch tip. Require the target checkout to be clean, on `{{base}}` and outside an ongoing Git operation. Verify that the resulting base contains the approved commit. Report `BLOCKED` when the local merge cannot complete.

## Choose outcome
- `MERGED` — PR completed or local merge succeeded.
- `REVIEW_REQUIRED` — a matching open PR has new review work or the target needs fresh approval. Re-read state after a rejected merge before classifying it.
- `CONFLICT` — verified Git conflict on this source and target.
- `UPDATE_REQUIRED` — verified clean branch behind a strict target as the only blocker.
- `BLOCKED` — failing check, unconfirmed completion or policy requires human action.

## Report (`{{output}}`)
```markdown
## Merge
- Result: <MERGED|CONFLICT|UPDATE_REQUIRED|REVIEW_REQUIRED|BLOCKED>
- Branch: `{{branch}}` → `{{base}}`
- Details: <merge commit SHA and PR URL when available, or exact blocker>
```

## Reported milestones

For a confirmed hosted merge, record exactly one line `Merge commit: <full commit ID>` immediately before the milestones. Verify the actual merge commit with the provider. Omit the line when unknown. Never substitute a branch tip.

For a confirmed hosted merge, including on retry, append `Milestone: pr.merged <url> <merged>`. For a verified closure without merge use `Milestone: pr.closed <url> <closed>`. Use the provider's actual completion time in UTC ISO 8601 ending in Z or `?` if unavailable. Never use a local commit time or a queued merge. Append `Milestone: pr.human <url> ?` if human PR review was ever required or confirmed. Append `Milestone: pr.automatic <url> ?` only after a confirmed merge when approval evidence and provider history prove no human review was required or used throughout. Otherwise omit the mode.

{{part:milestones}}
