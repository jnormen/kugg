# Can we demonstrate the problem?

Diagnosis establishes a repeatable starting point. The owner gets a description of the failure or its measured impact before anyone proposes a fix.

## What it uses

The card, classification evidence, owner answers, current revision and an agreed expectation or threshold.

## How it works

```text
Bug → reproduce the smallest failing case
      For a red test → compare its input, assertion and actual result with the agreed rule
                       Identify a product, test or environment fault where evidence permits
Issue → measure or inspect the affected path
                  ↓
Missing proof, prerequisite or expected result → ASK
Confirmed problem → record baseline and guard
                  ├─ Low risk and within team authority → CONFIRMED
                  └─ Elevated risk or scope trade-off → OWNER_APPROVAL_REQUIRED
```

## Example

When a test fails at exactly the deadline, record the input, expected result and actual failure. Find the agreed rule for whether the deadline is inclusive. If the rule is missing, ask before recommending a code or test change.

A user says an export is slow. If diagnosis can time the export but has no agreed target, it asks the owner what delay is acceptable for that input size. If it cannot reproduce the problem, it names the missing evidence and the smallest next action, such as supplying an example input.

## Technical detail

Produces `spec.md` with the baseline revision, repeatable check, criteria and a neighbouring case to protect. A demonstrated problem can still require the owner's approval if a fix affects security or changes a data contract.
