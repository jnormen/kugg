# Has the approved change actually merged?

Merge completes the approved change at its destination and records the revision that proves completion. The PR link lets the owner verify what happened.

## What it uses

The approved source revision, target branch and recorded PR reference, or the target checkout for a repository that has no remote.

## How it works

```text
Missing or stale approval, checks or reviews → BLOCKED
Current evidence → verify source again before merging
├─ Hosted PR → verify revision, reviews and checks
│              ├─ New review work on this head → REVIEW_REQUIRED if offered, else BLOCKED
│              ├─ Cannot condition merge on approved SHA → BLOCKED
│              ├─ Provider confirms completion → MERGED
│              └─ Queued, blocked or unconfirmed → BLOCKED
└─ Local-only repository → verify target and merge
                           ├─ Approved commit included → MERGED
                           └─ Cannot complete → BLOCKED
```

## Example

On a hosted project, approving a PR or enabling auto-complete is still short of a completed merge. The owner can follow the reported PR URL. A new objection on the approved revision requires review again. A push between approval and completion must fail the provider's expected-head condition.

## Technical detail

Hosted merge completes at the provider. The skill needs no personal checkout. The board can request an automatic update on the starter’s personal runner after the card ends. Check the card events for the separate sync result. Losing a remote after publication blocks local fallback. Local-only delivery verifies the branch tip, target and clean checkout, merges the immutable approved commit and verifies the result. Retries check whether the PR already merged.

Report the actual hosted completion time where available. A prior human review takes precedence even if the final merge was automatic. Missing review history leaves the mode unknown. Use the canonical hosted PR URL. Local runs emit no PR metrics.
