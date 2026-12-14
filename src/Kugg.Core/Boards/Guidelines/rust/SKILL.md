---
name: Rust conventions
description: "Check affected Rust projects with their own tools."
access: read-only
tools: Read, Grep, Glob
---

# Rust

Inspect workspace members, default members, Cargo.lock, toolchain, target, features and local crate dependencies. Follow CI for affected crates, tests, doctests, lint and target builds. Verify dependency direction and required feature combinations. Review build scripts before running them. Report the selected scope and any gaps. Default features can hide a regression in an optional adapter. Some features are mutually exclusive.
