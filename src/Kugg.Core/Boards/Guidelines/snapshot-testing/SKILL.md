---
name: Snapshot testing
description: "Review stable representations of structured or rendered output."
access: read-only
tools: Read, Grep, Glob
---

# Snapshot testing

Use a snapshot when reviewing the full representation adds value. Keep the input small and realistic. Control time, ordering and generated identifiers at the source. Preserve meaningful differences such as missing fields and reordered steps.
Review the diff before accepting new baselines. Explain intentional changes and keep direct assertions for important invariants. Exclude credentials, machine paths and personal data from committed fixtures.
