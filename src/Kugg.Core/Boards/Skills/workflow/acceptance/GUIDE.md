# Did we deliver every promise?

Acceptance checks each promise in the specification against evidence for the delivered version. A green test suite alone cannot tell the owner which promises were met.

## What it uses

The specification, changed files, results for named tests and the commit recorded by the checks.

## How it works

```text
Can the results be traced to the delivered version?
├─ Version missing or different → CHANGES, criteria unverified
└─ Yes → inspect the evidence for each promise
         ├─ Any failed or unverified → CHANGES, name each gap
         └─ All demonstrated → PASS, cite the evidence for each
```

## Example

If users must retain a saved address after reopening the app, a test showing only a “Saved” message leaves a gap. The report points to the exact missing observation.

## Technical detail

Checks the actual assertion for a test-based criterion. A running-app criterion needs an observed action, result and evidence identifying the running revision. The verdict table records each criterion and its evidence.
