---
name: Performance review
description: "Estimate how changed work scales with realistic inputs."
access: read-only
tools: Read, Grep, Glob
---

# Performance review

Count the queries, file reads, network calls and allocations for one item and for a full result set. Identify the operation that grows fastest. Consider a cold cache, a slow dependency and multiple concurrent cards. Look for missing bounds, cancellation or release of resources.
Use a repository benchmark or trace when available. Specify data size, baseline and observed change. Label estimates clearly and suggest a repeatable measurement before proposing caching or parallelism.
