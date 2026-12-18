# Why does the same rework keep coming back?

A retrospective looks across successful, failed, interrupted and cancelled work for repeated problems and proposes a change where it could prevent the next occurrence.

## What it uses

Card reports, repeated findings or questions, available rework and cost information, and existing board memory.

## How it works

```text
Trace the first wrong assumption and the missed check on actual cards
Compare a rival cause with a comparable success, set aside unsupported explanations
├─ Misleading code or missing check → propose repository fix
├─ Instructions or handoff caused it → propose board change
├─ Durable human judgment → propose a memory note
└─ Too little evidence or already covered → set aside
```

## Example

Two retries passed review with one-item fixtures. A comparable success used two items and observed both after restart. Check whether the originally reviewed revision was the one deployed before blaming the fixtures. Propose a two-item check only if the evidence supports it.

If several cards ask an owner to paste the same error, the proposal might expose the error to the agent. If owners repeatedly decide between two valid policies, a memory note may be more appropriate.

## Technical detail

Recommendations cite card IDs and how a change could be verified. Proposals are advisory. A memory note needs explicit owner approval of its ID and wording before saving.

Compare learning reports with similar successes. Verify the explanation against the original visit evidence. Compare PR elapsed times by review mode and disclose incomplete history, dates and cost coverage. Each proposal includes a baseline, failure case, held-out success and a plan to measure the result. Proposals do not trigger replays or edits.
