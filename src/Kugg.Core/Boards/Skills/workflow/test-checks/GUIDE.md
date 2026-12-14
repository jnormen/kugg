# Did the project’s required checks pass?

This skill runs the checks the target project requires and records evidence another person can inspect. It answers which revision was checked and what actually happened.

## What it uses

The complete change, repository commands, project instructions, board requirements and the revision under test.

## How it works

```text
Identify the revision and required checks
├─ Only eligible documentation → record justified skips
└─ Code, build input or uncertainty → run required checks
                         ↓
Missing evidence, failed check or forbidden change → FAIL
Verified success → PASS, or DOCS_ONLY when applicable
```

## Example

A help page used as build input still needs the build checks. If a browser test ran against a different version of the service, its green result cannot verify this change.

## Technical detail

Captures the full commit and per-test evidence for relevant criteria. Checks protected paths and the diff for accidental secrets or weakened checks. `DOCS_ONLY` is available only when offered and all applicable checks pass.
