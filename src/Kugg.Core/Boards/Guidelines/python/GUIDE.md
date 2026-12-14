# Verify Python changes

Use this guidance for affected Python roots or consumers. Inspect pyproject.toml, lockfiles, tox or nox environments, package roots and CI interpreter matrix. Check import paths and test configuration.

## Decision

Use the configured environment and runner. Verify collection, markers, fixtures and installed versus checkout imports. Apply configured type, import-boundary and lint checks. When a required tool or target is unavailable, state what could not be verified and why. Report the selected scope and observed results.

## Example

A passing run can import an older installed package or skip unmarked tests.
