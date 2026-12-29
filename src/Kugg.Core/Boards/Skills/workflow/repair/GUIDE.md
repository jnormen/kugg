# Fix a demonstrated fault

Repair corrects the cause of an already confirmed problem. It shows what happened before and after the change under comparable conditions.

## What it uses

The diagnosis and baseline, agreed criteria, current findings and the card’s working copy.

The agent checks the assigned branch and reports target changes. It preserves recovery work and uses only the agreed files from earlier steps. A newer target does not authorize rewriting the branch.

## How it works

```text
Read each returning report and preserve the original baseline
Repeat the trigger in isolation or repeat the agreed measurement
Compare the observed result with the contract
├─ Product defect → preserve the failing test
├─ Proven test defect → correct separately and verify both controls
└─ Ambiguous or conflicting evidence → ask before editing
Structural or recurring fault → compare local repair, moving ownership and removal
Two failed corrections → record the contradiction and test a different explanation
Missing decision or wider scope → ask
Correct the cause → pass the original check → simplify with passing tests
Build, verify required suites and selectors, rerun the trigger and a neighbour
Review the diff, commit and report each request with its evidence
```

## Example

A retry still duplicates orders after two timeout adjustments. Compare a local timeout fix with moving deduplication to storage or removing a second retry layer. Trace request IDs through both layers before editing again. Link the repair and passing replay to the original request.

An order total of 90 instead of the agreed 100 calls for a code fix. Changing the assertion to 90 hides the bug. If the agreed discount actually requires 90 and the test omitted it, cite the pricing rule. Show that the corrected check accepts 90 and rejects an undiscounted 100.

If the first retry creates a duplicate order, repair exercises that exact retry again. It also checks that a genuinely new order still succeeds. These writes belong in isolated Regression. A fast critical path may also qualify for Smoke. Health permits only bounded read-only probes.

Name the check `orderAlreadyExists` and skip the comment that repeats it. A brief comment can explain why a timeout may still mean the provider accepted the order. Preserve required documentation and directives. Keep debugging history in the report.

## Technical detail

When neither the project's rules nor its existing tests say how to test, repair asks about framework and levels before it adds the regression test. The test is saved in the repository. Repair also checks that the same fault would now be visible in the logs, traces or metrics.

Reuse an existing regression test that fails for the diagnosed reason. Add one only for a missing case. Keep the failing input, expected result and selection intact for a product fix. Document any separately proven test defect and its controls. A measured issue gets a repeat measurement and the agreed guard. The report includes the commit, changed paths, test names, selectors, actual target and before/after evidence.

Identify each affected technology using the project-stack guide when assigned. When detection is unavailable, confirm tools and commands from the repository. Reproduce the original failure in the applicable environment.
