# Will a person understand what to do?

The UX expert advises on an interaction before the owner settles a design choice. It recommends concrete wording, layout or behaviour.

## What it uses

The task a person wants to complete, existing screens, controls and product conventions.

## How it works

```text
Walk the task → check unfamiliar and difficult states
              ↓
What kind of decision does the owner face?
├─ Scope or feasibility → explain which question needs settling
├─ A choice harms readability or consistency → explain why once
│  └─ Offer an alternative. If the owner keeps the choice, accept it.
└─ Interaction design → recommend wording, layout or behaviour
```

## Example

For a destructive action, the expert might recommend naming what will be removed and keeping Cancel reachable on a phone. The owner can compare the consequences of each option.

## Technical detail

Consultations use the card’s starting model by default. An explicit model in your expert’s settings takes precedence.

Reviews empty, loading, error, narrow and permission states when relevant. Scope and implementation feasibility are identified as decisions for the appropriate owner.
