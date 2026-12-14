# Would the green tests turn red for the old bug?

Test review checks whether the evidence really proves the promised behaviour.

## What it uses

Each promised outcome, the changed code, the test setup and the assertions that decide success.

## How it works

```text
Match a promise to an actual assertion
             ↓
Imagine restoring the old fault
├─ Test would still pass → report the missing check
└─ Test would fail → identify what it demonstrates
```

## Example

A test saying “save returned success” can pass while the address is discarded. Reading the address back might expose the missing behaviour.

## Technical detail

Looks for bypassed paths, shared state and brittle timing. The report distinguishes reading a test from observing a run and identifies missing evidence.
