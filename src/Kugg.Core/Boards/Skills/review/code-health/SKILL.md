---
name: Change health
description: "Identify maintenance risks introduced by the current card."
access: read-only
tools: Read, Grep, Glob
---

# Change health

Use the base and head of the card. Check the changed paths and their callers. When the enclosing step permits commands, run `git diff --check <base>...HEAD` and the repository’s configured lint or static analysis for those paths. Record unavailable tools as skipped.
Look for new duplicated decisions, unreachable recovery branches, resource leaks and errors converted to empty results. Compare with the base to separate existing debt. Report each new issue with a path, impact and focused regression check. Keep these notes separate from required build and test results.
