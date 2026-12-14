# Verify Go changes

Use this guidance for affected Go roots or consumers. Check go.work, go.mod, toolchain, module replacements, vendoring, build tags and target platform.

## Decision

Use repository commands per affected module. Confirm package selection, cache use, platform coverage, import boundaries and generated inputs. Use configured race checks when concurrency is affected. When a required tool or target is unavailable, state what could not be verified and why. Report the selected scope and observed results.

## Example

A root package pattern can omit a nested module that consumes a changed interface.
