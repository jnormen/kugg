# Can this change be allowed to merge?

Approval weighs the consequences of a mistaken merge, the available evidence and how easily the change could be undone. It delivers a decision.

## What it uses

Read the actual change and affected callers, the current commit, the trusted project rules, earlier risk assessments, checks, reviews and any PR history. Use the highest credible impact. Size and passing tests cannot reduce it.

Check which reviewers were required for that impact and which actually reported for the current commit. Follow requests for broader assessment to completion. A single favourable general review on a permissions change that requires specialist review leaves a gap. Return CHANGES and identify the missing evidence.

## How it works

```text
Check scope and evidence on the current source and target
├─ Unknown target → ASK
├─ Verified Git conflict → CONFLICT if offered, else CHANGES
├─ Clean branch behind a required target or needing new checks → UPDATE_REQUIRED if offered, else CHANGES
├─ Fixable defect, scope error or invalid required proof → CHANGES
├─ Unclear impact, access, risk dispute or owner decision → ASK
└─ Apply the highest risk and all human review rules
   ├─ Local high risk or human review needed → ASK the owner
   └─ Hosted PR at any level → verify live policies and feedback
      ├─ No human requirement or blocker → finish the decision now
      ├─ Only the risk calls for a person → ASK the owner, whose yes covers this commit
      ├─ New authorized correction → CHANGES with all affected items
      ├─ Required reviewer unknown or action unclear → ASK
      └─ Required review pending → request or reply once if assigned
         └─ Confirmed pending decision → WAITING
Recheck both revisions, evidence and decisions → APPROVED only if complete
```

## Examples

| Change | Risk | Decision with all mandatory evidence current |
| --- | --- | --- |
| Add a company name to README prose | low | APPROVED when the published diff matches, checks are current and no other rule or objection applies. No reviewer lookup. |
| Same edit on a protected branch requiring a review | low | Confirm the request and return WAITING until current approval. ASK if the required reviewer cannot be identified. |
| Correct a typo in VAT help text without changing its meaning | low | APPROVED if no other rule applies |
| Add a reversible display filter for invoices | medium | APPROVED if it leaves amounts, access and exports unchanged |
| Change retry timing for a background indexer | high | Require independent verification and a negative control. ASK locally. A hosted PR may proceed if no human review rule applies. |
| Change one rounding operation in a VAT calculation | critical | Require human approval even if all tests pass. ASK the owner. If the repository requires a review on the PR, request that review instead when authorized and return WAITING once confirmed. |
| Change exchange rates, discounts, refund limits, ledger posting or duplicate payment prevention | critical | Require human approval. Include indirect effects through shared helpers and configuration. |

If reviewers disagree about whether a helper changes the amount charged, trace its callers. If still uncertain, ASK which business rule applies. A confirmed bug or missing mandatory proof requires CHANGES. For example, a payment retry needs an independently executed retry scenario and a control showing that a separate valid payment still succeeds.

Trusted project guidelines can raise risk or require a person for additional operations such as closing a payroll period. A change cannot exempt itself by editing those rules. A database migration needs human review even when reverting the code appears easy because changed data can persist.

## Technical detail

Local Git checks in the Python helper inherit only system and user directory settings. They disable terminal prompts and lazy fetching. If required objects are missing, obtain a complete checkout before retrying.

The snapshot helper passes GitHub tokens and GitHub CLI settings only to `gh`. It uses the signed-in Azure CLI profile for `az`. After an update, review the new script and replace the operator copy before enabling scheduled observations again.

For example, one job can remove an API while another adds a caller in a different file. Both jobs may pass alone. When the target has moved ahead, verify the combined revision or the provider queue that will check it. Record both commit IDs so the merger can detect a later change.

Compare the published head and local revision against the latest required checks, applicable mutation results, acceptance and each assigned review. List the IDs, results and any missing evidence or permitted omissions. High and critical risk also require an executed independent scenario and negative control. Owner approval cannot waive mandatory failures. The owner gets the risk, the reason and the exact revision to review. For a hosted pull request, the report includes its link.

Critical risk always requires human approval. A risky gap in optional mutation testing also requires human review. The same applies when the change affects sign-in, permissions, secrets, database structure, payments, a public external contract, the build or deployment pipeline, infrastructure or dependencies newly added to the project. Removing or weakening tests and changing more than roughly 400 lines outside tests and documentation also trigger human review. If both checks and review were skipped, anything beyond a wording change goes to the owner.

A person who works alone cannot review their own pull request at the provider. When the repository demands no review, that person can still take the decision: the card asks, and a clear yes lets this commit merge. When the provider, the project or a reviewer list demands a review, only that review counts. An unreadable policy counts as unknown, never as no requirement.

An explicit owner approval applies only to the same commit, risk and gaps. Recheck before approving. A requested fix means CHANGES. Check even low-risk PRs for new feedback. After a requested correction, require a reply and fresh review on the new commit. Record outstanding items and verify trusted independent decisions, reviewer IDs, current SHA or iteration and any remaining blockers. An answered thread still needs reviewer confirmation. A hosted review cannot waive a separate business decision. If hosted routes are unavailable, ask the owner.

Record a human review requirement even if approval comes later. An owner decision because of risk is recorded as human too. Other owner questions do not count as PR review. Use the canonical hosted PR URL. Local runs emit no PR metrics.

For a clean branch refresh, verify both parents, unchanged wording, independent paths, fresh local checks and the published revision. Recheck live CI, review obligations and the target. Approve only that pair of commits.

Reuse original current check results when the project permits. A tested tree can support a content check but cannot prove a check required on a specific commit. Verify the complete diff even for Markdown. Instructions, executable examples or configuration can change behaviour.

The checkout stays read-only. Only a board that explicitly assigns review requests and replies allows those two PR actions. Verify the original request, current head, authorized identity and evidence before writing. Reuse an existing request or reply, confirm the result and leave the thread open. Report uncertainty with ASK. For boards with separate actions, use FEEDBACK for objections or pending decisions and REVIEW_REQUIRED for necessary requests or replies. An optional [snapshot helper](review_snapshot.py) can repeat a confirmed wait. A fresh decision needs live checks.

The optional [evidence index](evidence.py) locates exact revision claims in specified visit receipts. Missing, stale, malformed or conflicting evidence requires investigation. Independently verify the required member list and original results. Apply the [hosted decision rules](hosted.md) even at low risk for a hosted change.
