# Could someone diagnose a failure from the signals?

This review asks what an operator could learn when part of an operation fails. Signals include logs, measurements and records of an operation’s path.

## What it uses

The project’s rules from `AGENTS.md`, the changed operation, its handoffs, retry behaviour and available diagnostic signals.

## How it works

```text
Start with a visible symptom → trace the operation
            ↓
Can the existing signals distinguish the causes?
├─ Yes → identify the useful signal
└─ No → describe the smallest missing observation
            ↓
Check the changed code: errors recorded once, useful logs, spans in the right place,
metrics with few tag values, no duplicate tags → report every break in one visit
            ↓
Check the service’s baseline: logs, traces, metrics, exporter and error handling
├─ Missing in a new service, agreed for this job, or against a project rule → request a correction
└─ Missing since before the change → list it and suggest one separate job
```

## Example

A payment is recorded but its receipt never arrives. Can support distinguish a receipt that is waiting from one that permanently failed, without seeing private payment details?

A small endpoint is added to a service with no exporter and no handling of unexpected errors. The endpoint passes. The report lists **Missing baseline** and the text of a job that adds it, so a small change does not grow into a telemetry project.

A new metric is tagged with the customer number. Each customer would create a new time series, which is slow and costly. The review asks for the outcome as the tag and the customer number on the span instead.

## Technical detail

Uses the companion `signal-bars.md` checklist. Looks for lost correlation between steps, retries counted as new successes and sensitive content in telemetry.
