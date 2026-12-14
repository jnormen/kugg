# Why does the same rework keep coming back?

A retrospective looks across completed work for repeated problems and proposes a change where it could prevent the next occurrence.

## What it uses

Card reports, repeated findings or questions, available rework and cost information, and existing board memory.

## How it works

```text
Trace repeated problems to actual cards
├─ Misleading code or missing check → propose repository fix
├─ Instructions or handoff caused it → propose board change
├─ Durable human judgment → propose a memory note
└─ Too little evidence or already covered → set aside
```

## Example

If several cards ask an owner to paste the same error, the proposal might expose the error to the agent. If owners repeatedly decide between two valid policies, a memory note may be more appropriate.

## Technical detail

Recommendations cite card IDs and how a change could be verified. Proposals are advisory. A memory note needs explicit owner approval of its ID and wording before saving.
