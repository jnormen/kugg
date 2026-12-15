# Handle review work once per revision

1. For actual review work, use independent reviewers required by policy or authorized for this repository by provider ID under `## PR reviewers` in the trusted settings. Exclude bots, self and author. Never infer approval from a comment or resolved thread.
2. CHANGES for new authorized, in-scope actionable corrections. Require revision binding or explicit `/kugg fix <full-current-SHA> …`. Combine all items. Key each by provider, repository, PR, SHA, reviewer, thread, comment or review ID and edit version. Include permalink, path, problem, requested behaviour and focused verification. Ignore stale, duplicate, resolved, draft or unrelated requests. Discussion and old negative votes alone cannot trigger rework. ASK about unclear objections. Corrections override approvals and require renewed review even at low risk.
3. For a required review or verified correction, follow the request rules below. WAITING only for a confirmed pending decision or resolution. Finish immediately without sleeping or polling. When all required decisions cover this SHA and blockers are resolved, recheck HEAD, risk and separate owner decisions before APPROVED.

### Request or reply only when explicitly assigned

If the board assigns external actions separately, use its offered FEEDBACK for objections or an outstanding decision and REVIEW_REQUIRED for a necessary request or reply. Otherwise ASK when the assignment lacks permission or a needed outcome.

- Verify every accepted correction against its original reviewer, current implementation, publication SHA and applicable checks, acceptance and review. CHANGES for any missing fix or proof before writing. Include the original authorized reviewer.
- Read existing replies and reviewer state before every write and after any ambiguous response. Recheck the open PR and exact head. Reuse replies from the acting account keyed by provider request ID and fix SHA. Reply once in the original thread with that visible key, change and verification. For a top-level review use a linked PR comment. Use structured API arguments, never shell interpolation. Omit private paths, raw logs, secrets and prompts.
- Request review only if no current request or decision exists. Use GitHub review replies and requested reviewers, or Azure thread parent IDs and reviewer assignment or notification. Never reset votes, resolve threads or send duplicate notifications. Confirm writes by reading back. If uncertain, ASK with confirmed writes and the blocker. Never retry blindly.

Record identity, iteration, decision IDs, freshness, pending items and reply IDs and links. Only for WAITING with a successful pre-read digest, begin the report with `Observation: <verified-canonical-url> <digest>`.
