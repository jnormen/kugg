# Ask for review and show what changed

Use the existing pull request and trusted reviewer assignments. This task can publish replies and request review. It cannot change code, approve, merge or close a conversation.

## What it uses

The verified PR identity and commit, owner policy, accepted feedback, test evidence, review history, existing replies and outstanding review requests.

## How it works

```text
Verify identity and all proposed replies before writing
├─ Missing proof of a correction → CHANGES
├─ Unknown reviewer, changed head, missing access or uncertain write → ASK
└─ First review or verified corrections
   ├─ Reply already exists → reuse its provider ID
   └─ Unanswered correction → reply once with proof
   Confirm the review request or decision on this head → SENT
```

## Example

After a failed-save test passes on a new commit, reply in the original thread with the behaviour and test result. A retry finds the same reply by its request ID and commit, then checks the outstanding review request. The human reviewer decides whether the thread is resolved.

## Technical detail

Use only authorized independent reviewers. The report records provider IDs, links, SHA, requests and which replies were reused or published. If access or confirmation is missing, tell the owner which writes succeeded and what needs clarification.

Confirming a review request records a human review requirement for the same PR, including on retry. Use the canonical hosted PR URL. Local runs emit no PR metrics.
