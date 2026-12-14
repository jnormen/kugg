# Fix a demonstrated fault

Repair corrects the cause of an already confirmed problem. It shows what happened before and after the change under comparable conditions.

## What it uses

The diagnosis and baseline, agreed criteria, current findings and the card’s working copy.

## How it works

```text
Repeat the original trigger → capture failure
             ↓
Correct the cause → repeat the same check
             ↓
Check a neighbouring case → commit and report
Conflicting diagnosis or wider scope → ask
```

## Example

If the first retry creates a duplicate order, repair exercises that exact retry again. It also checks that a genuinely new order still succeeds.

## Technical detail

A bug gets a regression test that fails for the diagnosed reason. A measured issue gets a repeat measurement and the agreed guard. The report includes the commit, changed paths and before/after evidence.
