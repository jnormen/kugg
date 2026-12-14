# What happens as the workload grows?

Performance review estimates where work becomes expensive and identifies what should be measured before changing the design.

## What it uses

The changed operation, realistic input sizes and any available benchmark or trace.

## How it works

```text
Count work for one item → compare with a full result set
              ↓
Find the fastest-growing operation
├─ Measurement available → report size, baseline and change
└─ Estimate only → propose a repeatable measurement
```

## Example

A list page that loads each customer separately may make one call per row. The review counts the calls and proposes a test with a realistic page size.

## Technical detail

Checks queries, reads, allocations, concurrency, bounds and cancellation. Estimated costs are labelled so they cannot be mistaken for measured runtime.
