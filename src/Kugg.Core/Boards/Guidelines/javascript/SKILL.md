---
name: JavaScript and TypeScript conventions
description: "Check affected JavaScript and TypeScript projects with their own tools."
access: read-only
tools: Read, Grep, Glob
---

# JavaScript and TypeScript

Read package.json, packageManager, workspace roots, lockfiles, runtime pins and tsconfig references. Distinguish Node, browser and other runtimes. Use the package manager and scripts selected by the repository. Check impacted packages, type checking, build, lint and relevant tests separately. Confirm test globs, browser projects and package import boundaries. Report the selected scope and any gaps. A transpiler can produce a bundle even when a consumer fails type checking.
