# Can this change be allowed to merge?

Approval weighs the consequences of a mistaken merge, the available evidence and how easily the change could be undone. It delivers a decision.

## What it uses

The proposed change, its size and scope, current revision and the outcomes of checks and reviews that ran.

## How it works

```text
Check the evidence on this revision
├─ Checks, acceptance or a review failed on this commit → CHANGES
├─ Documentation-only request changed other files → CHANGES
└─ Assess impact and reversibility
   ├─ High risk → ASK the owner
   └─ Contained, verified and reversible → APPROVED
```

## Example

A small wording correction may be approved. A database migration can trigger an owner decision even when tests pass, because reverting code may leave changed data behind.

## Technical detail

The owner gets the risk, the reason and the exact revision to review. For a hosted pull request, the report includes its link.

The skill asks the owner when the change affects sign-in, permissions, secrets, database structure, payments, a public external contract, the build or deployment pipeline, infrastructure or dependencies newly added to the project. Removing or weakening tests and changing more than roughly 400 lines outside tests and documentation also trigger human review. If both checks and review were skipped, anything beyond a wording change goes to the owner.
