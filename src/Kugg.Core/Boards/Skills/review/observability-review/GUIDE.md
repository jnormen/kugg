# Could someone diagnose a failure from the signals?

This review asks what an operator could learn when part of an operation fails. Signals include logs, measurements and records of an operation’s path.

## What it uses

The changed operation, its handoffs, retry behaviour and available diagnostic signals.

## How it works

```text
Start with a visible symptom → trace the operation
            ↓
Can the existing signals distinguish the causes?
├─ Yes → identify the useful signal
└─ No → describe the smallest missing observation
```

## Example

A payment is recorded but its receipt never arrives. Can support distinguish a receipt that is waiting from one that permanently failed, without seeing private payment details?

## Technical detail

Uses the companion `signal-bars.md` checklist. Looks for lost correlation between steps, retries counted as new successes and sensitive content in telemetry.
