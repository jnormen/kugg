# Can this change be allowed to merge?

Approval weighs the consequences of a mistaken merge, the available evidence and how easily the change could be undone. It delivers a decision.

## What it uses

The proposed change, its size and scope, current revision and the outcomes of checks and reviews that ran.

## How it works

```text
Check the evidence on this revision
├─ Missing, stale or failed required evidence or fixable defect → CHANGES
├─ Documentation-only request changed other files → CHANGES
└─ Assess impact and reversibility
   ├─ New objection or outstanding hosted decision → FEEDBACK
   ├─ Hosted review needed or correction awaits reply → REVIEW_REQUIRED
   ├─ Verified independent review on this head and all evidence holds → APPROVED
   ├─ High risk locally or missing access or owner decision → ASK the owner
   │  ├─ Explicit approval for the same risk and commit → recheck before approving
   │  └─ Requested fix → CHANGES
   └─ Contained, verified and reversible → APPROVED
```

## Example

After a reviewer requests a fix, require a reply and fresh review on the new commit even for low risk. A small wording correction may follow a documented shortcut. A new documentation commit after code review invalidates old evidence. A database migration can trigger an owner decision even when tests pass, because reverting code may leave changed data behind.

## Technical detail

Compare the published head and local revision against the latest required checks, applicable mutation results, acceptance and each assigned review. List the IDs, results and any missing evidence or permitted omissions. Elevated risk also requires an executed independent scenario and negative control. Owner approval cannot waive mandatory failures. The owner gets the risk, the reason and the exact revision to review. For a hosted pull request, the report includes its link.

The skill requires human review when the change affects sign-in, permissions, secrets, database structure, payments, a public external contract, the build or deployment pipeline, infrastructure or dependencies newly added to the project. Removing or weakening tests and changing more than roughly 400 lines outside tests and documentation also trigger human review. If both checks and review were skipped, anything beyond a wording change goes to the owner.

Check even low-risk PRs for new feedback. Record outstanding items and verify trusted independent decisions, reviewer IDs, current SHA or iteration and any remaining blockers. An answered thread still needs reviewer confirmation. A hosted review cannot waive a separate business decision. If hosted routes are unavailable, ask the owner.

Record a human review requirement even if approval comes later. Ordinary owner questions do not count as PR review. Use the canonical hosted PR URL. Local runs emit no PR metrics.

The optional [evidence index](evidence.py) locates exact revision claims in specified visit receipts. Missing, stale, malformed or conflicting evidence requires investigation. Independently verify the required member list and original results. Apply the [hosted decision rules](hosted.md) even at low risk for a hosted change.
