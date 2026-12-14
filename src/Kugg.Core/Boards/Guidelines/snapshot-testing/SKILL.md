---
name: Snapshot testing
description: "Review stable representations of structured or rendered output."
access: read-only
tools: Read, Grep, Glob
---

# Snapshot testing

Use a snapshot when reviewing the full representation adds value. Keep the input small and realistic. Control time, ordering and generated identifiers at the source. Preserve meaningful differences such as missing fields and reordered steps.
Never regenerate a baseline just to clear a failure. Compare the diff with the agreed contract. Fix product regressions with the baseline intact. For a faulty snapshot or an explicitly requested behaviour change, cite the independent requirement, review each changed value and show a wrong result still fails. Ask if the expectation is unclear. Keep direct assertions for important invariants. Exclude credentials, machine paths and personal data from committed fixtures.
