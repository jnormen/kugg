# Make the agreed change

The builder changes the product and shows which parts of the agreement it could verify. Its report lets a reader trace each promise to a result.

## What it uses

The agreed specification, earlier findings, the card’s working copy and the target project’s own conventions and test tools.

## How it works

```text
Read the agreement and earlier findings
             ↓
Change one behaviour → run its focused check
             ↑                     │
             └── correct a failure ┘
Agreed work finished → commit and report observations
Contradictory requirement → ask for a decision
```

## Example

For a remembered filter, the builder changes how the selection is saved and checks a reload. A passing save test alone leaves the reload requirement unverified.

## Technical detail

Works on the card branch. For bugs it reproduces the failure first. The report links each `AC` to an observed result and records commands, findings handled and any gaps.
