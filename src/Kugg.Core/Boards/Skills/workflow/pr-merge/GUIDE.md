# Has the approved change actually merged?

Merge completes the approved change at its destination and records the revision that proves completion. The PR link lets the owner verify what happened. The selected runner controls reasoning settings.

## What it uses

The approved source revision, target branch and recorded PR reference, or the target checkout for a repository that has no remote.

## How it works

```text
Missing or stale approval, checks or reviews → BLOCKED
Already merged → verify the approved source and destination before reporting success
Confirmed Git conflict on these revisions → CONFLICT if offered, else BLOCKED
New merge with missing or changed target ID → REVIEW_REQUIRED if offered, else BLOCKED
Current evidence → verify source and target again before merging
├─ Hosted PR → verify revision, reviews and checks
│              ├─ New review work on this head → REVIEW_REQUIRED if offered, else BLOCKED
│              ├─ Only blocker is a verified clean branch behind a strict target → UPDATE_REQUIRED if offered, else BLOCKED
│              ├─ Cannot make the merge conditional on the approved source → BLOCKED
│              ├─ Provider confirms completion → MERGED
│              └─ Queued, blocked or unconfirmed → BLOCKED
└─ Local-only repository → verify target and merge
                           ├─ Approved commit included → MERGED
                           └─ Cannot complete → BLOCKED
```

## Example

If another card lands after approval, request a new decision against the new target before merging. On a retry, check whether this card already merged before treating a changed target as another job's work.

If both approved revisions still match but the PR must include the target, verify a clean preview, permission to update and successful source checks. Report both IDs and the PR without updating it. Require new checks and approval after the update. A failed check or unknown policy is a blocker.

On a hosted project, approving a PR or enabling auto-complete is still short of a completed merge. The owner can follow the reported PR URL. A new objection on the approved revision requires review again. A push between approval and completion must fail the provider's expected-head condition.

## Technical detail

A confirmed hosted merge records the full provider commit ID on a `Merge commit: <full commit ID>` line immediately before the PR milestones. This lets a later evaluation identify the delivered revision. An unknown ID stays unknown.

Hosted merge reads the live source and target immediately before it submits, and stops when either differs from the approval. It uses an expected target, a strict up-to-date rule or a merge queue when the repository has one. Without such protection, another change can still land in the seconds between the check and the merge. The report then names the untested combination. Turn on the up-to-date rule at the host if that must never happen. Completion must be confirmed by the provider. The skill needs no personal checkout. The board can request an automatic update on the starter’s personal runner after the card ends. Check the card events for the separate sync result. Losing a remote after publication blocks local fallback. Local-only delivery verifies the branch tip, target and clean checkout, merges the immutable approved commit and verifies the result. Retries check whether the PR already merged.

Report the actual hosted completion time where available. A prior human review takes precedence even if the final merge was automatic. Missing review history leaves the mode unknown. Use the canonical hosted PR URL. Local runs emit no PR metrics.
