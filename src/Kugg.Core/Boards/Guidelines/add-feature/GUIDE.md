# Deliver one observable behaviour at a time

This guideline helps the implementer follow a user action through the product until its outcome can be observed.

## What it uses

A nearby feature with a similar entry point and storage model, plus the agreed acceptance criteria.

## How it works

```text
Find the closest working example
             ↓
Implement one complete path → exercise the public entry point
             ↓
Check affected old data, retries or cancellation
```

## Example

For “save my preferred store”, follow the selection through saving and reopening. The result is the preferred store appearing again when the person returns.

## Technical detail

Guidance covers extension points, validation and tests already in the target service. Evidence is associated with each acceptance criterion.
