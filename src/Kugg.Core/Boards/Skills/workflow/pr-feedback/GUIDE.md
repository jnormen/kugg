# What did the reviewers decide?

Read one complete snapshot of the same GitHub or Azure Repos pull request. The report is read-only and contains the review decision or a list of concrete corrections.

## What it uses

The original request, publication and response history, trusted reviewer rules, provider identities, current source and target, review threads and commit or iteration evidence.

## How it works

```text
Confirm repository, open PR, full commit and trusted reviewers
├─ Identity mismatch, incomplete access or ambiguous blocker → ASK
├─ New authorized correction → CHANGES with request IDs and checks
├─ Fresh independent approval and no outstanding blockers → REVIEWED
└─ Undecided or already addressed → WAITING and finish this visit
```

## Example

A required reviewer asks for a failed-save case. The report describes the failure and which assertion would catch it. Replaying the same comment after a verified fix leaves the review pending. A fresh request about the fix is a separate item. An ordinary question does not trigger rework.

## Technical detail

The snapshot helper passes GitHub tokens and GitHub CLI settings only to `gh`. It uses the signed-in Azure CLI profile for `az`. After an update, review the new script and replace the operator copy before enabling scheduled observations again.

Review the complete provider history. Ignore dismissed, obsolete, resolved, self-authored and duplicate requests. A detached fix request must name the current commit. An Azure vote needs proof it applies to the latest iteration. Ask the owner for a specific missing prerequisite or scope decision. The report includes the PR, revision, authors, decisions, outstanding blockers, links and verification criteria. The board controls any subsequent check.

Report confirmed review requirements, actionable changes and any verified closure without merge. Unknown dates remain missing. Use the canonical hosted PR URL. Local runs emit no PR metrics.

Follow the [provider checks](provider.md) for a full read. With runner opt-in, take a digest with the bundled `review_snapshot.py` before inspection. Only a pending review can carry that observation. On an unchanged scheduled revisit the approved runner copy may repeat the same wait up to three times. Any change, incomplete response, missing capability or periodic full check returns to agent inspection. No observed digest approves work or substitutes for the provider's final policy checks.
