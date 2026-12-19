# Get advice on a decision

Consultation prepares an answer for the person who owns an open question. The owner can use it, edit it or choose differently.

## What it uses

Read the question, feature description, specification and recent reports from the active card, along with relevant code or project decisions. Consultations use the card’s starting model unless the selected expert specifies a model.

## How it works

```text
Read the open question → inspect evidence
            ↓
Weigh the options and costs
            ↓
Recommend one option and draft an owner reply
```

## Example

If a change could support older clients at extra cost, the advice describes who benefits, what it would cost and the evidence behind the recommendation.

## Technical detail

The read-only report separates recommendation, trade-offs, draft answer and evidence. Assumptions are identified. The owner retains the decision.
