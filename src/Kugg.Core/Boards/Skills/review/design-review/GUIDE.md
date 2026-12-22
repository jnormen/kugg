# Will the change still fit its callers?

Design review follows a change across the places that depend on it, including what happens if work stops halfway through.

The reviewer uses assigned AI-native guidance for maintainability, UI and UX guidance for changed user journeys, and performance guidance for latency, throughput or resource use. Each finding needs a specific consequence.

## What it uses

The change, a real caller, a comparable implementation and the affected saved data or interfaces.

## How it works

```text
Identify the required property and try to make owners disagree
Compare local repair, one owner and removing redundant state
Trace the old and new contract
             ↓
Follow a normal call and an interrupted retry
             ↓
Report a concrete incompatibility or the limits of the evidence
```

## Example

A counter cached in two places can diverge after a lost reply. Trace the retry and consider deriving it from the committed record. If each read already uses that record, drop the stale-cache claim.

If a caller retries a payment after losing its response, the review asks whether the saved state lets it recognize the original payment.

## Technical detail

A finding names the affected interaction, consequence and way to verify a fix. Checks existing ownership, ordering assumptions and compatibility with older consumers.
