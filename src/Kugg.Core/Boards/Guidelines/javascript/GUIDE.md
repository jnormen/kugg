# Verify JavaScript and TypeScript changes

Use this guidance for affected JavaScript and TypeScript roots or consumers. Read package.json, packageManager, workspace roots, lockfiles, runtime pins and tsconfig references. Distinguish Node, browser and other runtimes.

## Decision

Use the package manager and scripts selected by the repository. Check impacted packages, type checking, build, lint and relevant tests separately. Confirm test globs, browser projects and package import boundaries. When a required tool or target is unavailable, state what could not be verified and why. Report the selected scope and observed results.

## Example

A transpiler can produce a bundle even when a consumer fails type checking.
