# Could this specification lead to the wrong product?

A fresh reader challenges the written specification while a correction is still cheap. It asks which missing detail could lead two people to build different things.

## What it uses

The specification, original request, constraints and relevant implementation evidence.

## How it works

```text
Read the agreement as written → try a failure case
             ↓
Check boundaries, simplicity and testability
├─ Material gap → CHANGES with a specific edit
└─ No material gap found → PASS
```

## Example

“Show active accounts” leaves a question if a suspended account still has a valid contract. A finding points to that criterion and proposes clarifying which accounts appear.

## Technical detail

Links findings to the specific section or criterion. Settled decisions are reopened only when evidence shows a contradiction or concrete failure. Leaves files untouched.
