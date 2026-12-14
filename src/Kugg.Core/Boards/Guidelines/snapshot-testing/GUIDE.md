# Compare a whole result with a known example

A snapshot is a saved example of expected output. This guideline helps reviewers tell meaningful changes from differences caused by time, randomness or ordering.

## What it uses

A stable representation, a small realistic input and a baseline that someone can review.

## How it works

```text
Control changing values → generate the output
             ↓
Compare with the saved example
├─ Intended difference → explain and review the new baseline
└─ Unexpected difference → investigate before accepting it
```

## Example

An invoice snapshot can show that the total disappeared after a layout change. Fixing the test date keeps that important difference from being buried under unrelated date changes.

## Technical detail

Use direct assertions for important invariants, including missing versus null values. Keep private data, credentials and machine-specific paths out of fixtures.
