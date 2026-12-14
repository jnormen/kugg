# Verify Rust changes

Use this guidance for affected Rust roots or consumers. Inspect workspace members, default members, Cargo.lock, toolchain, target, features and local crate dependencies.

## Decision

Follow CI for affected crates, tests, doctests, lint and target builds. Verify dependency direction and required feature combinations. Review build scripts before running them. When a required tool or target is unavailable, state what could not be verified and why. Report the selected scope and observed results.

## Example

Default features can hide a regression in an optional adapter. Some features are mutually exclusive.
