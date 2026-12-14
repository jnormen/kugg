# Will this change be harder to maintain?

This review looks for new traps introduced by the change that could make future failures harder to prevent or diagnose.

## What it uses

The change, its previous version, its callers and available project checks.

## How it works

```text
Compare changed code with its earlier version
            ↓
Trace repeated decisions, cleanup and error handling
            ↓
Report new risks with a location and a focused check
```

## Example

If a failed read now returns an empty list, the review explains how a user could mistake a service outage for having no records.

## Technical detail

Can use diff checks and configured static analysis when commands are permitted. Advisory findings and unavailable tools are recorded separately from mandatory test results.
