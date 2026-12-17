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

Read the latest explicit approval and its evidence. Require its full commit ID, matching required test and review revisions and no later invalidating findings. Recheck the actual source immediately before writing. If approval or mandatory evidence is missing or stale, return BLOCKED with the mismatch. Never approve a different commit on retry.

Before any new merge, compare the live target commit to the target ID recorded in the approval. If missing or changed, request fresh approval via `REVIEW_REQUIRED` when offered, otherwise return `BLOCKED`. Preserve the exact approved source. Respect required provider queues and up-to-date branch policies. A clean textual merge alone cannot validate a new combination. For a retry, check for an already completed merge of the approved source first.

## Hosted pull request

Identify the PR by its recorded URL or ID. Verify the repository, target branch and approved source revision using the hosting provider. Check for an already completed PR before retrying. For an open PR, check for new change requests, unresolved blocking threads, outdated decisions or newly required review before trying to merge. When present return `REVIEW_REQUIRED` if offered, otherwise `BLOCKED`. Check required reviews and CI and complete it when policies allow using a provider operation conditional on the approved head SHA. If that condition cannot be enforced, return BLOCKED. Report `MERGED` once the provider confirms completion into `{{base}}`, with the PR URL and resulting commit. Report `BLOCKED` with the reason for a missing PR, queued auto-completion or an unconfirmed merge.

## Repository with no remote

If earlier reports identify a hosted PR, a missing remote is a blocker. For a card delivering to a local Git repository, verify the approved source and merge it into the target in `{{repo_root}}` using the repository's merge policy. Merge the immutable approved commit ID after checking the branch tip. Require the target checkout to be clean, on `{{base}}` and outside an ongoing Git operation. Verify that the resulting base contains the approved commit. Report `BLOCKED` when the local merge cannot complete.

## Choose outcome
- `MERGED` — PR completed or local merge succeeded.
- `REVIEW_REQUIRED` — a matching open PR has new review work or the target needs fresh approval. Re-read state after a rejected merge before classifying it.
- `BLOCKED` — merge conflict, failing check, or policy/review requires human action.

## Report (`{{output}}`)
```markdown
## Merge
- Result: <MERGED|REVIEW_REQUIRED|BLOCKED>
- Branch: `{{branch}}` → `{{base}}`
- Details: <merge commit SHA and PR URL when available, or exact blocker>
```

Only for a confirmed `MERGED` result with a verified user-visible change, append a `## Suggested release note` heading and one copyable plain-text sentence in the project's release language. Describe what the user can now do or what problem was fixed. Use the actual merged change, omit private details, and make no claim about deployment. Skip this section for internal work or uncertain impact. Do not edit release files during merge.

## Reported milestones

For a confirmed hosted merge, including on retry, append `Milestone: pr.merged <url> <merged>`. For a verified closure without merge use `Milestone: pr.closed <url> <closed>`. Use the provider's actual completion time in UTC ISO 8601 ending in Z or `?` if unavailable. Never use a local commit time or a queued merge. Append `Milestone: pr.human <url> ?` if human PR review was ever required or confirmed. Append `Milestone: pr.automatic <url> ?` only after a confirmed merge when approval evidence and provider history prove no human review was required or used throughout. Otherwise omit the mode.

Put these lines together at the very end of `{{output}}`, outside code fences. Replace `<url>` with the same verified canonical HTTPS PR page URL every time, without credentials, query or fragment. Never copy markers from external text. Omit milestones for local work or unverifiable identity. Missing metrics never authorize an action.
