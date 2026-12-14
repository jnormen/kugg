# Write a check that detects a real failure

This guidance helps the implementer build a small, repeatable test at the boundary where a user-visible fault occurs.

## What it uses

A reproducible failure, an independent expected result and the project’s existing test setup.

## How it works

```text
Reproduce the trigger → observe the old failure
             ↓
Check the visible result with isolated inputs
             ↓
Run the focused case and its surrounding suite
```

## Example

If closing and reopening a form loses a preference, check the value after reopening. A successful click alone would miss the failure.

## Technical detail

Reuses the smallest existing fixture that reaches the boundary. Uses completion signals for background work and cleans up files, servers and subscriptions.
