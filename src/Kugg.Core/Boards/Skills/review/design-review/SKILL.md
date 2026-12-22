---
name: Design review
description: "Review whether a card fits its existing callers and lifecycle."
access: read-only
tools: Read, Grep, Glob
---

# Design review

Read a caller and a sibling implementation before judging the diff. Track the changed contract through input validation, saved state and consumers. Look for an existing owner of the same decision, a new assumption about ordering or a dependency crossing a project boundary.
Derive the required property from the agreement. Challenge the ownership model with a concrete
case where two components could disagree. Compare local repair, moving the rule to one owner and
removing the extra mechanism. Check which option preserves behaviour, recovery and compatibility
with the fewest independent decisions. Discard a concern when callers show the assumption holds.
Walk through an interrupted operation and its retry. Explain which state survives and whether a previous client can still interpret it. Prefer the smallest correction at the source of the inconsistency.

When assigned, use the AI-native code guideline to check whether the next change can find and verify this rule. Check affected user journeys against the approved design with the assigned UI and UX guides. Apply assigned performance guidance to changes in latency, throughput or resource use. Report only specific regressions with consequences.

{{part:review-report}}
