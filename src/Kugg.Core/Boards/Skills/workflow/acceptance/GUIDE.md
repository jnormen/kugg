# Did we deliver every promise?

Acceptance checks each promise in the specification against evidence for the delivered version. A green test suite alone cannot tell the owner which promises were met.

## What it uses

The specification or original request, changed files, results for named tests and the commit recorded by the checks.

## How it works

```text
Pin HEAD → derive a fresh counterexample from the contract before reading proposed tests
Predict correct and faulty results → choose an input that separates them
Both would pass → replace the check or report missing proof
Can the results be traced to the delivered version?
├─ Version missing or different → CHANGES, criteria unverified
└─ Yes → check risk and evidence for each promise
         ├─ Elevated → execute the independent case and negative control in isolation
         ├─ Original fault hidden or test correction unsupported → CHANGES
         ├─ Owner prerequisite missing → ASK for the specific resource or decision
         ├─ Any failed or unverified → CHANGES, name each gap
         └─ All demonstrated → choose the successful outcome for the demonstrated risk
```

Use a narrower assessment only when the offered conditions hold for the entire change. An earlier elevated finding sets a floor. A small diff cannot erase it. When PASS is the only successful outcome, use it for all verified changes. Always describe the impact and cite the evidence for each promise.

## Example

A counter may show the number stored instead of the total received. Both agree before the first eviction. Predict both values after one eviction, then compare the public counter with the promised total.

If a regression used to restart a worker with multiple items, a passing single-item replacement leaves the original failure unverified. Repeat the original trigger. For a claimed test defect, verify the independent rule and evidence that the corrected test still catches a faulty implementation.

For recovery of batches of 1–20 items, exercise a representative multi-item batch at the boundary, a neighbouring time and a paused control. Expand to additional sizes when the implementation branches on size, a discrepancy needs investigation or the contract explicitly requires exhaustive testing.

If users must retain a saved address after reopening the app, a test showing only a “Saved” message leaves a gap. Generate a fresh address after the build, save it and reopen the app. A control using a different expected address must fail the comparison. Record the input, correct and faulty predictions, observed result, command and evidence. Disclose the scenario after verification. Try a new case as well as replaying the old one after a fix.

## Technical detail

Give the verified commit its own line with the full lowercase Git ID after `Verified commit: `. Put explanatory notes and comparisons on other lines so the evidence index can identify a single revision. When HEAD is unknown, record the missing proof and withhold a pass.

Checks the actual assertion for a test-based criterion. A running-app criterion needs an observed action, result and evidence identifying the running revision. Recheck the commit before deciding. Report every evidence gap and its impact. Elevated risk from either the checks or this assessment requires the fresh challenge even when mutation testing is optional. Sensitive data, permissions, money, concurrency, retries, recovery, contracts, pipelines, dependencies, weakened tests and uncertain or extensive changes warrant this scrutiny. An absent mandatory measurement, failed control or real uncovered fault prevents a pass.
