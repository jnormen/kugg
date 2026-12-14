# Compare a whole result with a known example

A snapshot is a saved example of expected output. This guideline helps reviewers tell meaningful changes from differences caused by time, randomness or ordering.

## What it uses

A stable representation, a small realistic input and a baseline that someone can review.

## How it works

```text
Control changing values → generate the output
             ↓
Compare with the saved example
├─ Product regression → keep the baseline and fix the product
├─ Proven baseline error or agreed change → review each difference and check a faulty control
└─ Unclear contract → ask before replacing the baseline
```

## Example

An invoice snapshot can show that the total disappeared after a layout change. Keep the expected total and fix the rendering. If the agreed format changed, cite that requirement and verify that the updated snapshot still rejects a missing total.

## Technical detail

Use direct assertions for important invariants, including missing versus null values. Keep private data, credentials and machine-specific paths out of fixtures.
