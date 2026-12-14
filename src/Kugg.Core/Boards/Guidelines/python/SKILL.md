---
name: Python conventions
description: "Check affected Python projects with their own tools."
access: read-only
tools: Read, Grep, Glob
---

# Python

Inspect pyproject.toml, lockfiles, tox or nox environments, package roots and CI interpreter matrix. Check import paths and test configuration. Use the configured environment and runner. Verify collection, markers, fixtures and installed versus checkout imports. Apply configured type, import-boundary and lint checks. Report the selected scope and any gaps. A passing run can import an older installed package or skip unmarked tests.
