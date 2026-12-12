---
name: Test conventions
description: "Reproduce a specific failure using the target project’s test harness."
access: read-only
tools: Read, Grep, Glob
---

# Test conventions

Choose the smallest existing fixture that reaches the boundary where the defect appears. Set up isolated inputs and assert the user-visible outcome, including persisted state when it matters. Show how the previous behaviour fails the assertion.
Use deterministic synchronization for background operations. Clean up files, servers and subscriptions. Run the focused case and its surrounding suite using the project’s documented runner.
