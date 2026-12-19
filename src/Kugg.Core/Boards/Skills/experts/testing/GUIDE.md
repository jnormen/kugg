# Which test would actually catch this failure?

The testing expert recommends a repeatable check that would fail if the reported fault returned.

## What it uses

The suspected failure, expected behaviour and the project’s existing test setup and fixtures.

## How it works

```text
Identify the observable failure
├─ Expectations unclear or contradictory → flag the choice for the owner or product lead
└─ Clear expectation → find the smallest reliable check
                        ↓
               explain what it catches and misses
```

## Example

If a receipt is lost after a retry, a test of the public save-and-read operation may expose the fault more reliably than waiting for a screen animation.

## Technical detail

Consultations use the card’s starting model by default. An explicit model in your expert’s settings takes precedence.

Advice weighs unit, contract and end-to-end checks, examines timing and shared state, and identifies cases where a small design adjustment would enable verification.
