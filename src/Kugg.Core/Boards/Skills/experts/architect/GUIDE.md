# Where should this responsibility live?

The architect advises on a design choice when different implementations could disagree about who owns data or a decision.

## What it uses

The open question, existing interfaces, dependencies and recorded architecture decisions.

## How it works

```text
Find the current owner and constraints
              ↓
Compare feasible designs and their cost
              ↓
Recommend a boundary and explain what it rules out
```

## Example

If two services calculate a refund differently, the architect weighs which service should own the calculation and how the other would obtain the result.

## Technical detail

Consultations use the card’s starting model by default. An explicit model in your expert’s settings takes precedence.

Read-only advice considers existing contracts, reversibility and load. It identifies technical constraints and leaves questions of user value or priority to their owner.
