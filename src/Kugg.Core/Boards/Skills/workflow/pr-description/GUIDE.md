# Explain a proposed change to its reviewer

This writing skill gives a reviewer the reason for the change, how it was verified and which questions remain open.

## What it uses

The requested outcome, actual diff, identifiers of tested requirements and available results.

## How it works

```text
Describe the user-visible effect
          ↓
Connect each promise to evidence
          ↓
Explain rollout, recovery and outstanding checks
```

## Example

A change adds a required field. The description explains when clients must start supplying it, what was tested and how the change can be rolled back.

## Technical detail

Produces review text. Distinguishes local tests from hosted CI and passed checks from skipped or unverified checks. Omits credentials, transcripts and private paths.
