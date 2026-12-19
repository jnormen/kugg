# Could this specification lead to the wrong product?

A fresh reader challenges the written specification while a correction is still cheap. It asks which missing detail could lead two people to build different things.

## What it uses

The specification, original request, constraints and relevant implementation evidence.

## How it works

```text
Read the agreement as written → try a failure case
             ↓
Check boundaries, simplicity and testability
├─ Missing decision or prerequisite → ASK what is needed
├─ Material gap → CHANGES with a specific edit
└─ No material gap found → PASS
```

## Example

“Show active accounts” leaves a question if a suspended account still has a valid contract. A finding points to that criterion and proposes clarifying which accounts appear.

## Technical detail

Use the specification in the current card directory. Point each finding to a section or acceptance criterion in that same document.

Links findings to the specific section or criterion. Settled decisions are reopened only when evidence shows a contradiction or concrete failure. Leaves files untouched.

With a readiness assignment, check the dependencies, observable results and evidence in the agreement. Return correctable gaps to its author. Ask the owner only when a missing decision or prerequisite blocks the assessment.
