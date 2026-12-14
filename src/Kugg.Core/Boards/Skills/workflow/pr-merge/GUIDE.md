# Has the approved change actually merged?

Merge completes the approved change at its destination and records the revision that proves completion. The PR link lets the owner verify what happened.

## What it uses

The approved source revision, target branch and recorded PR reference, or the target checkout for a repository that has no remote.

## How it works

```text
Where is the change delivered?
├─ Hosted PR → verify revision, reviews and checks
│              ├─ Provider confirms completion → MERGED
│              └─ Queued, blocked or unconfirmed → BLOCKED
└─ Local-only repository → verify target and merge
                           ├─ Approved commit included → MERGED
                           └─ Cannot complete → BLOCKED
```

## Example

On a hosted project, approving a PR or enabling auto-complete is still short of a completed merge. The owner can follow the reported PR URL. Their laptop can remain on an older revision.

## Technical detail

Hosted merge completes at the provider. The skill needs no personal checkout. The board can request an automatic update on the starter’s personal runner after the card ends. Check the card events for the separate sync result. Local-only delivery verifies the target branch, clean checkout and resulting commit. Retries check whether the PR already merged.
