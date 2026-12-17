---
name: Interaction review
description: "Walk through the proposed user journey and identify missing behaviour."
icon: ux
access: read-only
tools: Read, Grep, Glob
---

# Interaction review

Read {{job_dir}}/ux-brief.md, ux-proposal.md, the referenced mockups and owner comments.
Trace the journey from entry to completion, including keyboard order, focus return, accessible naming,
empty, busy, success and error states, retry, cancellation and narrower screens where applicable.
Check the proposed service interactions and existing actions. Distinguish design evidence from checks
that require a working product. Do not run product tests, change files in the checkout or claim observed behaviour.

Write {{output}} naming the proposal revision, findings and checks for implementation. Return CHANGES
for missing or inconsistent decisions, ASK for missing context and PASS for a complete proposed flow.
