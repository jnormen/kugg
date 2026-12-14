---
name: Go conventions
description: "Check affected Go projects with their own tools."
access: read-only
tools: Read, Grep, Glob
---

# Go

Check go.work, go.mod, toolchain, module replacements, vendoring, build tags and target platform. Use repository commands per affected module. Confirm package selection, cache use, platform coverage, import boundaries and generated inputs. Use configured race checks when concurrency is affected. Report the selected scope and any gaps. A root package pattern can omit a nested module that consumes a changed interface.
